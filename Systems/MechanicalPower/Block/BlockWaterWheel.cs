#nullable disable

using System;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics
{
    public class BlockWaterWheel : BlockWindmillRotor
    {
        const int hubCount = 2;

        public CompositeShape CollisionShape { get; private set; }

        public override void OnLoaded(ICoreAPI api)
        {
            CollisionShape = Attributes?["collisionShape"].AsObject<CompositeShape>(null, Code.Domain);
            if (CollisionShape != null) CollisionShape.rotateY = Shape.rotateY;
            base.OnLoaded(api);
        }

        public MechanicalRotor CreateRotor(ICoreAPI api, BlockPos pos, string[] elements)
        {
            CompositeShape shape = CollisionShape.Clone();
            shape.SelectiveElements = elements;
            return new MechanicalRotor(api, pos, MechanicalRotor.GetRotationAxis(powerOutFacing.Axis), shape);
        }

        public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        {
            return (face == powerOutFacing || face == powerOutFacing.Opposite) && HasCompatibleConnector(world, pos, forBlock);
        }

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer)
        {
            return
                base.GetPlacedBlockInteractionHelp(world, selection, forPlayer)
                .Where((wi) => wi.ActionLangCode != "heldhelp-addsails")
                .ToArray()
            ;
        }

        public override bool CanPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref string failureCode)
        {
            return base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode) && canFitHubs(world, blockSel.Position, null, 0, ref failureCode);
        }

        bool canFitHubs(IWorldAccessor world, BlockPos pos, ItemStack shaft, double angle, ref string failureCode)
        {
            if (CollisionShape == null) return true;

            string[] elements = Shape.SelectiveElements;
            string shaftElement = GetShaftElement(shaft);
            string woodenShaft = GetShaftElement(null);
            if (shaftElement != woodenShaft)
            {
                elements = [..elements];
                elements.AsSpan().Replace(woodenShaft, shaftElement);
            }
            if (CreateRotor(world.Api, pos, elements).CanFit(world, angle, 0)) return true;

            failureCode = "notenoughspace";
            return false;
        }

        public bool TryBuildOnAxle(IWorldAccessor world, IPlayer byPlayer, ItemSlot hubSlot, BlockAxle axle, BlockPos pos, ref string failureCode)
        {
            if (axle.IsOrientedTo(BlockFacing.UP))
            {
                failureCode = "requireshorizontalaxle";
                return false;
            }
            if (!HasCompatibleConnector(axle))
            {
                failureCode = "incompatibleconnector";
                return false;
            }
            if (hubSlot.StackSize < hubCount)
            {
                failureCode = "requirestwohubs";
                return false;
            }
            var shaft = world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPAxle>();
            if (shaft?.SpurGearFaceCount > 0)
            {
                failureCode = "notenoughspace";
                return false;
            }

            BlockFacing side = axle.IsOrientedTo(BlockFacing.NORTH) ? BlockFacing.NORTH : BlockFacing.EAST;
            var wheel = (BlockWaterWheel)world.GetBlock(CodeWithVariant("side", side.Code));
            if (!wheel.CanConvertAt(world, byPlayer, pos, ref failureCode)) return false;

            ItemStack axleStack = axle.OnPickBlock(world, pos);
            if (!wheel.canFitHubs(world, pos, axleStack, shaft?.AngleRad ?? 0, ref failureCode)) return false;

            ItemStack hubStack = hubSlot.Itemstack.Clone();
            hubStack.StackSize = hubCount;
            world.BlockAccessor.SetBlock(wheel.BlockId, pos, axleStack);
            GetBEBehavior<BEBehaviorMPWaterWheel>(pos).SetHubStack(hubStack);

            if (byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                hubSlot.TakeOut(hubCount);
                hubSlot.MarkDirty();
            }
            return true;
        }

        // The placed stack can be the axle, so the wheel `wheel`ly names itself! ba-dum-tss!
        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos) => new(world.GetBlock(CodeWithVariant("side", "north")));

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1f)
        {
            ItemStack[] drops = base.GetDrops(world, pos, byPlayer, dropQuantityMultiplier);
            ItemStack hubStack = GetBEBehavior<BEBehaviorMPWaterWheel>(pos)?.GetHubStack();
            return hubStack == null ? drops : [..drops, hubStack];
        }
    }
}
