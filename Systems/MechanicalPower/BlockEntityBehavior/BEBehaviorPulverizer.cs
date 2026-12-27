using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPPulverizer : BEBehaviorMPBase
    {
        static SimpleParticleProperties bitsParticles;
        static SimpleParticleProperties dustParticles;
        SimpleParticleProperties slideDustParticles;


        AssetLocation hitSound = new AssetLocation("sounds/effect/crusher-impact");
        AssetLocation crushSound = new AssetLocation("sounds/effect/stonecrush");

        public float prevProgressLeft;
        public float prevProgressRight;
        public int leftDir;
        public int rightDir;

        const double pounderLoad = 0.5;
        MechanicalRotor toggle;
        readonly MechanicalPartCollider toggleCollider = new();
        PulverizerPounder left;
        PulverizerPounder right;
        PulverizerMotion leftMotion;
        PulverizerMotion rightMotion;
        (CollectibleObject Toggle, CollectibleObject Left, CollectibleObject Right, bool CapL, bool CapR) parts;
        Cuboidf[] selectionBoxes;
        (double Angle, double Left, double Right) selectionPose;
        double travel;
        int direction;

        public double LeftHeight => leftMotion.Height;
        public double RightHeight => rightMotion.Height;
        public override bool RequiresNetworkTick => true;

        Vec4f leftOffset;
        Vec4f rightOffset;
        public BEPulverizer bepu;

        Vec3d leftSlidePos;
        Vec3d rightSlidePos;
        static BEBehaviorMPPulverizer()
        {
            float dustMinQ = 1;
            float dustAddQ = 5;
            float flourPartMinQ = 1;
            float flourPartAddQ = 20;

            // 1..20 per tick
            bitsParticles = new SimpleParticleProperties(1, 3, ColorUtil.ToRgba(40, 220, 220, 220), new Vec3d(), new Vec3d(), new Vec3f(-0.25f, -0.25f, -0.25f), new Vec3f(0.25f, 0.25f, 0.25f), 1, 1, 0.1f, 0.4f, EnumParticleModel.Quad);
            bitsParticles.AddPos.Set(2 / 32f, 1 / 32f, 2 / 32f);
            bitsParticles.AddQuantity = 20;
            bitsParticles.MinVelocity.Set(-1f, 0, -1f);
            bitsParticles.AddVelocity.Set(2f, 2, 2f);
            bitsParticles.WithTerrainCollision = false;
            bitsParticles.ParticleModel = EnumParticleModel.Cube;
            bitsParticles.LifeLength = 1.5f;
            bitsParticles.SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, -0.4f);
            bitsParticles.AddQuantity = flourPartAddQ;
            bitsParticles.MinQuantity = flourPartMinQ;

            // 1..5 per tick
            dustParticles = new SimpleParticleProperties(1, 3, ColorUtil.ToRgba(40, 220, 220, 220), new Vec3d(), new Vec3d(), new Vec3f(-0.25f, -0.25f, -0.25f), new Vec3f(0.25f, 0.25f, 0.25f), 1, 1, 0.1f, 0.3f, EnumParticleModel.Quad);
            dustParticles.AddPos.Set(2 / 32f, 1 / 32f, 2 / 32f);
            dustParticles.AddQuantity = 5;
            dustParticles.MinVelocity.Set(-0.1f, 0, -0.1f);
            dustParticles.AddVelocity.Set(0.2f, 0.1f, 0.2f);
            dustParticles.WithTerrainCollision = false;
            dustParticles.ParticleModel = EnumParticleModel.Quad;
            dustParticles.LifeLength = 1.5f;
            dustParticles.SelfPropelled = true;
            dustParticles.GravityEffect = 0;
            dustParticles.SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, 0.4f);
            dustParticles.OpacityEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, -16f);
            dustParticles.MinQuantity = dustMinQ;
            dustParticles.AddQuantity = dustAddQ;
        }


        public BEBehaviorMPPulverizer(BlockEntity blockentity) : base(blockentity)
        {
            bepu = (BEPulverizer)blockentity;
        }


        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            Blockentity.RegisterGameTickListener(onIdleTick, 25);

            Matrixf mat = bepu.mat;
            
            leftOffset = mat.TransformVector(new Vec4f(4.5f / 16f - 0.5f, BEPulverizer.BedHeight, -4.5f / 16f, 0f));
            rightOffset = mat.TransformVector(new Vec4f(11.5f / 16f - 0.5f, BEPulverizer.BedHeight, -4.5f / 16f, 0f));


            slideDustParticles = new SimpleParticleProperties(1, 3, ColorUtil.ToRgba(40, 220, 220, 220), new Vec3d(), new Vec3d(), new Vec3f(-0.25f, -0.25f, -0.25f), new Vec3f(0.25f, 0.25f, 0.25f), 1, 1, 0.1f, 0.2f, EnumParticleModel.Quad);
            slideDustParticles.AddPos.Set(2 / 32f, 1 / 32f, 2 / 32f);
            slideDustParticles.WithTerrainCollision = false;
            slideDustParticles.ParticleModel = EnumParticleModel.Quad;
            slideDustParticles.LifeLength = 0.75f;
            slideDustParticles.SelfPropelled = true;
            slideDustParticles.GravityEffect = 0f;
            slideDustParticles.SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, 0.4f);
            slideDustParticles.OpacityEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, -16f);
            slideDustParticles.MinQuantity = 1;
            slideDustParticles.AddQuantity = 3;

            Vec4f vec = mat.TransformVector(new Vec4f(-0.1f, -0.1f, 0.2f, 0f));
            slideDustParticles.MinVelocity.Set(vec.X, vec.Y, vec.Z);

            vec = mat.TransformVector(new Vec4f(0.2f, -0.05f, 0.2f, 0f));
            slideDustParticles.AddVelocity.Set(vec.X, vec.Y, vec.Z);

            leftSlidePos = mat.TransformVector(new Vec4f(4.5f / 16f - 0.5f, BEPulverizer.BedHeight, -2.5f / 16f, 0f)).XYZ.ToVec3d().Add(Position).Add(0.5, 0, 0.5);
            rightSlidePos = mat.TransformVector(new Vec4f(11.5f / 16f - 0.5f, BEPulverizer.BedHeight, -2.5f / 16f, 0f)).XYZ.ToVec3d().Add(Position).Add(0.5, 0, 0.5);
        }

        protected override float? getSpeedForDisplay(IPlayer forPlayer) => bepu.ToggleStack != null ? CurrentSpeed : null;

        public override void SetOrientations()
        {
            var frame = (BlockPulverizer)Block;
            SetRotorAxis(frame.ShaftAxis);
            direction = frame.InvertPoundersOnRender ? -1 : 1;
        }

        public override float GetResistance()
        {
            const float idleResistance = 0.005f;
            if (travel == 0) return idleResistance;
            double rise = leftMotion.Rise + rightMotion.Rise;
            return idleResistance + (float)(pounderLoad * rise / travel);
        }

        public override float GetTorque(long tick, float speed, out float resistance)
        {
            float torque = base.GetTorque(tick, speed, out resistance);
            travel = 0;
            leftMotion.Rise = rightMotion.Rise = 0;
            return torque;
        }

        public override float GetMaxTorque(BlockFacing gearFace)
        {
            ItemStack stack = bepu.ToggleStack;
            if (gearFace != null || stack == null) return 0;
            return stack.Collectible.GetCollectibleBehavior<CollectibleBehaviorMechanicalMaterial>(true)?.GetMaxTorque(stack) ?? 0;
        }

        public override void BreakFromOverload(BlockFacing gearFace)
        {
            if (bepu.ToggleStack == null) return;
            ItemStack dropped = bepu.ToggleSlot.TakeOut(1);
            manager.OnNodeRemoved(this);
            Blockentity.MarkDirty(true);
            Api.World.SpawnItemEntity(dropped, Position.ToVec3d().Add(0.5, 0.5, 0.5));
        }

        public override MechPowerPath[] GetMechPowerExits(MechPowerPath entryDir)
        {
            // The frame by itself has no axle or toggle and should not carry power through.
            if (bepu.ToggleStack == null) return [];
            return base.GetMechPowerExits(entryDir);
        }

        public override string GetShaftMaterial(BlockFacing face)
        {
            return face.Axis == BlockFacing.FromCode(Block.Variant["side"]).GetCCW().Axis ? BlockMPBase.GetShaftMaterial(bepu.ToggleStack) : null;
        }

        public override EnumMechanicalPowerConnectorFlags ConnectorFlags => BlockMPBase.GetConnectorFlags(bepu.ToggleStack) ?? base.ConnectorFlags;

        protected override bool isNetworkConnectedAt(BlockFacing face)
        {
            return bepu.ToggleStack != null && base.isNetworkConnectedAt(face);
        }

        public void OnToggleInserted()
        {
            if (Api.Side != EnumAppSide.Server) return;

            BlockFacing faceA = BlockFacing.FromCode(Block.Variant["side"]).GetCCW();
            BlockFacing faceB = faceA.Opposite;

            CreateJoinAndDiscoverNetwork(faceA);
            CreateJoinAndDiscoverNetwork(faceB);
            tryConnect(faceA);
        }

        public void RefreshParts()
        {
            var current = (Toggle: bepu.ToggleStack?.Collectible, Left: bepu.LeftPounderStack?.Collectible, Right: bepu.RightPounderStack?.Collectible,
                           CapL: bepu.LeftCapStack != null, CapR: bepu.RightCapStack != null);
            if (parts == current) return;

            unregisterColliders();
            var frame = (BlockPulverizer)Block;
            if (parts.Toggle != current.Toggle)
            {
                if (parts.Toggle != null) leftMotion = rightMotion = default;
                toggle = null;
                if (current.Toggle is Item item)
                {
                    CompositeShape shape = item.Shape.Clone();
                    shape.SelectiveElements = item.Attributes["pulverizerCams"]["selectiveElements"].AsArray<string>();
                    shape.rotateY = frame.FrameRotationY;
                    var axis = MechanicalRotor.GetRotationAxis(frame.ShaftAxis);
                    toggle = new MechanicalRotor(Api, Position, axis, shape);
                }
            }
            parts = current;
            travel = 0;
            leftMotion.Rise = rightMotion.Rise = 0;
            left = createPounder(bepu.LeftPounderStack, "left", parts.CapL, bepu.Inventory[1]);
            right = createPounder(bepu.RightPounderStack, "right", parts.CapR, bepu.Inventory[0]);
            double phase = direction * UnwrappedAngleRad;
            if (left == null) leftMotion = default;
            else left.Seat(ref leftMotion, phase);
            if (right == null) rightMotion = default;
            else right.Seat(ref rightMotion, phase);
            updateColliders(0);
        }

        PulverizerPounder createPounder(ItemStack stack, string side, bool capped, ItemSlot input)
        {
            if (stack == null) return null;
            Cuboidd cam = null;
            if (toggle != null)
            {
                string element = parts.Toggle.Attributes["pulverizerCams"][side].AsString();
                Cuboidd[] cams = toggle.Geometry.GetBoxes([element]);
                if (cams.Length != 1) throw new ArgumentException($"Expected one {side} cam on {parts.Toggle.Code}.");
                cam = cams[0];
            }
            return new PulverizerPounder(Api, stack, side, capped, input, ((BlockPulverizer)Block).FrameRotationY, cam);
        }

        public override double GetNetworkMoveLimit(double fromAngle, double toAngle, float dt)
        {
            if (toggle == null || left == null && right == null) return 1;
            var previewLeft = leftMotion;
            var previewRight = rightMotion;
            return movePounders(ref previewLeft, ref previewRight, fromAngle, toAngle, dt, true);
        }

        public override void OnNetworkTick(double fromAngle, double toAngle, float dt)
        {
            if (toggle == null) return;
            movePounders(ref leftMotion, ref rightMotion, fromAngle, toAngle, dt, false);
            updateColliders(dt);
        }

        double movePounders(ref PulverizerMotion motionL, ref PulverizerMotion motionR, double fromAngle, double toAngle, float dt, bool preview)
        {
            double delta = toAngle - fromAngle;
            int steps = 1;
            if (AngleTransform != null)
            {
                double inputTravel = Math.Abs(delta) * AngleTransform.MaxInputRatio;
                steps = (int)Math.Clamp(Math.Ceiling(inputTravel / PulverizerPounder.PhaseStep), 1, PulverizerPounder.MaxSteps);
            }
            double from = direction * (delta == 0 && network == null ? UnwrappedAngleRad : GetShaftAngle(fromAngle));
            double time = (double)dt / steps;
            for (int i = 0; i < steps; i++)
            {
                double to = delta == 0 ? from : direction * GetShaftAngle(fromAngle + delta * (i + 1) / steps);
                if (preview)
                {
                    double limit = Math.Min(left?.GetMoveLimit(motionL, from, to, time) ?? 1, right?.GetMoveLimit(motionR, from, to, time) ?? 1);
                    if (limit < 1)
                    {
                        if (limit == 0 || AngleTransform == null) return (i + limit) / steps;
                        double start = fromAngle + delta * i / steps;
                        double end = fromAngle + delta * (i + 1) / steps;
                        double fraction = MechanicalRotor.GetNetworkContactFraction(this, start, end, direction * from, direction * to, limit);
                        return (i + fraction) / steps;
                    }
                    if (i == steps - 1) return 1;
                }

                float leftStroke = left?.Advance(ref motionL, from, to, time) ?? 0;
                float rightStroke = right?.Advance(ref motionR, from, to, time) ?? 0;
                if (!preview)
                {
                    travel += Math.Abs(to - from);
                    if (leftStroke > 0) onImpact(false, leftStroke);
                    if (rightStroke > 0) onImpact(true, rightStroke);
                }
                from = to;
            }
            return 1;
        }

        void onIdleTick(float dt)
        {
            if (left == null && right == null) return;
            if (network != null && network.Valid && (Api.Side == EnumAppSide.Client || network.fullyLoaded)) return;
            double angle = network?.TotalAngleRad ?? 0;
            movePounders(ref leftMotion, ref rightMotion, angle, angle, dt, false);
            updateColliders(dt);
        }

        void onImpact(bool right, float stroke)
        {
            if (Api.Side == EnumAppSide.Client) OnClientSideImpact(right);
            else bepu.OnPounderImpact(right, stroke);
        }

        void updateColliders(float dt)
        {
            int index = Block.CollisionBoxes.Length;
            if (toggle != null)
            {
                toggle.Update(Api, toggleCollider, UnwrappedAngleRad, index, dt);
                index += toggle.Geometry.Boxes.Length;
            }
            updatePounder(left, LeftHeight, ref index, dt);
            updatePounder(right, RightHeight, ref index, dt);
        }

        void updatePounder(PulverizerPounder pounder, double height, ref int index, float dt)
        {
            if (pounder == null) return;
            var pose = new ColliderTransform(Position.X, Position.Y + height, Position.Z);
            pounder.Collider.Update(Api, Position, pounder.Geometry.Boxes, pose, index, dt);
            index += pounder.Geometry.Boxes.Length;
        }

        public Cuboidf[] GetMovingSelectionBoxes(Cuboidf[] baseBoxes)
        {
            double angle = UnwrappedAngleRad;
            if (selectionBoxes != null && selectionPose == (angle, LeftHeight, RightHeight)) return selectionBoxes;

            selectionPose = (angle, LeftHeight, RightHeight);
            Cuboidf[] boxes = toggle?.GetSelectionBoxes(angle, baseBoxes) ?? baseBoxes;
            if (left != null) boxes = left.Geometry.GetSelectionBoxes(new ColliderTransform(0, LeftHeight, 0), boxes);
            if (right != null) boxes = right.Geometry.GetSelectionBoxes(new ColliderTransform(0, RightHeight, 0), boxes);
            return selectionBoxes = boxes;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);
            if (Api?.Side == EnumAppSide.Client && network != null && network.Speed != 0) return;
            leftMotion.Height = tree.GetDouble("leftPounderHeight");
            leftMotion.Velocity = tree.GetDouble("leftPounderVelocity");
            rightMotion.Height = tree.GetDouble("rightPounderHeight");
            rightMotion.Velocity = tree.GetDouble("rightPounderVelocity");
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetDouble("leftPounderHeight", LeftHeight);
            tree.SetDouble("leftPounderVelocity", leftMotion.Velocity);
            tree.SetDouble("rightPounderHeight", RightHeight);
            tree.SetDouble("rightPounderVelocity", rightMotion.Velocity);
        }

        void unregisterColliders()
        {
            selectionBoxes = null;
            toggleCollider.Unregister(Api);
            left?.Collider.Unregister(Api);
            right?.Collider.Unregister(Api);
        }

        public override void OnBlockRemoved()
        {
            unregisterColliders();
            base.OnBlockRemoved();
        }

        public override void OnBlockUnloaded()
        {
            unregisterColliders();
            base.OnBlockUnloaded();
        }

        Vec3d hitPos = new Vec3d();

        internal void OnClientSideImpact(bool right)
        {
            if (bepu.ToggleStack == null) return;

            Vec4f offset = right ? rightOffset : leftOffset;
            int slotid = right ? 0 : 1;

            hitPos.Set(Position.X + 0.5f + offset.X, Position.InternalY + offset.Y, Position.Z + 0.5f + offset.Z);

            Api.World.PlaySoundAt(hitSound, hitPos.X, hitPos.Y, hitPos.Z, null, true, 8);

            if (bepu.CanCrush(right) && !bepu.Inventory[slotid].Empty)
            {
                ItemStack stack = bepu.Inventory[slotid].Itemstack;

                Api.World.PlaySoundAt(crushSound, hitPos.X, hitPos.Y, hitPos.Z, null, true, 8);

                dustParticles.Color = bitsParticles.Color = stack.Collectible.GetRandomColor(Api as ICoreClientAPI, stack);
                dustParticles.Color &= 0xffffff;
                dustParticles.Color |= (200 << 24);

                dustParticles.MinPos.Set(hitPos.X - 1 / 32f, hitPos.Y, hitPos.Z - 1 / 32f);
                bitsParticles.MinPos.Set(hitPos.X - 1 / 32f, hitPos.Y, hitPos.Z - 1 / 32f);

                slideDustParticles.MinPos.Set(right ? rightSlidePos : leftSlidePos);
                slideDustParticles.Color = dustParticles.Color;

                Api.World.SpawnParticles(bitsParticles);
                Api.World.SpawnParticles(dustParticles);
                Api.World.SpawnParticles(slideDustParticles);
            }
        }
    }
}
