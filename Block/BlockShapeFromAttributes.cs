using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{

    public interface IShapeTypeProps
    {
        string TextureFlipCode { get; }
        string TextureFlipGroupCode { get; }
        Dictionary<string, CompositeTexture> Textures { get; }
        byte[] LightHsv { get; }
        string HashKey { get; }
        bool RandomizeYSize { get; }
        string Code { get; }
        Vec3f Rotation { get; }
        Cuboidf[] ColSelBoxes { get; set; }
        Cuboidf[] SelBoxes { get; set; }
        ModelTransform GuiTransform { get; set; }
        ModelTransform TpTransform { get; set; }
        ModelTransform GroundTransform { get; set; }
        string RotInterval { get; }
        string FirstTexture { get; set; }
        TextureAtlasPosition TexPos { get; set; }
        Dictionary<long, Cuboidf[]> ColSelBoxesByHashkey { get; }
        Dictionary<long, Cuboidf[]> SelBoxesByHashkey { get; set; }
        AssetLocation ShapePath { get; }
        Shape ShapeResolved { get; set; }
        Shape ShapeLOD2Resolved { get; set; }
        EnumBlockMaterial Material { get; set; }
        BlockDropItemStack[] Drops {get;set;}
        string HeldIdleAnim { get; set; }
        string HeldReadyAnim { get; set; }

        /// <summary>
        /// The quantity of resources (abstract units, but 1 corresponds to 1 resin) required to fully repair this clutter block, **PLUS ONE**.  0 means unspecified, 1 means no repair necessary, 6 means reparable with the equivalent of 5 resin.  -1 means cannot be repaired.  If unspecified (0), BlockClutter.Attributes["reparability"] will be checked as a general rule for all types
        /// </summary>
        public int Reparability { get; set; }
        bool CanAttachBlockAt(Vec3f blockRot, BlockFacing blockFace, Cuboidi attachmentArea = null);
    }


    public class ModSystemShapeFromAttributesTransform : ModSystem
    {
        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        ICoreClientAPI capi;
        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.RegisterEventBusListener(OnEventBusEvent);
        }

        private void OnEventBusEvent(string eventName, ref EnumHandling handling, IAttribute data)
        {
            var tree = data as TreeAttribute;

            IShapeTypeProps cprops;

            if (eventName != "ongettransform" && eventName != "onsettransform") return;

            ItemSlot slot = capi.World.Player.InventoryManager.ActiveHotbarSlot;
            if (slot.Empty) return;

            string type = slot.Itemstack.Attributes.GetString("type");
            var block = slot.Itemstack.Block as BlockShapeFromAttributes;
            if (block == null) return;

            cprops = block.GetTypeProps(type, slot.Itemstack, null);
            if (cprops == null) return;


            bool isSet = eventName == "onsettransform";

            switch (tree.GetString("target"))
            {
                case "Gui":
                    tree.SetBool("preventDefault", true);
                    if (isSet)
                    {
                        cprops.GuiTransform = ModelTransform.CreateFromTreeAttribute(tree);
                    }
                    else
                    {
                        (cprops.GuiTransform ?? ModelTransform.BlockDefaultGui()).ToTreeAttribute(tree);
                    }
                    break;
                case "HandTp":
                    tree.SetBool("preventDefault", true);
                    if (isSet)
                    {
                        cprops.TpTransform = ModelTransform.CreateFromTreeAttribute(tree);
                    }
                    else
                    {
                        (cprops.TpTransform ?? ModelTransform.BlockDefaultTp()).ToTreeAttribute(tree);
                    }
                    break;
                case "Ground":
                    tree.SetBool("preventDefault", true);
                    if (isSet)
                    {
                        cprops.GroundTransform = ModelTransform.CreateFromTreeAttribute(tree);
                    }
                    else
                    {
                        (cprops.GroundTransform?? ModelTransform.BlockDefaultGround()).ToTreeAttribute(tree);
                    }
                    break;
            }
        }
    }


    public abstract class BlockShapeFromAttributes : Block, IWrenchOrientable, ITextureFlippable, IContainedMeshSource
    {
        protected bool colSelBoxEditMode;
        protected bool transformEditMode;
        protected float rotInterval = GameMath.PIHALF / 4;
        public IDictionary<string, CompositeTexture> blockTextures;
        public abstract string ClassType { get; }
        public abstract IEnumerable<IShapeTypeProps> AllTypes { get; }
        public abstract void LoadTypes();
        public abstract IShapeTypeProps GetTypeProps(string code, ItemStack stack, BEBehaviorShapeFromAttributes be);
        public Dictionary<string, API.Datastructures.OrderedDictionary<string, CompositeTexture>> OverrideTextureGroups;
        protected Dictionary<string, MeshData> meshDictionary;
        protected Dictionary<string, MeshData> meshDictionaryLOD2;
        protected string inventoryMeshDictionary;
        protected string blockForLogging;

        public bool AllowRandomizeDims=true;

        public SkillItem[] extraWrenchModes;

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            extraWrenchModes = new SkillItem[]
            {
                new SkillItem() { Code = new AssetLocation("ns"), Name = Lang.Get("Offset 1 Voxel North/South") },
                new SkillItem() { Code = new AssetLocation("ew"), Name = Lang.Get("Offset 1 Voxel East/West") },
                new SkillItem() { Code = new AssetLocation("ud"), Name = Lang.Get("Offset 1 Voxel Up/Down") }
            };

            if (api is ICoreClientAPI capi)
            {
                extraWrenchModes[0].WithIcon(capi, capi.Gui.LoadSvgWithPadding(new AssetLocation("textures/icons/movens.svg"), 48, 48, 5, ColorUtil.WhiteArgb));
                extraWrenchModes[1].WithIcon(capi, capi.Gui.LoadSvgWithPadding(new AssetLocation("textures/icons/moveew.svg"), 48, 48, 5, ColorUtil.WhiteArgb));
                extraWrenchModes[2].WithIcon(capi, capi.Gui.LoadSvgWithPadding(new AssetLocation("textures/icons/moveud.svg"), 48, 48, 5, ColorUtil.WhiteArgb));

                meshDictionary = ObjectCacheUtil.GetOrCreate(api, ClassType + "Meshes", () => new Dictionary<string, MeshData>());  // Best to access ObjectCacheUtil on the main thread; it's fine to hold a reference to this for the whole game, it won't change, it's only this Block who accesses it
                meshDictionaryLOD2 = ObjectCacheUtil.GetOrCreate(api, ClassType + "MeshesLOD2", () => new Dictionary<string, MeshData>());
                inventoryMeshDictionary = ClassType + "MeshesInventory";
                blockForLogging = ClassType + "block";

                capi.Event.RegisterEventBusListener(OnEventBusEvent);
                foreach (var type in AllTypes)
                {
                    if (!Textures.TryGetValue(type.Code + ":" + type.FirstTexture, out CompositeTexture ct)) continue;
                    type.TexPos = capi.BlockTextureAtlas[ct.Baked.BakedName];
                }

                blockTextures = Attributes["textures"].AsObject<IDictionary<string, CompositeTexture>>();
            }
            else
            {
                LoadTypes();   // Client side types are already loaded in OnCollectTextures - which MUST be implemented!
                OverrideTextureGroups = Attributes["overrideTextureGroups"].AsObject<Dictionary<string, API.Datastructures.OrderedDictionary<string, CompositeTexture>>>();
            }

            AllowRandomizeDims = Attributes?["randomizeDimensions"].AsBool(true) == true;
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            base.OnUnloaded(api);

            if (extraWrenchModes != null)
            {
                extraWrenchModes[0].Dispose();
                extraWrenchModes[1].Dispose();
                extraWrenchModes[2].Dispose();
            }

            if (api is ICoreClientAPI capi)
            {
                if (meshDictionary != null)
                {
                    foreach (MeshData mesh in meshDictionary.Values) mesh.Dispose();
                    ObjectCacheUtil.Delete(capi, ClassType + "Meshes");
                    meshDictionary = null;
                }
                if (meshDictionaryLOD2 != null)
                {
                    foreach (MeshData mesh in meshDictionaryLOD2.Values) mesh.Dispose();
                    ObjectCacheUtil.Delete(capi, ClassType + "MeshesLOD2");
                    meshDictionaryLOD2 = null;
                }
                if (inventoryMeshDictionary != null)
                {
                    Dictionary<string, MultiTextureMeshRef> clutterMeshRefs = ObjectCacheUtil.TryGet<Dictionary<string, MultiTextureMeshRef>>(capi, inventoryMeshDictionary);
                    if (clutterMeshRefs != null)
                    {
                        foreach (MultiTextureMeshRef mesh in clutterMeshRefs.Values) mesh.Dispose();
                        ObjectCacheUtil.Delete(capi, inventoryMeshDictionary);
                    }
                }
            }
        }

        public override void OnCollectTextures(ICoreAPI api, ITextureLocationDictionary textureDict)
        {
            OverrideTextureGroups = Attributes["overrideTextureGroups"].AsObject<Dictionary<string, API.Datastructures.OrderedDictionary<string, CompositeTexture>>>();

            this.api = api;
            LoadTypes();
            foreach (var cprops in AllTypes)
            {
                cprops.ShapeResolved = api.Assets.TryGet(cprops.ShapePath)?.ToObject<Shape>();
                if (cprops.ShapeResolved == null)
                {
                    api.Logger.Error("Block {0}: Could not find {1}, type {2} shape '{3}'.", this.Code, ClassType, cprops.Code, cprops.ShapePath);
                    continue;
                }
                if (Lod2Shape != null && api is ICoreClientAPI capi)
                {
                    var resolvedShape = capi.TesselatorManager.GetCachedShape(Lod2Shape.Base);
                    resolvedShape.KeepLoaded();
                    cprops.ShapeLOD2Resolved = resolvedShape;
                    textureDict.AddTextureLocation(new AssetLocationAndSource("game", "block/lod2/clutter/" + cprops.Code, "Clutter LOD2:", "game", cprops.Code));
                }
                var textures = new FastSmallDictionary<string, CompositeTexture>(1);
                textureDict.CollectAndBakeTexturesFromShape(cprops.ShapeResolved, textures, cprops.ShapePath);
                cprops.FirstTexture = textures.GetFirstKey();
                foreach (var pair in textures)
                {
                    this.Textures.Add(cprops.Code + ":" + pair.Key, pair.Value);
                }
            }

            if (OverrideTextureGroups != null)
            {
                foreach (var group in OverrideTextureGroups)
                {
                    string sourceString = "Block " + Code + ": override texture group " + group.Key;
                    foreach (var val in group.Value)
                    {
                        val.Value.Bake(api.Assets);

                        val.Value.Baked.TextureSubId = textureDict.GetOrAddTextureLocation(new AssetLocationAndSource(val.Value.Baked.BakedName, sourceString, Code));
                    }
                }
            }

            base.OnCollectTextures(api, textureDict);
        }


        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            // We cannot call the base method, otherwise we'll destroy the block entity
            //base.OnNeighbourBlockChange(world, pos, neibpos);

            EnumHandling handled = EnumHandling.PassThrough;

            foreach (BlockBehavior behavior in BlockBehaviors)
            {
                behavior.OnNeighbourBlockChange(world, pos, neibpos, ref handled);
                if (handled == EnumHandling.PreventSubsequent) return;
            }

            // Block above was placed => remove snow cover
            if (handled == EnumHandling.PassThrough && (this == snowCovered1 || this == snowCovered2 || this == snowCovered3))
            {
                if (pos.X == neibpos.X && pos.Z == neibpos.Z && pos.Y + 1 == neibpos.Y && world.BlockAccessor.GetBlock(neibpos).Id != 0)
                {
                    world.BlockAccessor.ExchangeBlock(notSnowCovered.Id, pos);
                    world.BlockAccessor.MarkBlockDirty(pos);
                    world.BlockAccessor.MarkBlockEntityDirty(pos);
                }
            }
        }

        public override void OnServerGameTick(IWorldAccessor world, BlockPos pos, object extra = null)
        {
            if (extra is string && (string)extra == "melt")
            {
                if (this == snowCovered3)
                {
                    world.BlockAccessor.ExchangeBlock(snowCovered2.Id, pos);
                }
                else if (this == snowCovered2)
                {
                    world.BlockAccessor.ExchangeBlock(snowCovered1.Id, pos);
                }
                else if (this == snowCovered1)
                {
                    world.BlockAccessor.ExchangeBlock(notSnowCovered.Id, pos);
                }

                world.BlockAccessor.MarkBlockDirty(pos);
                world.BlockAccessor.MarkBlockEntityDirty(pos);
            }
        }


        #region Model Transform and Col/Selbox editor helpers

        private void OnEventBusEvent(string eventName, ref EnumHandling handling, IAttribute data)
        {
            if (eventName == "oncloseeditselboxes" || eventName == "oneditselboxes" || eventName == "onapplyselboxes")
            {
                onSelBoxEditorEvent(eventName, data);
            }
        }




        private void onSelBoxEditorEvent(string eventName, IAttribute data)
        {
            var tree = data as TreeAttribute;

            if (tree?.GetInt("nowblockid") != Id) return;

            colSelBoxEditMode = eventName == "oneditselboxes";

            var pos = tree.GetBlockPos("pos");

            if (colSelBoxEditMode)
            {
                var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
                var cprops = GetTypeProps(bect?.Type, null, bect);
                if (cprops != null)
                {
                    if (cprops.ColSelBoxes == null) cprops.ColSelBoxes = new Cuboidf[] { Cuboidf.Default() };
                    SelectionBoxes = cprops.ColSelBoxes;
                }
            }

            if (eventName == "onapplyselboxes")
            {
                var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
                var cprops = GetTypeProps(bect?.Type, null, bect);
                if (cprops != null)
                {
                    cprops.ColSelBoxes = SelectionBoxes;
                    SelectionBoxes = new Cuboidf[] { Cuboidf.Default() };
                }
            }
        }

        #endregion

        public override Cuboidf[] GetParticleCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            return GetCollisionBoxes(blockAccessor, pos);
        }

        public override Cuboidf[] GetCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            if (bect == null) return base.GetCollisionBoxes(blockAccessor, pos);

            var cprops = GetTypeProps(bect.Type, null, bect);
            return getCollisionBoxes(blockAccessor, pos, bect, cprops);
        }

        private Cuboidf[] getCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos, BEBehaviorShapeFromAttributes bect, IShapeTypeProps cprops)
        {
            if (cprops?.ColSelBoxes == null) return base.GetCollisionBoxes(blockAccessor, pos);

            if (colSelBoxEditMode)
            {
                return cprops.ColSelBoxes;
            }

            return getTransformedBoxes(bect, cprops.ColSelBoxes, cprops.ColSelBoxesByHashkey);
        }

        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            if (bect == null) return base.GetCollisionBoxes(blockAccessor, pos);

            var cprops = GetTypeProps(bect.Type, null, bect);
            if (cprops?.SelBoxes == null) return getCollisionBoxes(blockAccessor, pos, bect, cprops);

            if (colSelBoxEditMode)
            {
                return cprops.ColSelBoxes ?? cprops.SelBoxes;
            }

            if (cprops.SelBoxesByHashkey == null) cprops.SelBoxesByHashkey = new Dictionary<long, Cuboidf[]>();
            return getTransformedBoxes(bect, cprops.SelBoxes, cprops.SelBoxesByHashkey);
        }

        private static bool isCacheableOffset(float steps)
        {
            return steps >= -128 && steps <= 127 && steps == (int)steps;
        }

        private static long getAngleBits(float radians)
        {
            if (radians < 0) radians += GameMath.TWOPI;
            return (long)(radians * GameMath.RAD2DEG) & 0x1ff;
        }

        private static Cuboidf[] getTransformedBoxes(BEBehaviorShapeFromAttributes bect, Cuboidf[] boxes, Dictionary<long, Cuboidf[]> cache)
        {
            // Skip the cache for custom offsets that cannot be represented exactly.
            float offsetX = bect.offsetX * 16;
            float offsetY = bect.offsetY * 16;
            float offsetZ = bect.offsetZ * 16;
            bool cacheable = isCacheableOffset(offsetX) && isCacheableOffset(offsetY) && isCacheableOffset(offsetZ);

            // 12 wrench bits, 9 bits per placement angle and 8 bits per offset in sixteenths.
            long hashkey =
                  (long)bect.WrenchSteps << 51
                | getAngleBits(bect.rotateX) << 42
                | getAngleBits(bect.rotateY) << 33
                | getAngleBits(bect.rotateZ) << 24
                | (long)(offsetX + 128) << 16
                | (long)(offsetY + 128) << 8
                | (long)(offsetZ + 128)
            ;

            if (cacheable && cache.TryGetValue(hashkey, out var cached))
            {
                return cached;
            }

            Span<float> matrix = stackalloc float[16];
            Mat4f.NewIdentity(matrix);
            Mat4f.Translate(matrix, 0.5f, 0.5f, 0.5f);
            Mat4f.RotateByXYZ(matrix, bect.wrenchRotateX, bect.wrenchRotateY, bect.wrenchRotateZ);
            Mat4f.RotateByXYZ(matrix, bect.rotateX, bect.rotateY, bect.rotateZ);
            Mat4f.Translate(matrix, -0.5f, -0.5f, -0.5f);

            var cuboids = new Cuboidf[boxes.Length];
            for (int i = 0; i < boxes.Length; i++)
            {
                cuboids[i] = boxes[i]
                    .TransformedCopy(matrix)
                    .ClampTo(Vec3f.Zero, Vec3f.One)
                    .Translate(bect.offsetX, bect.offsetY, bect.offsetZ)
                ;
            }

            if (cacheable)
            {
                cache[hashkey] = cuboids;
            }

            return cuboids;
        }

        public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
            base.OnBeforeRender(capi, itemstack, target, ref renderinfo);

            Dictionary<string, MultiTextureMeshRef> clutterMeshRefs;
            clutterMeshRefs = ObjectCacheUtil.GetOrCreate(capi, inventoryMeshDictionary, () => new Dictionary<string, MultiTextureMeshRef>());

            string type = itemstack.Attributes.GetString("type", "");
            var cprops = GetTypeProps(type, itemstack, null);
            if (cprops == null) return;

            float rotX = itemstack.Attributes.GetFloat("rotX");
            float rotY = itemstack.Attributes.GetFloat("rotY");
            float rotZ = itemstack.Attributes.GetFloat("rotZ");
            string otcode = itemstack.Attributes.GetString("overrideTextureCode");

            string hashkey = cprops.HashKey + "-" + rotX + "-" + rotY + "-" + rotZ + "-" + otcode;

            if (!clutterMeshRefs.TryGetValue(hashkey, out MultiTextureMeshRef meshref))
            {
                MeshData mesh = GetOrCreateMesh(cprops, null, otcode);
                mesh = mesh.Clone().Rotate(rotX, rotY, rotZ);
                meshref = capi.Render.UploadMultiTextureMesh(mesh);
                clutterMeshRefs[hashkey] = meshref;
            }

            renderinfo.ModelRef = meshref;

            if (!transformEditMode)
            {
                switch (target)
                {
                    case EnumItemRenderTarget.Ground:
                        if (cprops.GroundTransform != null) renderinfo.Transform = cprops.GroundTransform;
                        break;
                    case EnumItemRenderTarget.Gui:
                        if (cprops.GuiTransform != null) renderinfo.Transform = cprops.GuiTransform;
                        break;
                    /*case EnumItemRenderTarget.HandFp:
                        if (cprops.FpTtransform != null) renderinfo.Transform = cprops.FpTtransform;
                        break;*/
                    case EnumItemRenderTarget.HandTp:
                        if (cprops.TpTransform != null) renderinfo.Transform = cprops.TpTransform;
                        break;
                }
            }
        }

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos)
        {
            var stack = base.OnPickBlock(world, pos);

            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            if (bect != null)
            {
                stack.Attributes.SetString("type", bect.Type);
                if (bect.overrideTextureCode != null) stack.Attributes.SetString("overrideTextureCode", bect.overrideTextureCode);
            }

            return stack;
        }


        public override bool DoPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ItemStack byItemStack)
        {
            bool val = base.DoPlaceBlock(world, byPlayer, blockSel, byItemStack);

            if (val)
            {
                var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(blockSel.Position);
                if (bect != null)
                {
                    BlockPos targetPos = blockSel.DidOffset ? blockSel.Position.AddCopy(blockSel.Face.Opposite) : blockSel.Position;
                    double dx = byPlayer.Entity.Pos.X - (targetPos.X + blockSel.HitPosition.X);
                    double dz = (float)byPlayer.Entity.Pos.Z - (targetPos.Z + blockSel.HitPosition.Z);
                    float angleHor = (float)Math.Atan2(dx, dz);

                    float roundRad = ((int)Math.Round(angleHor / rotInterval)) * rotInterval;

                    bect.rotateX = byItemStack.Attributes.GetFloat("rotX");
                    bect.rotateY = byItemStack.Attributes.GetFloat("rotY", roundRad);
                    bect.rotateZ = byItemStack.Attributes.GetFloat("rotZ");
                    string otcode = byItemStack.Attributes.GetString("overrideTextureCode");
                    if (otcode != null) bect.overrideTextureCode = otcode;

                    bect.OnBlockPlaced(byItemStack); // call again to regen mesh
                }
            }

            return val;
        }

        public override void GetDecal(IWorldAccessor world, BlockPos pos, ITexPositionSource decalTexSource, ref MeshData decalModelData, ref MeshData blockModelData)
        {
            var bes = GetBEBehavior< BEBehaviorShapeFromAttributes>(pos);
            if (bes != null)
            {
                var cprops = GetTypeProps(bes.Type, null, bes);
                if (cprops == null)
                {
                    base.GetDecal(world, pos, decalTexSource, ref decalModelData, ref blockModelData);
                    return;
                }

                var blockMesh = GetOrCreateMesh(cprops, null, bes.overrideTextureCode);
                blockModelData = bes.TransformMesh(blockMesh, cprops, forceClone: true);

                var decalMesh = GetOrCreateMesh(cprops, decalTexSource, bes.overrideTextureCode);
                decalModelData = bes.TransformMesh(decalMesh, cprops, forceClone: true);
                return;
            }

            base.GetDecal(world, pos, decalTexSource, ref decalModelData, ref blockModelData);
        }

        public virtual MeshData GetOrCreateMesh(IShapeTypeProps cprops, ITexPositionSource overrideTexturesource = null, string overrideTextureCode = null, bool forLOD2 = false)
        {
            var cMeshes = meshDictionary;
            ICoreClientAPI capi = api as ICoreClientAPI;

            if (overrideTexturesource != null || !cMeshes.TryGetValue(cprops.Code + "-" + overrideTextureCode, out var mesh))
            {
                mesh = new MeshData(4, 3);
                var shape = cprops.ShapeResolved;
                ITexPositionSource texSource = overrideTexturesource;

                // Prio 0: Shape textures
                if (texSource == null)
                {
                    var stexSource = new ShapeTextureSource(capi, shape, cprops.ShapePath.ToString());
                    texSource = stexSource;

                    // Prio 1: Block wide custom textures
                    if (blockTextures != null)
                    {
                        foreach (var val in blockTextures)
                        {
                            if (val.Value.Baked == null) val.Value.Bake(capi.Assets);
                            stexSource.textures[val.Key] = val.Value;
                        }
                    }

                    // Prio 2: Variant textures
                    if (cprops.Textures != null)
                    {
                        foreach (var val in cprops.Textures)
                        {
                            var ctex = val.Value.Clone();
                            ctex.Bake(capi.Assets);
                            stexSource.textures[val.Key] = ctex;
                        }
                    }

                    // Prio 3: Override texture
                    if (overrideTextureCode != null && cprops.TextureFlipCode != null)
                    {
                        if (OverrideTextureGroups[cprops.TextureFlipGroupCode].TryGetValue(overrideTextureCode, out var ctex))
                        {
                            ctex.Bake(capi.Assets);
                            stexSource.textures[cprops.TextureFlipCode] = ctex;
                        }
                    }
                }

                if (shape == null) return mesh;


                capi.Tesselator.TesselateShape(blockForLogging, shape, out mesh, texSource);
                if (cprops.TexPos == null)
                {
                    api.Logger.Warning("No texture previously loaded for clutter block " + cprops.Code);
                    cprops.TexPos = (texSource as ShapeTextureSource)?.firstTexPos;
                    cprops.TexPos.RndColors = new int[TextureAtlasPosition.RndColorsLength];
                }

                if (overrideTexturesource == null)
                {
                    cMeshes[cprops.Code + "-" + overrideTextureCode] = mesh;
                }
            }

            return mesh;
        }



        public override EnumBlockMaterial GetBlockMaterial(IBlockAccessor blockAccessor, BlockPos pos, ItemStack stack = null)
        {
            if (pos == null)
            {
                string type = stack.Attributes.GetString("type", "");
                var cprops = GetTypeProps(type, stack, null);
                return cprops?.Material ?? EnumBlockMaterial.Stone;
            }
            else
            {
                var bect = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorShapeFromAttributes>();
                var cprops = GetTypeProps(bect?.Type, null, bect);
                return cprops?.Material ?? EnumBlockMaterial.Stone;
            }
        }


        byte[] noLight = new byte[3];

        public override byte[] GetLightHsv(IBlockAccessor blockAccessor, BlockPos pos, ItemStack stack = null)
        {
            if (pos == null)
            {
                string type = stack.Attributes.GetString("type", "");
                var cprops = GetTypeProps(type, stack, null);
                return cprops?.LightHsv ?? noLight;
            }
            else
            {
                var bect = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorShapeFromAttributes>();
                var cprops = GetTypeProps(bect?.Type, null, bect);
                return cprops?.LightHsv ?? noLight;
            }
        }

        public override int GetColor(ICoreClientAPI capi, BlockPos pos)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            var cprops = GetTypeProps(bect?.Type, null, bect);
            if (cprops?.TexPos != null)
            {
                return cprops.TexPos.AvgColor;
            }

            return base.GetColor(capi, pos);
        }

        public override bool CanAttachBlockAt(IBlockAccessor blockAccessor, Block block, BlockPos pos, BlockFacing blockFace, Cuboidi attachmentArea = null)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            var cprops = GetTypeProps(bect?.Type, null, bect);
            if (cprops != null)
            {
                var placementRotation = new Vec3f(bect.rotateX, bect.rotateY, bect.rotateZ);
                var placementFace = bect.GetLocalFace(blockFace);
                return cprops.CanAttachBlockAt(placementRotation, placementFace, attachmentArea);
            }

            return base.CanAttachBlockAt(blockAccessor, block, pos, blockFace, attachmentArea);
        }

        public override int GetRandomColor(ICoreClientAPI capi, BlockPos pos, BlockFacing facing, int rndIndex = -1)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            var cprops = GetTypeProps(bect?.Type, null, bect);
            if (cprops?.TexPos != null)
            {
                return cprops.TexPos.RndColors[rndIndex < 0 ? capi.World.Rand.Next(cprops.TexPos.RndColors.Length) : rndIndex];
            }

            return base.GetRandomColor(capi, pos, facing, rndIndex);
        }


        public override string GetHeldItemName(ItemStack itemStack)
        {
            string type = itemStack.Attributes.GetString("type", "");
            return Lang.GetMatching(Code.Domain + ":" + ClassType + "-" + type.Replace("/", "-"));
        }

        public override string GetPlacedBlockName(IWorldAccessor world, BlockPos pos)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            if (bect?.overrideTextureCode != null)
            {
                var name = Lang.GetMatchingIfExists(bect.GetFullCode() + "-" + bect.overrideTextureCode);
                if (name != null) return name;
            }
            return Lang.GetMatching(bect?.GetFullCode() ?? "Unknown");
        }

        public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            return base.GetPlacedBlockInfo(world, pos, forPlayer) + Lang.GetMatchingIfExists(Code.Domain + ":" + ClassType + "desc-" + bect?.Type?.Replace("/", "-"));
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);

            string type = inSlot.Itemstack.Attributes.GetString("type", "");
            string desc = Lang.GetIfExists(Code.Domain + ":" + ClassType + "desc-" + type.Replace("/", "-"));
            if (desc != null) dsc.AppendLine(desc);
        }

        public void Rotate(EntityAgent byEntity, BlockSelection blockSel, int dir)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(blockSel.Position);
            bect.Rotate(byEntity, blockSel, dir);
        }

        public void FlipTexture(BlockPos pos, string newTextureCode)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            bect.overrideTextureCode = newTextureCode;
            bect.loadMesh();
            bect.Blockentity.MarkDirty(true);
        }

        public API.Datastructures.OrderedDictionary<string, CompositeTexture> GetAvailableTextures(BlockPos pos)
        {
            var bect = GetBEBehavior<BEBehaviorShapeFromAttributes>(pos);
            var cprops = GetTypeProps(bect?.Type, null, bect);
            if (cprops?.TextureFlipGroupCode != null)
            {
                return this.OverrideTextureGroups[cprops.TextureFlipGroupCode];
            }

            return null;

        }

        public virtual string BaseCodeForName()
        {
            return Code.Domain + ":" + ClassType + "-";
        }

        public virtual MeshData GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos atBlockPos)
        {
            string type = slot.Itemstack.Attributes.GetString("type", "");
            return GetOrCreateMesh(GetTypeProps(type, slot.Itemstack, null));
        }

        public virtual string GetMeshCacheKey(ItemSlot slot)
        {
            string type = slot.Itemstack.Attributes.GetString("type", "");
            IShapeTypeProps props = GetTypeProps(type, slot.Itemstack, null);
            return slot.Itemstack.Collectible + "-" + props.Code;
        }



    }
}
