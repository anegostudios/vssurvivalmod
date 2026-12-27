using System;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics
{
    public class MechanicalPowerPart(BEBehaviorMPBase owner, BlockFacing? gearFace, int index)
    {
        public BEBehaviorMPBase Owner { get; } = owner;
        public BlockFacing? GearFace { get; } = gearFace;
        public int Index { get; set; } = index;
        public float Torque { get; set; }
        public float Resistance { get; set; }
        public float AirResistance { get; set; }
        public float FrictionResistance { get; set; }
        public float AppliedFrictionResistance { get; set; }
        public float Inertia { get; set; }
        public float Load { get; set; }
        public float MaxTorque { get; } = owner.GetMaxTorque(gearFace);
        public float Strain { get; private set; }
        readonly float gearedRatio = owner.GearedRatio;
        readonly LinkageAngleTransform? angleTransform = owner.AngleTransform;

        public LinkageAngleTransform? AngleTransform => GearFace == null ? Owner.AngleTransform : angleTransform;

        public double GetRatio(double angle) => (GearFace == null ? Owner.GearedRatio : gearedRatio) * (AngleTransform?.GetSpeedFactor(angle) ?? 1);

        // About 24 seconds from cold at 125% load and 2.4 at 200%
        public void UpdateStrain(float dt, float limitScale)
        {
            float limit = MaxTorque * limitScale;
            if (limit <= 0)
            {
                Strain = 0;
                return;
            }

            float overload = Load / limit - 1;
            Strain = overload > 0 ? Strain + dt * Math.Min(1, overload * (1 + 4 * overload) / 12) : Math.Max(0, Strain - dt / 10);
        }
    }
}
