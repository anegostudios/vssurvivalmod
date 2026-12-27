using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics
{
    /// <summary>
    /// An invisible "fake" block used to fill the space taken by the pulverizer - provides collision boxes and prevents other blocks from being placed here
    /// </summary>
    public class BlockMPMultiblockPulverizer : BlockMPMultiblockBase
    {
        public override Cuboidf[] GetCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            var principalPos = blockAccessor.GetBlockEntity<BEMPMultiblock>(pos)?.Principal;
            if (principalPos == null || blockAccessor.GetBlock(principalPos) is not BlockPulverizer frame) return CollisionBoxes;

            return frame.GetTopBoxes(CollisionBoxes);
        }

        public override Cuboidf[] GetParticleCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos) => GetCollisionBoxes(blockAccessor, pos);

        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blockAccessor, BlockPos pos) => GetCollisionBoxes(blockAccessor, pos);

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            var principalPos = world.BlockAccessor.GetBlockEntity<BEMPMultiblock>(blockSel.Position)?.Principal;
            if (principalPos == null) return base.OnBlockInteractStart(world, byPlayer, blockSel);
            return world.BlockAccessor.GetBlockEntity<BEPulverizer>(principalPos)?.OnInteract(byPlayer, blockSel)
                ?? base.OnBlockInteractStart(world, byPlayer, blockSel);
        }
    }
}
