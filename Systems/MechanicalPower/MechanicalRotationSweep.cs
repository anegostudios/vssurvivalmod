using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using static Vintagestory.GameContent.Mechanics.MechanicalCollisionGeometry;

namespace Vintagestory.GameContent.Mechanics;

public sealed class MechanicalRotationSweep
{
    const double maxArcStep = 15 * GameMath.DEG2RAD_DOUBLE;
    const double motionTolerance = 0.00001;
    const double contactTolerance = 0.00000001;

    readonly Cuboidd[] boxes;
    readonly double[] radii;
    readonly EnumAxis? axis;
    readonly Vec3d pivot;
    readonly Vec3d worldPivot = new();
    readonly Vec3d point = new();
    readonly System.Func<double, ColliderTransform> pose;
    readonly BoxTransform transform = new();
    readonly TransformedCuboidd movingBox = new();
    readonly Cuboidd bounds = new();
    double start = double.NaN;
    double stepLimit;
    double travel;

    public Cuboidd Bounds { get; } = new();
    public Cuboidd[] BoxBounds { get; }

    public int ContactBoxIndex { get; private set; }

    /// <summary>
    /// The pose maps a shaft angle in radians to world space around a fixed world axis through the local pivot.
    /// The boxes, pivot and pose function must stay fixed for the lifetime of the sweep.
    /// Pass null for an arbitrary axis to bound motion in all three dimensions.
    /// </summary>
    public MechanicalRotationSweep(Cuboidd[] boxes, Vec3d pivot, EnumAxis? axis, System.Func<double, ColliderTransform> pose)
    {
        this.boxes = boxes;
        this.axis = axis;
        this.pivot = pivot;
        this.pose = pose;
        BoxBounds = new Cuboidd[boxes.Length];
        radii = new double[boxes.Length];
        for (int i = 0; i < boxes.Length; i++)
        {
            BoxBounds[i] = new Cuboidd();
            radii[i] = getRadius(boxes[i], pivot);
        }
    }

    static double getRadius(Cuboidd box, Vec3d pivot)
    {
        Cuboidd local = box is RotatedCuboidd rotated ? rotated.GetAABB() : box;
        double dx = Math.Max(Math.Abs(local.X1 - pivot.X), Math.Abs(local.X2 - pivot.X));
        double dy = Math.Max(Math.Abs(local.Y1 - pivot.Y), Math.Abs(local.Y2 - pivot.Y));
        double dz = Math.Max(Math.Abs(local.Z1 - pivot.Z), Math.Abs(local.Z2 - pivot.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    static void include(Cuboidd bounds, Cuboidd box)
    {
        bounds.Set(Math.Min(bounds.X1, box.X1), Math.Min(bounds.Y1, box.Y1), Math.Min(bounds.Z1, box.Z1), Math.Max(bounds.X2, box.X2), Math.Max(bounds.Y2, box.Y2), Math.Max(bounds.Z2, box.Z2));
    }

    public void Begin(double from, double to, double maxStep = maxArcStep)
    {
        if (start == from && travel == to - from && stepLimit == maxStep) return;
        start = from;
        travel = to - from;
        stepLimit = maxStep;
        // A stationary obstacle must be met within the first turn.
        double arc = Math.Clamp(travel, -Math.Tau, Math.Tau);
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(arc) / maxStep));
        double step = arc / steps;
        for (int sample = 0; sample <= (arc == 0 ? 0 : steps); sample++)
        {
            ColliderTransform current = pose(start + step * sample);
            if (sample == 0) current.TransformPoint(pivot, worldPivot);
            transform.SetPose(current);
            for (int i = 0; i < boxes.Length; i++)
            {
                transform.Transform(boxes[i], movingBox);
                if (sample == 0) movingBox.GetAABB(BoxBounds[i]);
                else include(BoxBounds[i], movingBox.GetAABB(bounds));
            }
        }

        // Bound the arc between samples without extending the sail along its shaft.
        double deviation = 1 - Math.Cos(step / 2);
        for (int i = 0; i < boxes.Length; i++)
        {
            double pad = radii[i] * deviation;
            Cuboidd box = BoxBounds[i];
            box.GrowBy(axis == EnumAxis.X ? 0 : pad, axis == EnumAxis.Y ? 0 : pad, axis == EnumAxis.Z ? 0 : pad);
            if (i == 0) Bounds.Set(box);
            else include(Bounds, box);
        }
    }

    public bool Intersects(Collider collider)
    {
        foreach (Cuboidd box in BoxBounds)
        {
            if (collider.Intersects(box)) return true;
        }
        return false;
    }

    public double GetMotionFraction(TransformedCuboidd obstacle, double limit = 1)
    {
        obstacle.GetAABB(bounds);
        for (int i = 0; i < boxes.Length; i++)
        {
            if (!BoxBounds[i].Intersects(bounds)) continue;
            if (travel == 0)
            {
                setBox(i, 0);
                if (!overlaps(obstacle)) continue;
                ContactBoxIndex = i;
                return 0;
            }

            double end = Math.Min(limit, Math.Tau / Math.Abs(travel));
            double hit = findContact(i, obstacle, end);
            if (hit == 0) return 0;
            if (hit < end) limit = hit;
        }
        return limit;
    }

    public double GetMotionFraction(MechanicalRotationSweep other, double limit)
    {
        for (int i = 0; i < boxes.Length; i++)
        {
            if (!BoxBounds[i].Intersects(other.Bounds)) continue;
            for (int j = 0; j < other.boxes.Length; j++)
            {
                if (!BoxBounds[i].Intersects(other.BoxBounds[j])) continue;
                limit = findContact(i, other.movingBox, limit, other, j);
                if (limit == 0) return 0;
            }
        }
        return limit;
    }

    void setBox(int index, double fraction)
    {
        transform.SetPose(pose(start + travel * fraction));
        transform.Transform(boxes[index], movingBox);
    }

    double findContact(int index, TransformedCuboidd obstacle, double end, MechanicalRotationSweep? other = null, int otherIndex = 0)
    {
        double distance = Math.Abs(travel) * radii[index];
        if (other != null) distance += Math.Abs(other.travel) * other.radii[otherIndex];

        // Held contacts do not need to subdivide the same arc on every tick.
        double probe = Math.Min(end, 2 * motionTolerance / distance);
        setBox(index, probe);
        other?.setBox(otherIndex, probe);
        double hit = overlaps(obstacle) ? 0 : getMotionFraction(index, obstacle, 0, end, other, otherIndex);
        if (hit >= end) return end;

        ContactBoxIndex = index;
        return hit * distance <= 2 * motionTolerance ? 0 : hit;
    }

    bool overlaps(TransformedCuboidd obstacle)
    {
        return movingBox.TryGetContact(obstacle, 0, out var contact) && contact.Separation < -contactTolerance;
    }

    double getMotionFraction(int index, TransformedCuboidd obstacle, double from, double to, MechanicalRotationSweep? other, int otherIndex)
    {
        double middle = (from + to) / 2;
        double halfTime = (to - from) / 2;
        double halfAngle = Math.Abs(travel) * halfTime;
        double reach = radii[index] * halfAngle;
        double otherAngle = other == null ? 0 : Math.Abs(other.travel) * halfTime;
        double otherReach = other == null ? 0 : other.radii[otherIndex] * otherAngle;
        setBox(index, middle);
        other?.setBox(otherIndex, middle);
        if (!movingBox.TryGetContact(obstacle, reach + otherReach, out var contact)) return to;

        if (contact.Separation >= -contactTolerance)
        {
            FastVec3d normal = contact.Normal;
            double closing = getClosingDistance(normal, halfAngle, reach);
            if (other != null) closing += other.getClosingDistance(new(-normal.X, -normal.Y, -normal.Z), otherAngle, otherReach);
            if (contact.Separation + contactTolerance >= closing) return to;
        }
        if (reach + otherReach <= motionTolerance)
        {
            if (contact.Separation < -contactTolerance) return from;
            setBox(index, to);
            other?.setBox(otherIndex, to);
            return overlaps(obstacle) ? from : to;
        }

        double first = getMotionFraction(index, obstacle, from, middle, other, otherIndex);
        if (first < middle) return first;
        return getMotionFraction(index, obstacle, middle, to, other, otherIndex);
    }

    double getClosingDistance(FastVec3d n, double halfAngle, double reach)
    {
        if (axis == null) return reach;
        FastVec3d tangent = axis switch
        {
            EnumAxis.X => new(0, n.Z, -n.Y),
            EnumAxis.Y => new(-n.Z, 0, n.X),
            _ => new(n.Y, -n.X, 0)
        };
        double projectedReach = reach * tangent.Length();
        if (projectedReach == 0) return 0;

        // Project the center and half-axes along their tangents. The second derivative is bounded by the radius.
        tangent.Mul(halfAngle);
        double forward = tangent.Dot(movingBox.GetCenter(point).Sub(worldPivot));
        double backward = -forward;
        addExtent(movingBox.GetHalfAxisX(point), n, tangent, ref forward, ref backward);
        addExtent(movingBox.GetHalfAxisY(point), n, tangent, ref forward, ref backward);
        addExtent(movingBox.GetHalfAxisZ(point), n, tangent, ref forward, ref backward);
        return Math.Min(projectedReach, Math.Max(forward, backward) + projectedReach * halfAngle / 2);
    }

    static void addExtent(Vec3d halfAxis, FastVec3d normal, FastVec3d tangent, ref double forward, ref double backward)
    {
        double extent = normal.Dot(halfAxis);
        double change = tangent.Dot(halfAxis);
        forward += Math.Abs(extent + change) - Math.Abs(extent);
        backward += Math.Abs(extent - change) - Math.Abs(extent);
    }
}
