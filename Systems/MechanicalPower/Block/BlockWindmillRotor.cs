using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BlockWindmillRotor : BlockMPBase, IMPPowered
    {
        protected BlockFacing powerOutFacing;
        AssetLocation sailedShape;
        string[] collisionElements;
        public int MaxSailLength { get; private set; }

        public override void OnLoaded(ICoreAPI api)
        {
            powerOutFacing = BlockFacing.FromCode(Variant["side"]).Opposite;
            var shapes = Attributes?["sailedShapes"];
            if (shapes?.Exists == true)
            {
                MaxSailLength = shapes["maxLength"].AsInt();
                sailedShape = AssetLocation.Create(shapes["wildcardPath"].AsString(), Code.Domain);
                collisionElements = shapes["selectiveElements"].AsArray<string>();
            }
            base.OnLoaded(api);
        }

        public CompositeShape GetRotorShape(int sailLength)
        {
            CompositeShape shape = Shape.Clone();
            if (sailLength > 0)
            {
                shape.Base = sailedShape.Clone();
                shape.Base.Path = shape.Base.Path.Replace("{length}", sailLength.ToString());
            }
            return shape;
        }

        public MechanicalRotor CreateRotor(ICoreAPI api, BlockPos pos, int sailLength)
        {
            CompositeShape shape = GetRotorShape(sailLength);
            shape.SelectiveElements = collisionElements;
            return new MechanicalRotor(api, pos, MechanicalRotor.GetRotationAxis(powerOutFacing.Axis), shape);
        }

        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            Cuboidf[] boxes = base.GetSelectionBoxes(blockAccessor, pos);
            return GetBEBehavior<BEBehaviorMPRotor>(pos)?.GetRotorSelectionBoxes(boxes) ?? boxes;
        }

        public override bool CanPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref string failureCode)
        {
            if (!base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode)) return false;
            if (sailedShape == null) return true;

            if (CreateRotor(api, blockSel.Position, 0).CanFit(world, 0, 0)) return true;
            failureCode = "notenoughspace";
            return false;
        }

        public override void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face)
        {

        }

        public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        {
            return face == powerOutFacing && HasCompatibleConnector(forBlock);
        }

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref string failureCode)
        {
            BlockFacing face;
            if (BlockAxle.TryGetHorizontalEndPlacement(world, blockSel, out BlockAxle clickedAxle, out BlockPos axlePos, out BlockFacing axleEnd, out BlockSelection placement))
            {
                if (!HasCompatibleConnector(clickedAxle))
                {
                    failureCode = "incompatibleconnector";
                    return false;
                }
                face = axleEnd.Opposite;
            }
            else
            {
                face = GetFacingForPlacement(world, placement.Position, false, out bool invalid);
                if (invalid) return false;
            }

            if (face == null)
            {
                if (!base.TryPlaceBlock(world, byPlayer, itemstack, placement, ref failureCode)) return false;
            }
            else
            {
                if (world.GetBlock(CodeWithVariant("side", face.Opposite.Code)) is not BlockWindmillRotor rotor) return false;
                if (!rotor.CanPlaceBlock(world, byPlayer, placement, ref failureCode)) return false;
                world.BlockAccessor.SetBlock(rotor.BlockId, placement.Position, itemstack);

                BlockPos neighbourPos = axlePos ?? placement.Position.AddCopy(face);
                IMechanicalPowerBlock neighbour = clickedAxle ?? world.BlockAccessor.GetBlock(neighbourPos) as IMechanicalPowerBlock;
                neighbour?.DidConnectAt(world, neighbourPos, face.Opposite);
            }

            WasPlaced(world, placement.Position, face);
            return true;
        }

        protected virtual BlockFacing GetFacingForPlacement(IWorldAccessor world, BlockPos position, bool doPlace, out bool invalid)
        {
            invalid = false;
            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                BlockPos pos = position.AddCopy(face);
                IMechanicalPowerBlock block = world.BlockAccessor.GetBlock(pos) as IMechanicalPowerBlock;
                // Prevent rotor back-to-back placement, regardless of connector type.
                if (block is IMPPowered)
                {
                    if (!block.HasMechPowerConnectorAt(world, pos, face.Opposite, null)) continue;

                    invalid = true;
                    return null;
                }

                if (block != null && HasCompatibleConnector(block as BlockMPBase))
                {
                    if (block.HasMechPowerConnectorAt(world, pos, face.Opposite, this))
                    {
                        if (doPlace)
                        {
                            Block toPlaceBlock = world.GetBlock(CodeWithVariant("side", face.Opposite.Code));
                            world.BlockAccessor.SetBlock(toPlaceBlock.BlockId, position);
                            block.DidConnectAt(world, pos, face.Opposite);
                        }

                        return face;
                    }
                }
            }

            return null;
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            BEBehaviorWindmillRotor be = world.BlockAccessor.GetBlockEntity(blockSel.Position)?.GetBehavior<BEBehaviorWindmillRotor>();
            if (be != null) return be.OnInteract(byPlayer);

            return base.OnBlockInteractStart(world, byPlayer, blockSel);
        }


        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer)
        {
            BEBehaviorWindmillRotor be = GetBEBehavior<BEBehaviorWindmillRotor>(selection.Position);

            ItemStack sailStack = null;
            if (be != null)
            {
                if (be.SailLength >= MaxSailLength) return [];
                sailStack = be.SailStack;
            }

            return
            [
                ..base.GetPlacedBlockInteractionHelp(world, selection, forPlayer),
                new WorldInteraction()
                {
                    ActionLangCode = "heldhelp-addsails",
                    MouseButton = EnumMouseButton.Right,
                    Itemstacks = sailStack != null ? [sailStack] : null
                }
            ];
        }


        public BlockFacing GetFacing()
        {
            return BlockFacing.FromCode(Variant["side"]);
        }
    }
}
