using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPToggle : BEBehaviorMPBase
    {
        protected readonly BlockFacing[] orients = new BlockFacing[2];

        protected readonly BlockPos[] sides = new BlockPos[2];

        ICoreClientAPI capi;
        string orientations;
        AssetLocation toggleStandLoc;
        ItemStack toggleStack;
        bool legacyToggleMigrated;

        static readonly AssetLocation legacyToggleCode = new("helvehammertoggle");

        public BEBehaviorMPToggle(BlockEntity blockentity) : base(blockentity)
        {
        }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            toggleStandLoc = AssetLocation.Create("block/wood/mechanics/toggle-stand.json", Block.Code?.Domain);
            if (Block.Attributes?["toggleStandLoc"].Exists == true)
            {
                toggleStandLoc = Block.Attributes?["toggleStandLoc"].AsObject<AssetLocation>();
            }
            toggleStandLoc.WithPathAppendixOnce(".json").WithPathPrefixOnce("shapes/");

            if (api.Side == EnumAppSide.Client)
            {
                capi = api as ICoreClientAPI;
            }

            orientations = Block.Variant["orientation"];
            switch (orientations)
            {
                case "ns":
                    AxisSign = new int[] { 0, 0, -1 };
                    orients[0] = BlockFacing.NORTH;
                    orients[1] = BlockFacing.SOUTH;

                    sides[0] = Position.AddCopy(BlockFacing.WEST);
                    sides[1] = Position.AddCopy(BlockFacing.EAST);
                    break;

                case "we":
                    AxisSign = new int[] { -1, 0, 0 };
                    orients[0] = BlockFacing.WEST;
                    orients[1] = BlockFacing.EAST;

                    sides[0] = Position.AddCopy(BlockFacing.NORTH);
                    sides[1] = Position.AddCopy(BlockFacing.SOUTH);
                    break;
            }
        }

        public bool HasToggle => toggleStack?.Collectible != null;

        public ItemStack GetToggleStack() => HasToggle ? toggleStack.Clone() : null;

        public override string GetShaftMaterial(BlockFacing face) => ((BlockToggle)Block).IsOrientedTo(face) ? BlockMPBase.GetShaftMaterial(toggleStack) : null;

        public bool TryInsertToggle(IPlayer byPlayer)
        {
            ItemSlot slot = byPlayer.InventoryManager.ActiveHotbarSlot;
            if (HasToggle || slot.Empty || !slot.Itemstack.Collectible.GetTags(slot.Itemstack).Overlaps(((BlockToggle)Block).ToggleTag)) return false;
            if (!BlockMPBase.FitsShaftsAlong(Api.World, Position, orients[0], BlockMPBase.GetShaftMaterial(slot.Itemstack)))
            {
                capi?.TriggerIngameError(this, "shaftmaterial", Lang.Get("placefailure-shaftmaterial"));
                return false;
            }

            toggleStack = slot.Itemstack.Clone();
            toggleStack.StackSize = 1;
            if (byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }

            Api.World.PlaySoundAt(Block.Sounds.Place, Position, -0.25, byPlayer);
            updateShape(Api.World);
            Blockentity.MarkDirty(true);

            if (Api.Side == EnumAppSide.Server)
            {
                CreateJoinAndDiscoverNetwork(orients[0]);
                CreateJoinAndDiscoverNetwork(orients[1]);
                tryConnect(orients[0]);
            }
            return true;
        }

        protected override bool tryConnectToNetwork(BlockFacing toFacing, out Vec3i unloadedChunkPos)
        {
            unloadedChunkPos = null;
            return HasToggle && base.tryConnectToNetwork(toFacing, out unloadedChunkPos);
        }

        protected override float? getSpeedForDisplay(IPlayer forPlayer) => HasToggle ? CurrentSpeed : null;

        protected override CompositeShape GetShape() => HasToggle ? base.GetShape() : null;

        protected override void updateShape(IWorldAccessor worldForResolve)
        {
            bool rendered = Shape != null;
            base.updateShape(worldForResolve);
            if (!rendered) manager?.AddDeviceForRender(this);
        }

        public override bool TryGetMaterialUvOffset(string textureCode, Vec2f offset)
        {
            ((BlockMPBase)Block).GetMaterialUvOffset(capi, toggleStack, textureCode, offset);
            return true;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            legacyToggleMigrated = !tree.HasAttribute("toggleStack");
            if (legacyToggleMigrated)
            {
                Item item = worldAccessForResolve.GetItem(legacyToggleCode);
                toggleStack = item == null ? null : new ItemStack(item);
            }
            else
            {
                toggleStack = tree.GetItemstack("toggleStack");
                toggleStack?.ResolveBlockOrItem(worldAccessForResolve);
            }

            base.FromTreeAttributes(tree, worldAccessForResolve);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetItemstack("toggleStack", toggleStack);
        }

        public override void OnLoadCollectibleMappings(IWorldAccessor worldForNewMappings, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, int schematicSeed, bool resolveImports)
        {
            base.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, schematicSeed, resolveImports);
            
            if (legacyToggleMigrated || toggleStack == null)
            {
                legacyToggleMigrated = false;
                return;
            }

            if (!toggleStack.FixMapping(oldBlockIdMapping, oldItemIdMapping, worldForNewMappings))
            {
                toggleStack = null;
                return;
            }
            toggleStack.Collectible.OnLoadCollectibleMappings(worldForNewMappings, new DummySlot(toggleStack), oldBlockIdMapping, oldItemIdMapping, resolveImports);
        }

        public override void OnStoreCollectibleMappings(Dictionary<int, AssetLocation> blockIdMapping, Dictionary<int, AssetLocation> itemIdMapping)
        {
            base.OnStoreCollectibleMappings(blockIdMapping, itemIdMapping);
            toggleStack?.Collectible?.OnStoreCollectibleMappings(Api.World, new DummySlot(toggleStack), blockIdMapping, itemIdMapping);
        }

        public bool ValidHammerBase(BlockPos pos)
        {
            return sides[0] == pos || sides[1] == pos;
        }

        public override float GetResistance()
        {
            bool hasHammer = false;
            BEHelveHammer behh = Api.World.BlockAccessor.GetBlockEntity(sides[0]) as BEHelveHammer;
            if (behh != null && behh.HammerStack != null)
            {
                hasHammer = true;
            }
            else
            {
                behh = Api.World.BlockAccessor.GetBlockEntity(sides[1]) as BEHelveHammer;
                if (behh != null && behh.HammerStack != null)
                {
                    hasHammer = true;
                }
            }

            //Exponentially increase hammer resistance if the network is turning faster - should almost always prevent helvehammering at crazy speeds;
            //float speed = this.network == null ? 0f : Math.Abs(this.network.Speed * this.GearedRatio);
            //float speedLimiter = 5f * (float) Math.Exp(speed * 2.8 - 5.0);
            // tyron 5dec 2025: disabled. Causes the mechanical network speed to oscillate heavily
            return hasHammer ? 0.125f /*+ speedLimiter*/ : 0.0005f;
        }

        public override void JoinNetwork(MechanicalNetwork network)
        {
            base.JoinNetwork(network);

            //Speed limit when joining a toggle to an existing network: this is to prevent crazy bursts of Helvehammer speed on first connection if the network was spinning fast (with low resistances)
            // (if the network has enough torque to drive faster than this - which is going to be uncommon - then the network speed can increase after the toggle is joined to the network)
            float speed = Math.Abs(CurrentSpeed) * 1.6f;
            if (speed > 1f)
            {
                network.Speed /= speed;
                network.clientSpeed /= speed;
            }
        }

        public bool IsAttachedToBlock()
        {
            if (orientations == "ns" || orientations == "we")
            {
                return 
                    Api.World.BlockAccessor.IsSideSolid(Position.X, Position.Y - 1, Position.Z, BlockFacing.UP) ||
                    Api.World.BlockAccessor.IsSideSolid(Position.X, Position.Y + 1, Position.Z, BlockFacing.DOWN)
                ;
            }

            return false;
        }


        MeshData getStandMesh(string orient)
        {
            BlockMPBase toggleBlock = Block as BlockMPBase;
            ItemStack stack = PlacedStack;
            string materialKey = toggleBlock?.GetMaterialKey(stack);
            string cacheKey = materialKey == null ? $"{Block.Code}-{orient}-stand" : $"{Block.Code}-{orient}-stand-{materialKey}";
            return ObjectCacheUtil.GetOrCreate(Api, cacheKey, () =>
            {
                Shape shape = API.Common.Shape.TryGet(capi, toggleStandLoc);
                MeshData mesh;
                if (materialKey == null)
                {
                    capi.Tesselator.TesselateShape(Block, shape, out mesh);
                }
                else
                {
                    string sourceForLogging = $"{Block.Code} stand";
                    capi.Tesselator.TesselateShape(sourceForLogging, shape, out mesh, toggleBlock.GetMaterialTextureSource(capi, shape, sourceForLogging, stack));
                }

                if (orient == "ns")
                {
                    mesh.Rotate(0, GameMath.PIHALF, 0);
                }

                return mesh;
            });
        }


        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            MeshData mesh = getStandMesh(Block.Variant["orientation"]);
            mesher.AddMeshData(mesh);

            return base.OnTesselation(mesher, tesselator);
        }


    }
}
