using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

#nullable disable

namespace Vintagestory.GameContent
{
    public class MSShapeFromAttrCacheHelper : ModSystem
    {
        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        public static bool IsInCache(ICoreClientAPI capi, Block block, IShapeTypeProps cprops, string overrideTextureCode)
        {
            var blockTextures = (block as BlockShapeFromAttributes).blockTextures;


            // Prio 0: Shape textures
            var shape = cprops.ShapeResolved;
            if (shape == null) return false;
            if (shape.Textures != null)
            {
                foreach (var val in shape.Textures)
                {
                    if (capi.BlockTextureAtlas[val.Value] == null) return false;
                }
            }

            // Prio 1: Block wide custom textures
            if (blockTextures != null)
            {
                foreach (var val in blockTextures)
                {
                    if (val.Value.Baked == null) val.Value.Bake(capi.Assets);
                    if (capi.BlockTextureAtlas[val.Value.Baked.BakedName] == null) return false;
                }
            }

            // Prio 2: Variant textures
            if (cprops.Textures != null)
            {
                foreach (var val in cprops.Textures)
                {
                    var baked = val.Value.Baked ?? CompositeTexture.Bake(capi.Assets, val.Value);
                    if (capi.BlockTextureAtlas[baked.BakedName] == null) return false;
                }
            }

            // Prio 3: Override texture
            if (overrideTextureCode != null && cprops.TextureFlipCode != null)
            {
                if ((block as BlockShapeFromAttributes).OverrideTextureGroups[cprops.TextureFlipGroupCode].TryGetValue(overrideTextureCode, out var ctex))
                {
                    if (ctex.Baked == null) ctex.Bake(capi.Assets);
                    if (capi.BlockTextureAtlas[ctex.Baked.BakedName] == null) return false;
                }
            }

            return true;
        }
    }

    public class BEBehaviorShapeFromAttributes : BlockEntityBehavior, IRotatable, IExtraWrenchModes
    {
        public string Type;
        public BlockShapeFromAttributes clutterBlock;
        protected MeshData mesh;
        protected MeshData lod2mesh;
        public float rotateX;
        public float rotateY { get; internal set; }
        public float rotateZ;

        private const float WrenchStep = GameMath.PIHALF / 4;
        private const ushort RotationMask = 0xfff;
        private const ushort LegacyRotation = 1 << 12;
        private ushort wrenchRotation;
        internal int WrenchSteps => wrenchRotation & RotationMask;
        public float wrenchRotateX => (wrenchRotation & 15) * WrenchStep;
        public float wrenchRotateY => ((wrenchRotation >> 4) & 15) * WrenchStep;
        public float wrenchRotateZ => ((wrenchRotation >> 8) & 15) * WrenchStep;

        public bool Collected;

        public string overrideTextureCode;
        /// <summary>
        /// Range from 0.0 for fully broken, to 1.0 (or above) for fully repaired
        /// </summary>
        public float repairState;

        /// <summary>
        /// The amount of glue needed for a full repair (abstract units corresponding to 1 resin, **PLUS ONE**), e.g. 5 resin is shown as 6.   0 means unspecified (we don't use the repair system), -1 means cannot be repaired will alway shatter
        /// </summary>
        public int reparability;

        /// <summary>
        /// Used for rotations, constant
        /// </summary>
        protected static Vec3f Origin = new Vec3f(0.5f, 0.5f, 0.5f);

        public float offsetX, offsetY, offsetZ;

        protected bool loadMeshDuringTesselation;

        public BEBehaviorShapeFromAttributes(BlockEntity blockentity) : base(blockentity)
        {
        }

        #region IExtraWrenchModes
        public SkillItem[] GetExtraWrenchModes(IPlayer byPlayer, BlockSelection blockSelection)
        {
            return clutterBlock?.extraWrenchModes;
        }

        public void OnWrenchInteract(IPlayer player, BlockSelection blockSel, int mode, int rightmouseBtn)
        {
            switch (mode)
            {
                case 0: offsetZ += (1 - rightmouseBtn * 2) / 16f; break; // N/S
                case 1: offsetX += (1 - rightmouseBtn * 2) / 16f; break; // W/E
                case 2: offsetY += (1 - rightmouseBtn * 2) / 16f; break; // U/D
            }

            loadMesh();
            Blockentity.MarkDirty(true);

            Api.World.PlaySoundAt(Block.Sounds.Place, blockSel.Position, 0, player);
            (Api.World as IClientWorldAccessor)?.Player.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
        }

        #endregion


        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            clutterBlock = Block as BlockShapeFromAttributes;

            if (Type != null)
            {
                MaybeInitialiseMesh_OnMainThread();

                var brep = clutterBlock.GetBehavior<BlockBehaviorReparable>();
                brep?.Initialize(Type, this);
            }
        }

        public virtual void loadMesh()
        {
            if (Type == null || Api == null || Api.Side == EnumAppSide.Server) return;

            var cprops = clutterBlock?.GetTypeProps(Type, null, this);

            if (cprops != null)
            {
                mesh = createMesh(cprops, false);
                if (clutterBlock.Lod2Shape != null) lod2mesh = createMesh(cprops, true);
            }
        }

        public virtual MeshData createMesh(IShapeTypeProps cprops, bool forLOD2 = false)
        {
            MeshData baseMesh = clutterBlock.GetOrCreateMesh(cprops, null, overrideTextureCode, forLOD2);
            return TransformMesh(baseMesh, cprops);
        }

        internal MeshData TransformMesh(MeshData baseMesh, IShapeTypeProps cprops, bool forceClone = false)
        {
            bool hasOffset = offsetX != 0 || offsetY != 0 || offsetZ != 0;

            float typeAngle = cprops.Rotation.Y * GameMath.DEG2RAD;
            float angleY = rotateY;
            if (rotateZ == 0 || (wrenchRotation & LegacyRotation) != 0)
            {
                angleY += typeAngle;
                typeAngle = 0;
            }

            bool doRandomizeHeight = cprops.RandomizeYSize && clutterBlock?.AllowRandomizeDims != false;
            bool hasBaseRotation = rotateX != 0 || angleY != 0 || rotateZ != 0;
            bool hasWrenchRotation = WrenchSteps != 0;

            if (!forceClone && !hasBaseRotation && !hasWrenchRotation && !hasOffset && !doRandomizeHeight) return baseMesh;

            MeshData mesh = baseMesh.Clone();
            if (typeAngle != 0) mesh.Rotate(Origin, 0, typeAngle, 0);
            if (hasBaseRotation) mesh.Rotate(Origin, rotateX, angleY, rotateZ);
            if (hasWrenchRotation) mesh.Rotate(Origin, wrenchRotateX, wrenchRotateY, wrenchRotateZ);
            if (doRandomizeHeight) mesh.Scale(Vec3f.Zero, 1, 0.98f + GameMath.MurmurHash3Mod(Pos.X, Pos.Y, Pos.Z, 1000) / 1000f * 0.04f, 1);
            if (hasOffset) mesh.Translate(offsetX, offsetY, offsetZ);

            return mesh;
        }

        internal BlockFacing GetLocalFace(BlockFacing face)
        {
            if (WrenchSteps == 0 && rotateX == 0 && rotateY == 0 && rotateZ == 0) return face;

            Span<float> m = stackalloc float[16];
            Mat4f.RotateXYZ(m, wrenchRotateX, wrenchRotateY, wrenchRotateZ);
            Mat4f.RotateByXYZ(m, rotateX, rotateY, rotateZ);
            Vec3f n = face.Normalf;
            return BlockFacing.FromVector(
                m[0] * n.X + m[1] * n.Y + m[2] * n.Z,
                m[4] * n.X + m[5] * n.Y + m[6] * n.Z,
                m[8] * n.X + m[9] * n.Y + m[10] * n.Z);
        }

        public override void OnBlockPlaced(ItemStack byItemStack = null)
        {
            base.OnBlockPlaced(byItemStack);

            if (byItemStack != null) // When generated by worldgen then byItemStack is null
            {
                Type = byItemStack.Attributes.GetString("type");
                Collected = byItemStack.Attributes.GetBool("collected");
            }

            loadMesh();
            var brep = clutterBlock.GetBehavior<BlockBehaviorReparable>();
            brep?.Initialize(Type, this);
        }

        public override void OnBlockRemoved()
        {
            base.OnBlockRemoved();

            var cprops = clutterBlock?.GetTypeProps(Type, null, this);
            if (cprops?.LightHsv != null)
            {
                Api.World.BlockAccessor.RemoveBlockLight(cprops.LightHsv, Pos);
            }
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            string prevType = Type;
            string prevOverrideTextureCode = overrideTextureCode;
            float prevRotateX = rotateX;
            float prevRotateY = rotateY;
            float prevRotateZ = rotateZ;
            ushort prevWrenchRotation = wrenchRotation;

            float prevOffsetX = offsetX;
            float prevOffsetY = offsetY;
            float prevOffsetZ = offsetZ;

            Type = tree.GetString("type");
            if (Type != null) {
                Type = BlockClutter.Remap(worldAccessForResolve, Type);
            }

            rotateX = tree.GetFloat("rotateX");
            rotateY = tree.GetFloat("meshAngle");
            rotateZ = tree.GetFloat("rotateZ");

            wrenchRotation = getWrenchRotation(tree);

            overrideTextureCode = tree.GetString("overrideTextureCode");
            Collected = tree.GetBool("collected");
            repairState = tree.GetFloat("repairState");

            offsetX = tree.GetFloat("offsetX");
            offsetY = tree.GetFloat("offsetY");
            offsetZ = tree.GetFloat("offsetZ");

            if (worldAccessForResolve.Side == EnumAppSide.Client && Api != null &&
                (mesh == null || prevType != Type || prevOverrideTextureCode != overrideTextureCode ||
                 rotateX != prevRotateX || rotateY != prevRotateY || rotateZ != prevRotateZ || wrenchRotation != prevWrenchRotation ||
                 offsetX != prevOffsetX || offsetY != prevOffsetY || offsetZ != prevOffsetZ))
            {
                MaybeInitialiseMesh_OnMainThread();
                relight(prevType);
                Blockentity.MarkDirty(true);
            }
        }

        protected void relight(string oldType)
        {
            var cprops = clutterBlock?.GetTypeProps(oldType, null, this);
            if (cprops?.LightHsv != null)
            {
                Api.World.BlockAccessor.RemoveBlockLight(cprops.LightHsv, Pos);
            }

            cprops = clutterBlock?.GetTypeProps(Type, null, this);
            if (cprops?.LightHsv != null)
            {
                // This should force a relight at this position
                Api.World.BlockAccessor.ExchangeBlock(Block.Id, Pos);
            }
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            tree.SetString("type", Type);
            tree.SetFloat("rotateX", rotateX);
            tree.SetFloat("meshAngle", rotateY);
            tree.SetFloat("rotateZ", rotateZ);
            tree.SetBool("collected", Collected);
            tree.SetFloat("repairState", repairState);

            if (offsetX != 0) tree.SetFloat("offsetX", offsetX);
            if (offsetY != 0) tree.SetFloat("offsetY", offsetY);
            if (offsetZ != 0) tree.SetFloat("offsetZ", offsetZ);


            tree.SetInt("wrenchRotation", wrenchRotation);

            if (overrideTextureCode!=null) tree.SetString("overrideTextureCode", overrideTextureCode);
            base.ToTreeAttributes(tree);
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tessThreadTesselator)
        {
            MaybeInitialiseMesh_OffThread();

            if (lod2mesh == null)
            {
                mesher.AddMeshData(mesh, EnumLodPool.Everywhere);
            }
            else
            {
                mesher.AddMeshData(mesh, EnumLodPool.EverywhereExceptFar);
                mesher.AddMeshData(lod2mesh, EnumLodPool.FarDistanceOnly);
            }
            return true;
        }

        protected void MaybeInitialiseMesh_OnMainThread()
        {
            if (Api.Side == EnumAppSide.Server) return;
            if (RequiresTextureUploads())
            {
                loadMesh();
            }
            else
            {
                loadMeshDuringTesselation = true;
            }
        }

        protected void MaybeInitialiseMesh_OffThread()
        {
            if (loadMeshDuringTesselation)
            {
                loadMeshDuringTesselation = false;
                loadMesh();
            }
        }

        private bool RequiresTextureUploads()
        {
            var cprops = clutterBlock?.GetTypeProps(Type, null, this);

            if (cprops == null) { 
                // Ignore invalid clutter blocks
                return false; 
            }

            if (cprops?.Textures == null)
            {
                if (overrideTextureCode == null) return false;
            }

            bool isInCache = MSShapeFromAttrCacheHelper.IsInCache(this.Api as ICoreClientAPI, Block, cprops, overrideTextureCode);
            return !isInCache;
        }

        private static ushort getWrenchRotation(ITreeAttribute tree)
        {
            return (ushort)(tree.GetInt("wrenchRotation", LegacyRotation) & (RotationMask | LegacyRotation));
        }

        public void OnTransformed(IWorldAccessor worldAccessor, ITreeAttribute tree, int degreeRotation, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, EnumAxis? flipAxis)
        {
            wrenchRotation = getWrenchRotation(tree);

            float thetaX = tree.GetFloat("rotateX");
            float thetaY = tree.GetFloat("meshAngle");
            float thetaZ = tree.GetFloat("rotateZ");
            if (thetaX == 0 && wrenchRotateX == 0 && wrenchRotateZ == 0)
            {
                thetaY = GameMath.Mod(thetaY + wrenchRotateY - degreeRotation * GameMath.DEG2RAD, GameMath.TWOPI);
            }
            else
            {
                // Legacy meshes include the type's Y rotation in their placement angles
                float typeAngle = 0;
                if ((wrenchRotation & LegacyRotation) != 0)
                {
                    var block = clutterBlock ?? Block as BlockShapeFromAttributes;
                    var cprops = block?.GetTypeProps(tree.GetString("type", Type), null, this);
                    if (cprops != null) typeAngle = cprops.Rotation.Y * GameMath.DEG2RAD;
                }

                Span<float> m = stackalloc float[16];
                Mat4f.NewIdentity(m);
                Mat4f.RotateY(m, -degreeRotation * GameMath.DEG2RAD);
                Mat4f.RotateByXYZ(m, wrenchRotateX, wrenchRotateY, wrenchRotateZ);
                Mat4f.RotateByXYZ(m, thetaX, thetaY + typeAngle, thetaZ);

                Mat4f.ExtractEulerAngles(m, ref thetaX, ref thetaY, ref thetaZ);
                thetaY -= typeAngle;
            }

            if (WrenchSteps != 0)
            {
                wrenchRotation = 0;
                tree.SetInt("wrenchRotation", 0);
            }

            tree.SetFloat("rotateX", thetaX);
            tree.SetFloat("meshAngle", thetaY);
            tree.SetFloat("rotateZ", thetaZ);
            rotateX = thetaX;
            rotateY = thetaY;
            rotateZ = thetaZ;

            var tmpOffsetX = tree.GetFloat("offsetX");
            offsetY = tree.GetFloat("offsetY");
            var tmpOffsetZ = tree.GetFloat("offsetZ");

            switch (degreeRotation)
            {
                case 90:
                {
                    offsetX = -tmpOffsetZ;
                    offsetZ = tmpOffsetX;
                    break;
                }
                case 180:
                {
                    offsetX = -tmpOffsetX;
                    offsetZ = -tmpOffsetZ;
                    break;
                }
                case 270:
                {
                    offsetX = tmpOffsetZ;
                    offsetZ = -tmpOffsetX;
                    break;
                }
            }

            tree.SetFloat("offsetX", offsetX);
            tree.SetFloat("offsetY", offsetY);
            tree.SetFloat("offsetZ", offsetZ);
        }

        public void Rotate(EntityAgent byEntity, BlockSelection blockSel, int dir)
        {
            int delta = blockSel.Face.Negative ? -dir : dir;
            if ((wrenchRotation & LegacyRotation) != 0)
            {
                float angle = WrenchStep * delta;
                switch (blockSel.Face.Axis)
                {
                    case EnumAxis.X: rotateX += angle; break;
                    case EnumAxis.Y: rotateY += angle; break;
                    case EnumAxis.Z: rotateZ += angle; break;
                }
            }
            else
            {
                int shift = 4 * (int)blockSel.Face.Axis;
                int steps = ((wrenchRotation >> shift) + delta) & 15;
                wrenchRotation = (ushort)((wrenchRotation & ~(15 << shift)) | (steps << shift));
            }

            loadMesh();
            Blockentity.MarkDirty(true);
        }

        public override void OnPlacementBySchematic(ICoreServerAPI api, IBlockAccessor blockAccessor, BlockPos pos, Dictionary<int, Dictionary<int, int>> replaceBlocks,
    int centerrockblockid, Block layerBlock, bool resolveImports)
        {
            var cprops = (Block as BlockShapeFromAttributes)?.GetTypeProps(Type, null, this);
            if (cprops?.LightHsv?[2] > 0)
            {
                if (blockAccessor is IWorldGenBlockAccessor wgen)
                {
                    wgen.ScheduleBlockLightUpdate(pos, 0, Block.BlockId);
                }
            }
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            base.GetBlockInfo(forPlayer, dsc);

            if (Api is ICoreClientAPI capi)
            {
                if (capi.Settings.Bool["extendedDebugInfo"] == true)
                {
                    dsc.AppendLine("<font color=\"#bbbbbb\">Type:" + Type + "</font>");
                }
            }
        }

        public string GetFullCode()
        {
            return clutterBlock.BaseCodeForName() + Type?.Replace("/", "-");
        }
    }
}
