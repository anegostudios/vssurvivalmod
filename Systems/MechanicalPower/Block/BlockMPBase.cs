using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public abstract class BlockMPBase : BlockGeneric, IMechanicalPowerBlock
    {
        public float RotationalInertia { get; private set; } = 1f;
        public float MaxTorque { get; private set; } // 0 means the part never strains
        public float HeatCapacity { get; private set; } // Effective contact capacity in friction work per degree Celsius
        public EnumMechanicalPowerConnectorFlags ConnectorFlags { get; private set; } = EnumMechanicalPowerConnectorFlags.All;
        [MemberNotNullWhen(true, nameof(materialProperties))]
        public bool UsesMaterialAttributes => materialProperties != null;
        public MechanicalMaterialProperties MaterialProperties => materialProperties;

        public IEnumerable<string> MaterialTextureCodes => materialProperties?.MaterialTextureCodes ?? [];

        MechanicalMaterialProperties materialProperties;
        string materialMeshCacheKey;
        // Material group, such as wood, then the rating offset for each of its materials
        Dictionary<string, Dictionary<string, float>> maxTorqueGains;
        // Shaft material group, then the shape elements of the shaft drawn for it
        Dictionary<string, string> shaftElements;

        public override void OnLoaded(ICoreAPI api)
        {
            RotationalInertia = Attributes?["mechanicalPower"]?["rotationalInertia"].AsFloat(RotationalInertia) ?? RotationalInertia;
            MaxTorque = Attributes?["mechanicalPower"]?["maxTorque"].AsFloat() ?? 0;
            HeatCapacity = Attributes?["mechanicalPower"]?["heatCapacity"].AsFloat() ?? 0;
            maxTorqueGains = Attributes?["mechanicalPower"]?["maxTorqueGains"].AsObject<Dictionary<string, Dictionary<string, float>>>();
            shaftElements = Attributes?["shaftElements"].AsObject<Dictionary<string, string>>();
            string connectorFlags = Attributes?["mechanicalPower"]?["connectorFlags"].AsString();
            if (connectorFlags != null)
            {
                if (Enum.TryParse(connectorFlags, out EnumMechanicalPowerConnectorFlags flags)) ConnectorFlags = flags;
                else api.Logger.Warning("{0} has unknown connectorFlags '{1}', it will accept every connector", Code, connectorFlags);
            }
            materialProperties = MechanicalMaterialProperties.Load(api, this, Textures);
            if (UsesMaterialAttributes) materialMeshCacheKey = $"{Code}-materialMeshRefs";
            base.OnLoaded(api);

            if (UsesMaterialAttributes) materialProperties.AddAllTypesToCreativeInventory(api);
        }

        public float GetMaxTorque(ItemStack stack) => GetMaxTorque(stack, MaxTorque, maxTorqueGains);

        public static float GetMaxTorque(ItemStack stack, float maxTorque, Dictionary<string, Dictionary<string, float>> maxTorqueGains)
        {
            if (maxTorqueGains == null || stack == null) return maxTorque;

            foreach (var (group, gains) in maxTorqueGains)
            {
                if (stack.Attributes.GetString(group) is string material && gains.TryGetValue(material, out float gain)) maxTorque += gain;
            }
            return maxTorque;
        }

        public override byte[] GetLightHsv(IBlockAccessor blockAccessor, BlockPos pos, ItemStack stack = null)
        {
            if (pos == null) return base.GetLightHsv(blockAccessor, pos, stack);

            var burning = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorBurning>();
            return burning?.IsBurning == true && burning.FireBlock != null ? burning.FireBlock.LightHsv : base.GetLightHsv(blockAccessor, pos, stack);
        }

        public override CombustibleProperties GetCombustibleProperties(IWorldAccessor world, ItemStack itemstack, BlockPos pos)
        {
            if (itemstack == null && pos != null)
            {
                ItemStack fuel = GetBEBehavior<BEBehaviorMPBase>(pos)?.GetFireFuel();
                if (fuel != null) return fuel.Collectible.GetCombustibleProperties(world, fuel, null);
            }

            return base.GetCombustibleProperties(world, itemstack, pos);
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            Dictionary<string, MultiTextureMeshRef> meshRefs = materialMeshCacheKey == null ? null : ObjectCacheUtil.TryGet<Dictionary<string, MultiTextureMeshRef>>(api, materialMeshCacheKey);
            if (meshRefs != null)
            {
                foreach (MultiTextureMeshRef meshRef in meshRefs.Values) meshRef.Dispose();
            }

            base.OnUnloaded(api);
        }

        public bool HasCompatibleConnector(BlockMPBase other)
        {
            return other == null || (ConnectorFlags & other.ConnectorFlags) != 0;
        }

        public bool HasCompatibleConnector(IWorldAccessor world, BlockPos pos, BlockMPBase other)
        {
            return world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPBase>()?.HasCompatibleConnector(other) ?? HasCompatibleConnector(other);
        }

        // A fitted part such as a toggle can name its connector in the same mechanicalPower attributes as a block.
        public static EnumMechanicalPowerConnectorFlags? GetConnectorFlags(ItemStack stack) => stack?.Collectible?.Attributes?["mechanicalPower"]?["connectorFlags"].AsObject<EnumMechanicalPowerConnectorFlags?>();

        // The shaftMaterial attribute names the material group a shaft is made from.
        public static string GetShaftMaterialGroup(ItemStack stack) => stack?.Collectible?.Attributes?["shaftMaterial"].AsString("wood") ?? "wood";

        public static string GetShaftMaterial(ItemStack stack) => stack?.Attributes.GetString(GetShaftMaterialGroup(stack));

        public string GetShaftElement(ItemStack axleStack) => shaftElements?.GetValueOrDefault(GetShaftMaterialGroup(axleStack));

        public static bool FitsShaftAt(IWorldAccessor world, BlockPos pos, BlockFacing face, string material)
        {
            BEBehaviorMPBase neighbour = world.BlockAccessor.GetBlockEntity(new FastBlockPos(pos).Offset(face))?.GetBehavior<BEBehaviorMPBase>();
            return neighbour?.AcceptsShaft(face.Opposite, material) != false;
        }

        public static bool FitsShaftsAlong(IWorldAccessor world, BlockPos pos, BlockFacing end, string material)
        {
            return FitsShaftAt(world, pos, end, material) && FitsShaftAt(world, pos, end.Opposite, material);
        }

        public abstract void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face);
        public abstract bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock);



        public virtual void WasPlaced(IWorldAccessor world, BlockPos ownPos, BlockFacing connectedOnFacing)
        {
            if (connectedOnFacing == null)
            {
                foreach (var face in BlockFacing.HORIZONTALS)
                {
                    var nbpos = ownPos.AddCopy(face);
                    if (HasMechPowerConnectorAt(world, nbpos, face.Opposite, this))
                    {
                        BEBehaviorMPBase beMechBasen = world.BlockAccessor.GetBlockEntity(ownPos)?.GetBehavior<BEBehaviorMPBase>();
                        if (beMechBasen?.tryConnect(face.Opposite) == true)
                        {
                            return;
                        }
                    }
                }
                return;
            }

            BEBehaviorMPBase beMechBase = world.BlockAccessor.GetBlockEntity(ownPos)?.GetBehavior<BEBehaviorMPBase>();
            beMechBase?.tryConnect(connectedOnFacing);
        }


        public virtual bool tryConnect(IWorldAccessor world, IPlayer byPlayer, BlockPos pos, BlockFacing face)
        {
            IBlockAccessor blockAccessor = world.BlockAccessor;
            BlockMPBase ownBlock = blockAccessor.GetBlock(pos) as BlockMPBase;
            if (ownBlock == null) return false;

            BlockPos neighbourPos = pos.AddCopy(face);
            IMechanicalPowerBlock neighbourBlock = blockAccessor.GetBlock(neighbourPos) as IMechanicalPowerBlock;
            if (neighbourBlock == null
                || !ownBlock.HasCompatibleConnector(neighbourBlock as BlockMPBase)
                || !ownBlock.HasMechPowerConnectorAt(world, pos, face, neighbourBlock as BlockMPBase)
                || !neighbourBlock.HasMechPowerConnectorAt(world, neighbourPos, face.Opposite, ownBlock))
            {
                return false;
            }

            neighbourBlock.DidConnectAt(world, neighbourPos, face.Opposite);
            ownBlock.WasPlaced(world, pos, face);
            return true;
        }


        public virtual MechanicalNetwork GetNetwork(IWorldAccessor world, BlockPos pos)
        {
            IMechanicalPowerDevice be = world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPBase>() as IMechanicalPowerDevice;
            return be?.Network;
        }

        internal void ExchangeBlockAt(IWorldAccessor world, BlockPos pos)
        {
            world.BlockAccessor.ExchangeBlock(BlockId, pos);

            BlockEntity be = world.BlockAccessor.GetBlockEntity(pos);
            BEBehaviorMPBase bemp = be?.GetBehavior<BEBehaviorMPBase>();

            if (bemp != null)
            {
                bemp.SetOrientations();
                bemp.Shape = Shape;
                be.MarkDirty();
            }
        }

        protected bool CanConvertAt(IWorldAccessor world, IPlayer byPlayer, BlockPos pos, ref string failureCode)
        {
            if (!world.Claims.TryAccess(byPlayer, pos, EnumBlockAccessFlags.BuildOrBreak))
            {
                byPlayer.InventoryManager.ActiveHotbarSlot.MarkDirty();
                failureCode = "claimed";
                return false;
            }

            if (world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BlockEntityBehaviorCoverable>()?.WallStack != null)
            {
                failureCode = "notenoughspace";
                return false;
            }

            if (world.GetIntersectingEntities(pos, GetCollisionBoxes(world.BlockAccessor, pos), e => e.IsInteractable).Length != 0)
            {
                failureCode = "entityintersecting";
                return false;
            }

            return true;
        }

        public string GetMaterialKey(ItemStack stack) => materialProperties?.GetMaterialKey(stack);

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos)
        {
            if (!UsesMaterialAttributes) return base.OnPickBlock(world, pos);

            return GetBEBehavior<BEBehaviorMPBase>(pos)?.GetPlacedStack() ?? base.OnPickBlock(world, pos);
        }

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1f)
        {
            ItemStack placedStack = UsesMaterialAttributes ? GetBEBehavior<BEBehaviorMPBase>(pos)?.GetPlacedStack() : null;
            if (placedStack == null) return base.GetDrops(world, pos, byPlayer, dropQuantityMultiplier);

            return [placedStack];
        }

        public override BlockDropItemStack[] GetDropsForHandbook(ItemStack handbookStack, IPlayer forPlayer)
        {
            if (GetMaterialKey(handbookStack) == null) return base.GetDropsForHandbook(handbookStack, forPlayer);

            return [new BlockDropItemStack(handbookStack)];
        }

        public override string GetHeldItemName(ItemStack itemStack)
        {
            string materialKey = GetMaterialKey(itemStack);
            if (materialKey == null) return base.GetHeldItemName(itemStack);

            object[] materialNames = materialProperties?.GetMaterialValues(itemStack)?.ValuesOrdered.Select(value => (object)Lang.Get("material-" + value)).ToArray() ?? [];
            return Lang.GetMatchingIfExists($"{Code.Domain}:block-{Code.Path}-{materialKey}", materialNames) ?? base.GetHeldItemName(itemStack);
        }

        public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
            base.OnBeforeRender(capi, itemstack, target, ref renderinfo);

            string materialKey = getInventoryMeshKey(itemstack);
            if (materialKey == null) return;

            Dictionary<string, MultiTextureMeshRef> meshRefs = ObjectCacheUtil.GetOrCreate(capi, materialMeshCacheKey, () => new Dictionary<string, MultiTextureMeshRef>());
            if (!meshRefs.TryGetValue(materialKey, out MultiTextureMeshRef meshRef))
            {
                var (model, textures) = getInventoryModel(itemstack);
                MeshData mesh = capi.TesselatorManager.CreateMesh(Code + " material stack", model, (shape, name) => getMaterialTextureSource(capi, shape, name, textures));
                meshRefs[materialKey] = meshRef = capi.Render.UploadMultiTextureMesh(mesh);
            }

            renderinfo.ModelRef = meshRef;
        }

        protected virtual string getInventoryMeshKey(ItemStack stack) => GetMaterialKey(stack);

        protected virtual (CompositeShape Shape, IDictionary<string, CompositeTexture> Textures) getInventoryModel(ItemStack stack)
        {
            return (ShapeInventory ?? Shape, materialProperties?.GetMaterialTextures(stack));
        }

        // Textures for meshes made per material, such as inventory items and chunk tesselated attachments.
        public ITexPositionSource GetMaterialTextureSource(ICoreClientAPI capi, Shape shape, string sourceForLogging, ItemStack stack)
        {
            return getMaterialTextureSource(capi, shape, sourceForLogging, materialProperties?.GetMaterialTextures(stack));
        }

        ITexPositionSource getMaterialTextureSource(ICoreClientAPI capi, Shape shape, string sourceForLogging, IDictionary<string, CompositeTexture> textures)
        {
            if (textures == null) return capi.Tesselator.GetTextureSource(this);

            return new ShapeTextureSource(capi, shape, sourceForLogging, textures, path => path);
        }

        // Keeps the faces drawn with one material texture, or with none of them when textureCode is null.
        public Shape GetMaterialRenderShape(Shape shape, string textureCode) => materialProperties?.GetMaterialRenderShape(shape, textureCode) ?? shape.Clone();

        public ITexPositionSource GetMaterialRenderTextureSource(ICoreClientAPI capi, string textureCode)
        {
            return materialProperties.GetMaterialRenderTextureSource(capi, capi.Tesselator.GetTextureSource(this), textureCode);
        }

        public void GetMaterialUvOffset(ICoreClientAPI capi, ItemStack stack, string textureCode, Vec2f offset)
        {
            offset.X = 0;
            offset.Y = 0;
            materialProperties?.GetMaterialUvOffset(capi, stack, textureCode, offset);
        }

        public void GetMaterialUvOffset(ICoreClientAPI capi, string textureCode, string materialValue, Vec2f offset)
        {
            offset.X = 0;
            offset.Y = 0;
            materialProperties?.GetMaterialUvOffset(capi, textureCode, materialValue, offset);
        }
    }
}
