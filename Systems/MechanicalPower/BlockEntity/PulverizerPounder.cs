using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics;

public struct PulverizerMotion
{
    public double Height;
    public double Velocity;
    public double Rise;
}

public sealed class PulverizerPounder
{
    const double period = Math.PI / 2;
    public const double PhaseStep = period / 24;
    public const int MaxSteps = 256;
    const double tolerance = 0.000001;
    const double feedHeight = 1.0 / 32;
    static readonly double gravity = GlobalConstants.GravityPerSecond * 60;

    readonly double radius, thickness, reach, tabBottom, tabHeight;
    readonly double phaseOffset, corner, release, lift, rest;
    readonly double emptyStop, loadedStop;
    readonly double emptyPickup, loadedPickup;
    readonly ItemSlot input;

    public MechanicalCollisionGeometry Geometry { get; }
    public MechanicalPartCollider Collider { get; } = new();

    public static AssetLocation GetShape(ItemStack pounder, string side)
    {
        string code = pounder.Collectible.Attributes?["pulverizerShapes"][side].AsString()
            ?? throw new InvalidOperationException($"Pounder {pounder.Collectible.Code} has no pulverizerShapes {side} shape");
        return AssetLocation.Create(code, pounder.Collectible.Code.Domain);
    }

    public PulverizerPounder(ICoreAPI api, ItemStack pounder, string side, bool capped, ItemSlot input, float rotationY, Cuboidd? cam)
    {
        this.input = input;
        var shapes = pounder.Collectible.Attributes?["pulverizerShapes"];
        string? cap = shapes?["cap"].AsString();
        string? follower = shapes?["follower"].AsString();
        if (shapes == null || cap == null || follower == null) throw new ArgumentException($"Missing pulverizerShapes elements for {pounder.Collectible.Code}.");

        CompositeShape source = new()
        {
            Base = GetShape(pounder, side),
            rotateY = rotationY,
            SelectiveElements = shapes["selectiveElements"].AsArray<string>(),
            IgnoreElements = capped ? null : [cap]
        };
        Geometry = MechanicalCollisionGeometry.Get(api, source, mergeAdjacent: true);
        Cuboidd[] caps = Geometry.GetBoxes([cap]);
        Cuboidd[] tabs = ShapeColliderBuilder.Build(Geometry.Shape, [follower]);
        if (caps.Length != 1 || tabs.Length != 1) throw new ArgumentException($"Expected one cap and follower on {source.Base}.");

        rest = BEPulverizer.BedHeight - caps[0].Y1;
        if (cam == null) return;

        Cuboidd tab = tabs[0];
        radius = cam.HalfExtentY;
        thickness = cam.HalfExtentZ;
        reach = cam.MidZ - tab.Z2;
        tabBottom = tab.Y1 - cam.MidY;
        tabHeight = tab.Height;
        if (cam is RotatedCuboidd rotated)
        {
            double[] matrix = rotated.GetRotationMatrix();
            phaseOffset = Math.Atan2(matrix[6], matrix[5]);
        }

        double tip = Math.Sqrt(radius * radius + thickness * thickness);
        if (reach <= thickness || reach >= tip) throw new ArgumentException($"Invalid toggle reach for {source.Base}.");
        double angle = Math.Acos(reach / tip);
        double halfAngle = Math.Atan2(thickness, radius);
        corner = angle - halfAngle;
        release = angle + halfAngle;
        lift = Math.Sqrt(tip * tip - reach * reach) - tabBottom;
        if (lift <= feedHeight + tabHeight || lift <= rest + tabHeight) throw new ArgumentException($"Insufficient cam clearance for {source.Base}.");
        emptyPickup = Math.Max(0, Math.Asin((tabBottom + rest) / tip) - halfAngle);
        loadedPickup = Math.Asin((tabBottom + feedHeight) / tip) - halfAngle;
        emptyStop = getStop(rest);
        loadedStop = getStop(feedHeight);
    }

    public void Seat(ref PulverizerMotion motion, double phase)
    {
        double floor = input.Empty ? rest : feedHeight;
        if (radius == 0) motion = new PulverizerMotion { Height = floor };
        else if (motion.Height == 0) motion.Height = Math.Max(floor, getSupport(GameMath.Mod(phase + phaseOffset, period)));
    }

    // The arm dropping traps the tab once the pounder bottoms out.
    double getStop(double floor)
    {
        double top = tabBottom + floor + tabHeight;
        return Math.Atan2(top, reach) + Math.Asin(thickness / Math.Sqrt(top * top + reach * reach));
    }

    double getSupport(double phase)
    {
        if (phase > release) return 0;
        var (sin, cos) = Math.SinCos(phase);
        return (phase < corner ? radius * sin + thickness * cos : (radius - reach * cos) / sin) - tabBottom;
    }

    bool isBelowArm(double phase, double height)
    {
        if (phase < emptyStop - tolerance || phase > release + tolerance) return false;
        if (phase >= release - tolerance) return height < lift - tolerance;
        return height + tabHeight <= getSupport(phase) + tolerance;
    }

    public double GetMoveLimit(PulverizerMotion motion, double from, double to, double dt)
    {
        if (to >= from || radius == 0) return 1;

        double phase = GameMath.Mod(from + phaseOffset, period);
        double stop = input.Empty ? emptyStop : loadedStop;
        double distance = phase - stop;
        if (!isBelowArm(phase, motion.Height))
        {
            if (phase <= release + tolerance) distance += period;
            else
            {
                double entry = phase - release;
                if (entry > from - to) return 1;

                double time = entry * dt / (from - to);
                double height = motion.Height + time * (motion.Velocity - gravity * time / 2);
                if (height + tabHeight > lift) distance = entry;
            }
        }
        else if (motion.Height + tabHeight > lift) return 0;

        return distance <= tolerance ? 0 : Math.Min(1, distance / (from - to));
    }

    public float Advance(ref PulverizerMotion motion, double from, double to, double dt)
    {
        double floor = input.Empty ? rest : feedHeight;
        if (radius == 0)
        {
            motion.Height = floor;
            return 0;
        }

        double pickup = input.Empty ? emptyPickup : loadedPickup;
        double travel = to - from;
        double phase = GameMath.Mod(from + phaseOffset, period);
        int steps = (int)Math.Clamp(Math.Ceiling(Math.Abs(travel) / PhaseStep), 1, MaxSteps);
        double step = travel / steps;
        double time = dt / steps;
        float stroke = 0;
        for (int i = 0; i < steps; i++)
        {
            double next = GameMath.Mod(phase + step, period);
            double elapsed = time;
            bool below = isBelowArm(phase, motion.Height);
            if (step > 0 && phase <= release && phase + step > release && !below)
            {
                motion.Rise += Math.Max(0, lift - motion.Height);
                motion.Height = lift;
                motion.Velocity = 0;
                elapsed *= (phase + step - release) / step;
            }

            double height = motion.Height + elapsed * (motion.Velocity - gravity * elapsed / 2);
            bool trapped = next >= emptyStop - tolerance && next <= release && (below || phase > release && step < 0);
            if (trapped && next < release - tolerance)
            {
                var (sin, cos) = Math.SinCos(next);
                double ceiling = (reach * sin - thickness) / cos - tabBottom - tabHeight;
                if (height > ceiling)
                {
                    motion.Height = Math.Max(floor, ceiling);
                    motion.Velocity = 0;
                    phase = next;
                    continue;
                }
            }

            double bottom = trapped ? floor : Math.Max(getSupport(next), floor);
            if (height <= bottom)
            {
                // The pounder can strike and start its next lift in the same step.
                bool hit = bottom == floor;
                if (!hit && height <= floor && step > 0 && next >= pickup && next - pickup < step)
                {
                    double untilPickup = time * (1 - (next - pickup) / step);
                    hit = motion.Height + untilPickup * (motion.Velocity - gravity * untilPickup / 2) <= floor;
                }
                if (hit && motion.Height > floor)
                {
                    double drop = motion.Height - floor + motion.Velocity * motion.Velocity / (2 * gravity);
                    stroke = (float)Math.Min(1, drop / (lift - floor));
                    motion.Height = floor;
                }
                motion.Rise += Math.Max(0, bottom - Math.Max(motion.Height, floor));
                motion.Height = bottom;
                motion.Velocity = 0;
            }
            else
            {
                motion.Height = height;
                motion.Velocity -= gravity * elapsed;
            }
            phase = next;
        }
        return stroke;
    }
}
