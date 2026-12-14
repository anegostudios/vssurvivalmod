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

        public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        {
            return (face == powerOutFacing || face == powerOutFacing.Opposite) && HasCompatibleConnector(forBlock);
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
            // For water wheels we want to check there is no other wheel oriented so that it will collide with this one or overlap on the same stream blocks - but adjacent same-aligned water wheels are possible

            BlockFacing facing = GetFacingForPlacement(world, blockSel.Position, false, out bool invalid);
            if (invalid) return false;

            // facing is null if there is no adjacent MP block such as an axle, in that case we take our facing from the player's orientation
            if (facing == null)
            {
                var facings = Block.SuggestedHVOrientation(byPlayer, blockSel);
                if (facings != null && facings.Length > 0) facing = facings[0];
            }

            if (facing != null && !hasRotationSpace(world, blockSel.Position, facing, ref failureCode)) return false;

            return base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode);
        }

        bool hasRotationSpace(IWorldAccessor world, BlockPos wheelPos, BlockFacing facing, ref string failureCode)
        {
            BlockPos pos = wheelPos.Copy();
            int xMin = 0;
            int xMax = 0;
            int zMin = 0;
            int zMax = 0;
            if (facing.IsAxisNS)
            {
                xMin = -2;    // Note for now only coded for small size
                xMax = 2;
            }
            else
            {
                zMin = -2;    // Note for now only coded for small size
                zMax = 2;
            }

            for (int x = xMin; x <= xMax; x++)
            {
                for (int z = zMin; z <= zMax; z++)
                {
                    for (int y = -2; y <= 2; y++)    // Note for now only coded for small size
                    {
                        if (x == 0 && y == 0 && z == 0) continue;

                        bool beyondRadius = Math.Abs(x) > 1 || Math.Abs(y) > 1 || Math.Abs(z) > 1;

                        // Check if any mechanical power block at all in our wheel's rotation path
                        // or if there is a rotor even 1 block beyond the rotation path but oriented like us so its blades would overlap with our blades

                        pos.Set(wheelPos.X + x, wheelPos.Y + y, wheelPos.Z + z);
                        if (world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid) is IMPPowered MPblock)
                        {
                            if (!beyondRadius || (MPblock is BlockWindmillRotor rotor && rotor.GetFacing()?.Axis == facing.Axis))
                            {
                                failureCode = "rotationblocked";
                                return false;
                            }
                        }

                        // Do not do the front/behind checks outside our own radius
                        if (beyondRadius) continue;

                        // Now check if in range of 90-degree angled rotor in front or behind

                        pos.Add(facing.Opposite);
                        Block b1 = world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid);
                        if (b1 is BlockWindmillRotor rotor1 && rotor1.GetFacing()?.Axis != facing.Axis)
                        {
                            failureCode = "rotationblocked";
                            return false;
                        }

                        pos.Add(facing);
                        pos.Add(facing);
                        Block b2 = world.BlockAccessor.GetBlock(pos, BlockLayersAccess.Solid);
                        if (b2 is BlockWindmillRotor rotor2 && rotor2.GetFacing()?.Axis != facing.Axis)
                        {
                            failureCode = "rotationblocked";
                            return false;
                        }
                    }
                }
            }

            return true;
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
            if (world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPAxle>()?.SpurGearFaceCount > 0)
            {
                failureCode = "notenoughspace";
                return false;
            }

            BlockFacing side = axle.IsOrientedTo(BlockFacing.NORTH) ? BlockFacing.NORTH : BlockFacing.EAST;
            if (!hasRotationSpace(world, pos, side, ref failureCode) || !CanConvertAt(world, byPlayer, pos, ref failureCode)) return false;

            ItemStack hubStack = hubSlot.Itemstack.Clone();
            hubStack.StackSize = hubCount;
            world.BlockAccessor.SetBlock(world.GetBlock(CodeWithVariant("side", side.Code)).BlockId, pos, axle.OnPickBlock(world, pos));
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
