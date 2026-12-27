using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using static Vintagestory.GameContent.Mechanics.MechanicalCollisionGeometry;

namespace Vintagestory.GameContent.Mechanics
{
    public class HelveHammerProperties
    {
        public required string HingeElement;
        public required string[] HeadElements;
        public required string[] ContactElements;
        public required string[] WoodElements;
        public required string[] MetalElements;
        public double WoodDensity;
        public double MetalDensity;
        public double LoadScale;

        public static HelveHammerProperties Load(ICoreAPI api, ItemStack stack)
        {
            HelveHammerProperties properties = stack.Collectible.Attributes?["helveHammerPhysics"].AsObject<HelveHammerProperties>()
                ?? throw new ArgumentException("The fitted hammer requires helveHammerPhysics metadata.");
            Dictionary<string, double> densities = ObjectCacheUtil.GetOrCreate(api, "helveHammerMetalDensities", () =>
            {
                Dictionary<string, double> values = [];
                var variants = JsonObject.FromJson(api.Assets.Get(new AssetLocation("worldproperties/block/metal.json")).ToText())["variants"].AsArray()
                    ?? throw new ArgumentException("Metal properties require a variants array.");
                foreach (var variant in variants)
                {
                    string code = variant["code"].AsString() ?? throw new ArgumentException("Metal properties require a material code.");
                    values[code] = variant["density"].AsDouble();
                }
                return values;
            });
            string metal = stack.Collectible.Variant["metal"];
            properties.MetalDensity = metal != null && densities.TryGetValue(metal, out double density) ? density : stack.Collectible.GetMaterialDensity(null!, api.World, new DummySlot(stack));
            return properties;
        }
    }

    public struct HelveHammerMotion
    {
        public double Angle;
        public double AngularVelocity;
        public double Travel;
        public double LiftWork;
        public double InertiaIntegral;
    }

    public sealed class HelveHammerKinematics
    {
        const int rotationSamples = 1440;
        const int sweepDegrees = 90;
        const int maxSteps = rotationSamples * 2;
        const double angleTolerance = 0.000001;
        const double mechanicalInertiaScale = 5 / 0.1; // five radians /per speed unit, with a tenth second torque step
        static readonly double gravity = GlobalConstants.GravityPerSecond * 60;
        public const double MaxTimeStep = 1.0 / 240;
        public const double PhaseStep = Math.Tau / rotationSamples;

        readonly double[] liftAngles = new double[rotationSamples];
        readonly MechanicalCollisionGeometry geometry;
        readonly Vec3d hinge;
        readonly Vec3d placedHinge;
        readonly double rotationY;
        readonly double momentY;
        readonly double momentZ;
        readonly Cuboidd[] heads;
        readonly double maximumLift;

        public Cuboidd[] CollisionBoxes { get; }
        public double Mass { get; }
        public double Inertia { get; }
        public Vec3d CenterOfMass { get; }
        public double LoadScale { get; }

        public HelveHammerKinematics(MechanicalCollisionGeometry hammerGeometry, HelveHammerProperties properties, double rotationY, Cuboidd[] cams, System.Func<double, ColliderTransform>? camPose)
        {
            if (string.IsNullOrEmpty(properties.HingeElement)) throw new ArgumentException("Helve hammer geometry requires a hinge element.");
            foreach (string[] selectors in new[] { properties.HeadElements, properties.ContactElements, properties.WoodElements, properties.MetalElements })
            {
                if (selectors == null || Array.Exists(selectors, string.IsNullOrEmpty)) throw new ArgumentException("Helve hammer geometry requires valid element selectors.");
            }
            if (!double.IsFinite(properties.WoodDensity) || properties.WoodDensity <= 0 || !double.IsFinite(properties.MetalDensity) || properties.MetalDensity <= 0 || !double.IsFinite(properties.LoadScale) || properties.LoadScale <= 0)
            {
                throw new ArgumentException("Helve hammer geometry requires positive densities and load scale.");
            }
            this.rotationY = rotationY * GameMath.DEG2RAD_DOUBLE;
            geometry = hammerGeometry;
            LoadScale = properties.LoadScale;
            Cuboidd[] hinges = hammerGeometry.GetBoxes([properties.HingeElement]);
            heads = hammerGeometry.GetBoxes(properties.HeadElements);
            CollisionBoxes = hammerGeometry.Boxes;
            if (hinges.Length != 1 || heads.Length == 0 || CollisionBoxes.Length == 0) throw new ArgumentException("Helve hammer geometry requires one hinge, a head and collision elements.");
            hinge = new(hinges[0].MidX, hinges[0].MidY, hinges[0].MidZ);
            double sinY = Math.Sin(this.rotationY);
            double cosY = Math.Cos(this.rotationY);
            placedHinge = new(0.5 + cosY * (hinge.X - 0.5) + sinY * (hinge.Z - 0.5), hinge.Y, 0.5 - sinY * (hinge.X - 0.5) + cosY * (hinge.Z - 0.5));

            Cuboidd[] wood = hammerGeometry.GetBoxes(properties.WoodElements);
            Cuboidd[] metal = properties.MetalElements.SequenceEqual(properties.HeadElements) ? heads : hammerGeometry.GetBoxes(properties.MetalElements);
            calculateMass(wood, metal, properties.WoodDensity, properties.MetalDensity, out double mass, out double inertia, out Vec3d center);
            Mass = mass;
            Inertia = inertia;
            CenterOfMass = center;
            momentY = mass * (center.Y - hinge.Y);
            momentZ = mass * (center.Z - hinge.Z);
            if (camPose == null) return;

            Cuboidd[] followers = hammerGeometry.GetBoxes(properties.ContactElements);
            if (followers.Length == 0 || cams.Length == 0) throw new ArgumentException("Helve hammer geometry requires cam and follower contact elements.");
            BoxTransform transform = new();
            TransformedCuboidd[][] sweep = createContactSweep(followers, transform);
            var lobes = createBoxes(cams.Length);
            var contact = createBoxes(followers.Length);
            for (int sample = 0; sample < rotationSamples; sample++)
            {
                transform.SetPose(camPose(sample * PhaseStep));
                transformBoxes(transform, cams, lobes);
                liftAngles[sample] = findLift(followers, sweep, lobes, transform, contact);
            }
            maximumLift = liftAngles.Max();
        }

        public double GetLiftAngle(double phase)
        {
            double sample = GameMath.Mod(phase, Math.Tau) / PhaseStep;
            int sampleIndex = (int)sample;
            int first = sampleIndex % rotationSamples;
            return liftAngles[first] + (liftAngles[(first + 1) % rotationSamples] - liftAngles[first]) * (sample - sampleIndex);
        }

        public double GetLiftSlope(double phase) => (GetLiftAngle(phase + PhaseStep / 2) - GetLiftAngle(phase - PhaseStep / 2)) / PhaseStep;

        public double GetGravityTorque(double angle) => gravity * (momentY * Math.Sin(angle) - momentZ * Math.Cos(angle));

        public double GetLiftingTorque(HelveHammerMotion motion, double phase, double angularSpeed)
        {
            double lift = GetLiftAngle(phase);
            double slope = GetLiftSlope(phase);
            return isLifting(motion, lift, slope, angularSpeed) ? GetGravityTorque(lift) * slope : 0;
        }

        public double GetEffectiveInertia(HelveHammerMotion motion, double phase, double angularSpeed)
        {
            double slope = GetLiftSlope(phase);
            return isLifting(motion, GetLiftAngle(phase), slope, angularSpeed) ? Inertia * slope * slope * mechanicalInertiaScale * LoadScale : 0;
        }

        public int Advance(ref HelveHammerMotion motion, double fromPhase, double toPhase, double dt, double strikeAngle, bool measureLoad = false)
        {
            int hits = 0;
            if (dt < 0 || !double.IsFinite(dt) || !double.IsFinite(fromPhase) || !double.IsFinite(toPhase)) return 0;
            double travel = toPhase - fromPhase;
            if (!double.IsFinite(travel)) return 0;
            // At extreme speed resolve the first two turns, then keep the follower above the lobes.
            double fraction = Math.Abs(travel) > maxSteps * PhaseStep ? maxSteps * PhaseStep / Math.Abs(travel) : 1;
            travel *= fraction;
            dt *= fraction;
            int steps = (int)Math.Min(maxSteps, Math.Max(1, Math.Ceiling(Math.Max(dt / MaxTimeStep, Math.Abs(travel) / PhaseStep))));
            double stepTime = dt / steps;
            double phaseStep = travel / steps;
            double phase = fromPhase;
            for (int step = 0; step < steps; step++)
            {
                double nextPhase = fromPhase + phaseStep * (step + 1);
                double acceleration = GetGravityTorque(motion.Angle) / Inertia;
                double velocity = motion.AngularVelocity + acceleration * stepTime;
                double angle = motion.Angle + (motion.AngularVelocity + velocity) * stepTime / 2;
                double lift = GetLiftAngle(nextPhase);
                double floor = Math.Max(strikeAngle, lift);
                if (angle < floor)
                {
                    if (floor == strikeAngle && motion.Angle > strikeAngle && velocity < 0) hits++;
                    // The cam supports the follower without launching it when the lobe releases.
                    velocity = floor > strikeAngle && stepTime > 0 ? Math.Min(0, (floor - motion.Angle) / stepTime) : 0;
                    angle = floor;
                }
                if (measureLoad && phaseStep != 0)
                {
                    double distance = Math.Abs(phaseStep);
                    motion.Travel += distance;
                    double start = Math.Max(strikeAngle, Math.Max(motion.Angle, GetLiftAngle(phase)));
                    if (lift > start)
                    {
                        double rise = lift - start;
                        motion.LiftWork -= GetGravityTorque(start + rise / 2) * rise * LoadScale;
                        motion.InertiaIntegral += Inertia * mechanicalInertiaScale * LoadScale * rise * rise / distance;
                    }
                }
                motion.Angle = angle;
                motion.AngularVelocity = velocity;
                phase = nextPhase;
            }
            if (fraction < 1)
            {
                motion.Angle = Math.Max(motion.Angle, maximumLift);
                motion.AngularVelocity = 0;
                if (measureLoad) motion.Travel += Math.Abs(toPhase - fromPhase) - Math.Abs(travel);
            }
            return hits;
        }

        public double GetStrikeAngle(double height)
        {
            double low = 0;
            double high = sweepDegrees * GameMath.DEG2RAD_DOUBLE;
            BoxTransform transform = new();
            TransformedCuboidd box = new();
            for (int iteration = 0; iteration < 28; iteration++)
            {
                double angle = (low + high) / 2;
                double bottom = double.MaxValue;
                transform.SetPose(GetHammerTransform(angle));
                foreach (Cuboidd head in heads)
                {
                    transform.Transform(head, box);
                    bottom = Math.Min(bottom, box.BoundsY1);
                }
                if (bottom < height) low = angle;
                else high = angle;
            }
            return high;
        }

        public ColliderTransform GetHammerTransform(double angle, BlockPos? position = null)
        {
            double sinY = Math.Sin(rotationY / 2);
            double cosY = Math.Cos(rotationY / 2);
            double sinX = Math.Sin(-angle / 2);
            double cosX = Math.Cos(-angle / 2);
            ColliderTransform rotation = new(0, 0, 0, cosY * sinX, sinY * cosX, -sinY * sinX, cosY * cosX);
            rotation.TransformPoint(hinge.X, hinge.Y, hinge.Z, out double x, out double y, out double z);
            x = placedHinge.X - x;
            y = placedHinge.Y - y;
            z = placedHinge.Z - z;
            if (position != null)
            {
                x += position.X;
                y += position.Y;
                z += position.Z;
            }
            return new(x, y, z, rotation.QuaternionX, rotation.QuaternionY, rotation.QuaternionZ, rotation.QuaternionW);
        }

        public Cuboidf[] GetSelectionBoxes(double angle, Cuboidf[] baseBoxes) => geometry.GetSelectionBoxes(GetHammerTransform(angle), baseBoxes);

        public Cuboidd[] CreateOperatingEnvelope(double currentAngle)
        {
            return geometry.GetRotationEnvelope(angle => GetHammerTransform(angle), 0, Math.Max(currentAngle, maximumLift), hinge);
        }

        static bool isLifting(HelveHammerMotion motion, double lift, double slope, double speed) => lift > 0 && motion.Angle <= lift + angleTolerance && slope * speed > 0;

        TransformedCuboidd[][] createContactSweep(Cuboidd[] follower, BoxTransform transform)
        {
            TransformedCuboidd[][] sweep = new TransformedCuboidd[sweepDegrees + 1][];
            for (int i = 0; i < sweep.Length; i++)
            {
                sweep[i] = createBoxes(follower.Length);
                transform.SetPose(GetHammerTransform(i * GameMath.DEG2RAD_DOUBLE));
                transformBoxes(transform, follower, sweep[i]);
            }
            return sweep;
        }

        double findLift(Cuboidd[] follower, TransformedCuboidd[][] sweep, TransformedCuboidd[] cams, BoxTransform transform, TransformedCuboidd[] contact)
        {
            int lastContact = sweep.Length - 1;
            while (lastContact >= 0 && !overlaps(sweep[lastContact], cams)) lastContact--;
            if (lastContact < 0) return 0;
            if (lastContact == sweep.Length - 1) throw new ArgumentException("The helve hammer cannot clear its cam.");
            double low = lastContact * GameMath.DEG2RAD_DOUBLE;
            double high = (lastContact + 1) * GameMath.DEG2RAD_DOUBLE;
            for (int iteration = 0; iteration < 20; iteration++)
            {
                double angle = (low + high) / 2;
                transform.SetPose(GetHammerTransform(angle));
                transformBoxes(transform, follower, contact);
                if (overlaps(contact, cams)) low = angle;
                else high = angle;
            }
            return high;
        }

        static bool overlaps(TransformedCuboidd[] follower, TransformedCuboidd[] cams)
        {
            foreach (TransformedCuboidd box in follower)
            {
                foreach (TransformedCuboidd cam in cams)
                {
                    if (cam.Intersects(box)) return true;
                }
            }
            return false;
        }

        static TransformedCuboidd[] createBoxes(int count)
        {
            TransformedCuboidd[] boxes = new TransformedCuboidd[count];
            for (int i = 0; i < count; i++) boxes[i] = new();
            return boxes;
        }

        static void transformBoxes(BoxTransform transform, Cuboidd[] boxes, TransformedCuboidd[] destination)
        {
            for (int i = 0; i < boxes.Length; i++) transform.Transform(boxes[i], destination[i]);
        }

        void calculateMass(Cuboidd[] wood, Cuboidd[] metal, double woodDensity, double metalDensity, out double mass, out double inertia, out Vec3d center)
        {
            Cuboidd[] solids = [.. wood, .. metal];
            foreach (Cuboidd box in solids)
            {
                if (box is RotatedCuboidd rotated && rotated.IsRotated()) throw new ArgumentException("Helve mass elements must be unrotated physical solids.");
            }
            double[] xs = solids.SelectMany(box => new[] { box.X1, box.X2 }).Distinct().Order().ToArray();
            double[] ys = solids.SelectMany(box => new[] { box.Y1, box.Y2 }).Distinct().Order().ToArray();
            double[] zs = solids.SelectMany(box => new[] { box.Z1, box.Z2 }).Distinct().Order().ToArray();
            mass = 0;
            inertia = 0;
            center = new();
            // Metal replaces the wood at the head joint instead of counting the overlap twice.
            for (int x = 1; x < xs.Length; x++)
            {
                for (int y = 1; y < ys.Length; y++)
                {
                    for (int z = 1; z < zs.Length; z++)
                    {
                        double cx = (xs[x] + xs[x - 1]) / 2;
                        double cy = (ys[y] + ys[y - 1]) / 2;
                        double cz = (zs[z] + zs[z - 1]) / 2;
                        double density = contains(metal, cx, cy, cz) ? metalDensity : contains(wood, cx, cy, cz) ? woodDensity : 0;
                        double width = xs[x] - xs[x - 1];
                        double height = ys[y] - ys[y - 1];
                        double length = zs[z] - zs[z - 1];
                        double partMass = width * height * length * density;
                        mass += partMass;
                        center.Add(cx * partMass, cy * partMass, cz * partMass);
                        inertia += partMass * ((cy - hinge.Y) * (cy - hinge.Y) + (cz - hinge.Z) * (cz - hinge.Z) + (height * height + length * length) / 12);
                    }
                }
            }
            if (!double.IsFinite(inertia) || inertia <= 0 || !double.IsFinite(mass) || mass <= 0) throw new ArgumentException("Helve hammer geometry requires physical mass.");
            center.Mul(1 / mass);
        }

        static bool contains(Cuboidd[] boxes, double x, double y, double z)
        {
            foreach (Cuboidd box in boxes)
            {
                if (x > box.X1 && x < box.X2 && y > box.Y1 && y < box.Y2 && z > box.Z1 && z < box.Z2) return true;
            }
            return false;
        }
    }
}
