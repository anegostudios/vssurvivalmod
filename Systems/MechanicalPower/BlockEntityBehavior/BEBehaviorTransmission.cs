using System;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPTransmission : BEBehaviorMPBase
    {
        protected float[] rotPrev = new float[2];
        protected BlockFacing[] orients = new BlockFacing[2];
        protected string orientations;
        public bool engaged;
        readonly bool[] halfConnected = new bool[2];
        readonly string[] halfMaterials = new string[2];

        public override CompositeShape Shape
        {
            get
            {
                if (Block is BlockInlineClutch) return base.Shape;

                string side = Block.Variant["orientation"];

                CompositeShape shape = new CompositeShape() {
                    Base = new AssetLocation("shapes/block/wood/mechanics/transmission-leftgear.json"), Overlays = new CompositeShape[] {
                           new CompositeShape() { Base = new AssetLocation("shapes/block/wood/mechanics/transmission-rightgear.json") } }
                };

                if (side == "ns")
                {
                    shape.rotateY = 90;
                    shape.Overlays[0].rotateY = 90;
                }

                return shape;
            }
            set
            {
                if (Block is BlockInlineClutch) base.Shape = value;
            }
        }

        protected override CompositeShape GetShape()
        {
            // The first half element is drawn with the neighbour at orients[1].
            return (Block as BlockInlineClutch)?.GetShaftShape(engaged, halfConnected[1], halfConnected[0]) ?? base.GetShape();
        }

        public BEBehaviorMPTransmission(BlockEntity blockentity) : base(blockentity) { }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            orientations = Block.Variant["orientation"];
            switch (orientations)
            {
                case "ns":
                    AxisSign = new int[] { 0, 0, -1 };
                    orients[0] = BlockFacing.NORTH;
                    orients[1] = BlockFacing.SOUTH;
                    break;

                case "we":
                    AxisSign = new int[] { 1, 0, 0 };
                    orients[0] = BlockFacing.EAST;
                    orients[1] = BlockFacing.WEST;
                    break;
            }

            if (this.engaged) ChangeState(true);
            UpdateClutchHalves();
        }

        public void UpdateClutchHalves()
        {
            if (Block is not BlockInlineClutch) return;

            IBlockAccessor blockAccessor = Api.World.BlockAccessor;
            for (int side = 0; side < 2; side++)
            {
                BlockFacing face = orients[side];
                BlockPos pos = Position.AddCopy(face);
                halfConnected[side] = blockAccessor.GetBlock(pos) is IMechanicalPowerBlock block && block.HasMechPowerConnectorAt(Api.World, pos, face.Opposite, (BlockMPBase)Block);
                halfMaterials[side] = halfConnected[side] ? blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPBase>()?.GetShaftMaterial(face.Opposite) : null;
            }
            updateShape(Api.World);
        }

        public void GetHalfMaterialUvOffset(int side, string textureCode, Vec2f offset)
        {
            ((BlockMPBase)Block).GetMaterialUvOffset((ICoreClientAPI)Api, textureCode, halfMaterials[side], offset);
        }

        public void CheckEngaged(IBlockAccessor access, bool updateNetwork)
        {
            if (Block is BlockInlineClutch) return;

            BlockFacing side = orients[0] == BlockFacing.NORTH ? BlockFacing.EAST : BlockFacing.NORTH;
            bool clutchEngaged = false;
            BEClutch bec = access.GetBlockEntity(Position.AddCopy(side)) as BEClutch;
            if (bec?.Facing == side.Opposite) clutchEngaged = bec.Engaged;
            if (!clutchEngaged)
            {
                bec = access.GetBlockEntity(Position.AddCopy(side.Opposite)) as BEClutch;
                if (bec?.Facing == side) clutchEngaged = bec.Engaged;
            }
            if (clutchEngaged != this.engaged)
            {
                this.engaged = clutchEngaged;
                if (updateNetwork) this.ChangeState(clutchEngaged);
            }
        }

        public void SetEngaged(bool engaged)
        {
            this.engaged = engaged;
            ChangeState(engaged);
            updateShape(Api.World);
            Blockentity.MarkDirty(true);
        }

        public override MechPowerPath[] GetMechPowerExits(MechPowerPath fromExitTurnDir)
        {
            if (!engaged) return System.Array.Empty<MechPowerPath>();

            return base.GetMechPowerExits(fromExitTurnDir);
        }

        public override float GetResistance()
        {
            return 0.0005f;
        }

        public override float GetFrictionResistance(BlockFacing gearFace = null) => gearFace == null ? GetResistance() : 0;

        private void ChangeState(bool newEngaged)
        {
            if (newEngaged)
            {
                CreateJoinAndDiscoverNetwork(orients[0]);
                CreateJoinAndDiscoverNetwork(orients[1]);
                this.tryConnect(orients[0]);
                Blockentity.MarkDirty(true);
            }
            else
            {
                if (network != null)
                {
                    manager.OnNodeRemoved(this);
                }
            }
        }

        internal float RotationNeighbour(int side, bool allowIndirect)
        {
            BlockPos pos = Position.AddCopy(orients[side]);
            IMechanicalPowerBlock block = Api.World.BlockAccessor.GetBlock(pos) as IMechanicalPowerBlock;
            if (block?.HasMechPowerConnectorAt(Api.World, pos, orients[side].Opposite, Block as BlockMPBase) != true)
            {
                block = null;
            }
            BlockEntity be = block == null ? null : Api.World.BlockAccessor.GetBlockEntity(pos);
            IMechanicalPowerDevice node = be?.GetBehavior<BEBehaviorMPBase>() as IMechanicalPowerDevice;
            if (node is BEBehaviorMPTransmission trans && !trans.engaged) node = null;
            float rot;
            if (node == null || node.Network == null)
            {
                if (this.engaged && allowIndirect)
                {
                    rot = this.RotationNeighbour(1 - side, false);
                    rotPrev[side] = rot;
                }
                else
                {
                    rot = rotPrev[side];
                }
            }
            else
            {
                double angle = node is BEBehaviorMPBase behavior
                    ? behavior.UnreversedAngleRad
                    : node.Network.TotalAngleRad * node.GearedRatio;
                bool invert = node.GetPropagationDirection() != orients[side];
                if (side == 1) invert = !invert;
                if (invert) angle = Math.Tau - angle;
                rotPrev[side] = rot = (float)GameMath.Mod(angle, Math.Tau);
            }
            return rot;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            // Read first so the shape updated by the base call matches the state.
            this.engaged = tree.GetBool("engaged");
            base.FromTreeAttributes(tree, worldAccessForResolve);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetBool("engaged", this.engaged);
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            base.OnTesselation(mesher, tesselator);
            if (Block is not BlockInlineClutch clutch) return false;

            mesher.AddMeshData(clutch.GetFrameMesh((ICoreClientAPI)Api, tesselator, PlacedStack, engaged));
            return true;
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder sb)
        {
            base.GetBlockInfo(forPlayer, sb);
            if (Api.World.EntityDebugMode)
            {
                sb.AppendLine(string.Format(Lang.Get(engaged ? "Engaged" : "Disengaged")));
            }
        }
    }
}
