using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPBrake : BEBehaviorMPAxle
    {
        BEBrake bebrake;
        float resistance;
        float maxResistance;
        float engageRate;
        ILoadedSound brakeSound;
        BEBehaviorAxleAttachmentFrame frame;

        public override CompositeShape Shape { 
            get {
                if (Block is BlockAxleAttachmentAssembly) return base.Shape;

                string side = Block.Variant["side"];

                CompositeShape shape = new CompositeShape() { Base = new AssetLocation("shapes/block/wood/mechanics/axle.json") };

                if (side == "east" || side == "west")
                {
                    shape.rotateY = 90;
                }

                return shape;
            }
            set {
                if (Block is BlockAxleAttachmentAssembly) base.Shape = value;
            }
        }

        public BEBehaviorMPBrake(BlockEntity blockentity) : base(blockentity)
        {
            bebrake = blockentity as BEBrake;

        }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            maxResistance = properties["maxResistance"].AsFloat(3);
            engageRate = properties["engageRate"].AsFloat(0.05f);
            frame = Blockentity.GetBehavior<BEBehaviorAxleAttachmentFrame>();
            if (frame?.FrameStack == null && Block is BlockAxleAttachmentAssembly assembly) frame?.SetFrameStack(new ItemStack(assembly.FrameBlock));
            bebrake.RegisterGameTickListener(OnEvery50Ms, 100);
        }

        public override float GetFrictionResistance(BlockFacing gearFace = null) => gearFace == null ? resistance : base.GetFrictionResistance(gearFace);

        public override void AddFrictionWork(float work, BlockFacing gearFace = null)
        {
            if (gearFace == null) addFrictionWork(frame?.FrameStack ?? PlacedStack, work);
            else base.AddFrictionWork(work, gearFace);
        }

        protected override IEnumerable<ItemStack> getHeatParts()
        {
            foreach (ItemStack part in base.getHeatParts()) yield return part;
            if (frame?.FrameStack != null) yield return frame.FrameStack;
        }

        protected override void burnPart(ItemStack part)
        {
            if (part == frame?.FrameStack && Block is BlockAxleAttachmentAssembly assembly) assembly.RemovePart(Api.World, Pos, false);
            else base.burnPart(part);
        }

        protected override ItemStack getHeatPartForDisplay(IPlayer forPlayer)
        {
            if (Block is BlockAxleAttachmentAssembly assembly)
            {
                int frameStart = assembly.GetSelectionBoxes(Api.World.BlockAccessor, Pos).Length - assembly.FrameBlock.SelectionBoxes.Length;
                if (forPlayer?.CurrentBlockSelection?.SelectionBoxIndex >= frameStart) return frame?.FrameStack;
            }
            return base.getHeatPartForDisplay(forPlayer);
        }

        public override void SetOrientations()
        {
            BlockFacing facing = BlockFacing.FromCode(Block.Variant["side"]);
            setAxleAxis(facing.GetCW().Axis);
        }

        protected override bool AddStands => false;




        private void OnEvery50Ms(float dt)
        {
            resistance = GameMath.Clamp(resistance + (bebrake.Engaged ? dt * engageRate : -dt / 10), 0, maxResistance);
            UpdateBreakSounds();
        }

        public void UpdateBreakSounds()
        {
            if (Api.Side != EnumAppSide.Client) return;

            float speed = System.Math.Abs(CurrentSpeed);
            if (resistance > 0 && bebrake.Engaged && speed > 0.1)
            {
                if (brakeSound == null || !brakeSound.IsPlaying)
                {
                    brakeSound = ((IClientWorldAccessor)Api.World).LoadSound(new SoundParams()
                    {
                        Location = new AssetLocation("sounds/effect/woodgrind.ogg"),
                        ShouldLoop = true,
                        Position = Position.ToVec3f().Add(0.5f, 0.25f, 0.5f),
                        DisposeOnFinish = false,
                        Volume = 1
                    });

                    brakeSound.Start();
                }

                brakeSound.SetPitch(GameMath.Clamp(speed * 1.5f + 0.2f, 0.5f, 1));
            }
            else
            {
                brakeSound?.FadeOut(1, (s) => { brakeSound.Stop(); });
            }

        }


        public override float GetResistance()
        {
            return resistance;
        }



        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            return base.OnTesselation(mesher, tesselator);
        }
    }
}
