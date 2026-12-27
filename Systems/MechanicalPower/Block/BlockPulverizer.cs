using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{

    public class BlockPulverizer : BlockMPBase
    {
        static readonly Vec3d rotationOrigin = new(0.5, 0, 0.5);
        Cuboidf[] baseBoxes;
        Cuboidf[] topBoxes;
        BlockFacing orientation;
        public float FrameRotationY => (Shape.rotateY + 90) % 360;
        public EnumAxis ShaftAxis => FrameRotationY % 180 == 0 ? EnumAxis.X : EnumAxis.Z;
        public bool InvertPoundersOnRender { get; set; }
        public TagSet ToggleTag { get; private set; }
        public TagSet PounderTag { get; private set; }
        public TagSet PounderCapTag { get; private set; }

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            this.orientation = BlockFacing.FromFirstLetter(Variant["side"][0]);
            InvertPoundersOnRender = FrameRotationY == 0 || FrameRotationY == 270;

            api.CollectibleTagRegistry.TryRegisterAndCreateTagSetAndLogIssues(out var toggleTag, "pulverizer-toggle");
            api.CollectibleTagRegistry.TryRegisterAndCreateTagSetAndLogIssues(out var pounderTag, "pulverizer-pounder");
            api.CollectibleTagRegistry.TryRegisterAndCreateTagSetAndLogIssues(out var pounderCapTag, "pulverizer-pounder-cap");
            ToggleTag = toggleTag;
            PounderTag = pounderTag;
            PounderCapTag = pounderCapTag;
        }

        Cuboidf[] rotateBoxes(Cuboidf[] boxes)
        {
            float angle = FrameRotationY;
            if (angle == 0) return boxes;

            var rotated = new Cuboidf[boxes.Length];
            for (int i = 0; i < boxes.Length; i++)
            {
                rotated[i] = boxes[i].RotatedCopy(0, angle, 0, rotationOrigin);
            }
            return rotated;
        }

        public Cuboidf[] GetTopBoxes(Cuboidf[] boxes) => topBoxes ??= rotateBoxes(boxes);

        public override Cuboidf[] GetCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos) => baseBoxes ??= rotateBoxes(CollisionBoxes);

        public override Cuboidf[] GetParticleCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos) => GetCollisionBoxes(blockAccessor, pos);

        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            Cuboidf[] boxes = GetCollisionBoxes(blockAccessor, pos);
            return GetBEBehavior<BEBehaviorMPPulverizer>(pos)?.GetMovingSelectionBoxes(boxes) ?? boxes;
        }

        public bool IsOrientedTo(BlockFacing facing)
        {
            return facing == orientation;
        }


        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            BEPulverizer bep = world.BlockAccessor.GetBlockEntity(blockSel.Position) as BEPulverizer;
            if (bep != null)
            {
                return bep.OnInteract(byPlayer, blockSel);
            }
            return base.OnBlockInteractStart(world, byPlayer, blockSel);
        }

        public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        {
            return orientation != face && orientation != face.Opposite && HasCompatibleConnector(world, pos, forBlock);
        }

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref string failureCode)
        {
            if (!CanPlaceBlock(world, byPlayer, blockSel, ref failureCode))
            {
                return false;
            }

            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                BlockPos pos = blockSel.Position.AddCopy(face);

                IMechanicalPowerBlock block = world.BlockAccessor.GetBlock(pos) as IMechanicalPowerBlock;
                if (block != null)
                {
                    if (block.HasMechPowerConnectorAt(world, pos, face.Opposite, this))
                    {
                        AssetLocation loc = new AssetLocation(FirstCodePart() + "-" + face.GetCCW().Code);
                        Block toPlaceBlock = world.GetBlock(loc);
                        if (toPlaceBlock.DoPlaceBlock(world, byPlayer, blockSel, itemstack))
                        {
                            block.DidConnectAt(world, pos, face.Opposite);
                            WasPlaced(world, blockSel.Position, face);
                            return true;
                        }
                    }
                }
            }

            if (base.TryPlaceBlock(world, byPlayer, itemstack, blockSel, ref failureCode))
            {
                WasPlaced(world, blockSel.Position, null);
                return true;
            }
            return false;
        }

        public override void WasPlaced(IWorldAccessor world, BlockPos ownPos, BlockFacing connectedOnFacing)
        {
            base.WasPlaced(world, ownPos, connectedOnFacing);
            PlaceFakeBlock(world, ownPos);
        }

        private void PlaceFakeBlock(IWorldAccessor world, BlockPos pos)
        {
            Block toPlaceBlock = world.GetBlock(new AssetLocation("mppulverizertop"));
            world.BlockAccessor.SetBlock(toPlaceBlock.BlockId, pos.UpCopy());
            if (world.BlockAccessor.GetBlockEntity(pos.UpCopy()) is BEMPMultiblock be) be.Principal = pos;
        }

        public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
        {
            Block upBlock = api.World.BlockAccessor.GetBlock(pos.UpCopy());
            if (upBlock.Code.Path == "mppulverizertop")
            {
                world.BlockAccessor.SetBlock(0, pos.UpCopy());
            }

            base.OnBlockBroken(world, pos, byPlayer, dropQuantityMultiplier);
        }

        public override bool CanPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref string failureCode)
        {
            if (!base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode)) return false;

            BlockSelection bs = blockSel.Clone();
            bs.Position = blockSel.Position.UpCopy();
            if (!base.CanPlaceBlock(world, byPlayer, bs, ref failureCode)) return false;
            bs.Position = blockSel.Position.UpCopy(2);
            if (!base.CanPlaceBlock(world, byPlayer, bs, ref failureCode)) return false;

            return true;
        }

        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            //Drop any adjacent angled gears if no longer supported
            BlockPos npos = pos.AddCopy(orientation);
            if (world.BlockAccessor.GetBlock(npos) is BlockAngledGears ag && ag.Facings.Contains(orientation.Opposite) && ag.Facings.Length == 1)
            {
                world.BlockAccessor.BreakBlock(npos, null);
            }
            npos = pos.AddCopy(orientation.Opposite);
            ag = world.BlockAccessor.GetBlock(npos) as BlockAngledGears;
            if (ag != null && ag.Facings.Contains(orientation) && ag.Facings.Length == 1)
            {
                world.BlockAccessor.BreakBlock(npos, null);
            }

            base.OnNeighbourBlockChange(world, pos, neibpos);
        }


        public override void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face)
        {
            
        }
    }
}
