using System;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics;

// Concept:
// ✔ Windmill sails
//   Water wheels
// ✔ Large gears
public sealed class MechanicalRotor
{
    const int maxLinkageSteps = 256;
    const double linkageStep = Math.PI / 12;
    const double fractionTolerance = 0.00000001;

    readonly MechanicalCollisionGeometry.ClearanceScratch scratch = new();
    readonly BlockPos origin;
    readonly Vec3d pivot;
    readonly Vec3d placedPivot;
    readonly double[] axis;
    readonly double[] mounting = Quaterniond.Create();
    readonly double[] rotation = Quaterniond.Create();
    readonly BlockPos min;
    readonly BlockPos max;
    readonly Vec3i minChunk;
    readonly Vec3i maxChunk;
    readonly Action<Block, int, int, int> checkBlock;
    IBlockAccessor accessor = null!;
    BlockPos? blockedAt;
    Cuboidf[]? baseSelectionBoxes;
    Cuboidf[]? selectionBoxes;
    double selectionAngle;
    double limit;

    public MechanicalCollisionGeometry Geometry { get; }
    public MechanicalRotationSweep Sweep { get; }
    public System.Func<Block, BlockPos, bool>? IgnoreTerrain { get; init; }

    public static BlockFacing GetRotationAxis(EnumAxis axis)
    {
        return axis switch
        {
            EnumAxis.X => BlockFacing.WEST,
            EnumAxis.Z => BlockFacing.NORTH,
            _ => BlockFacing.UP
        };
    }

    /// <summary>
    /// The pivot is in the scaled model's coordinates before placement. The shaft axis is a signed world direction.
    /// </summary>
    public MechanicalRotor(ICoreAPI api, BlockPos origin, BlockFacing axis, CompositeShape shape, Vec3d? pivot = null)
    {
        // All facings share the same model boxes only the poses carry mounting transform.
        CompositeShape source = shape.Clone();
        source.rotateX = source.rotateY = source.rotateZ = 0;
        source.offsetX = source.offsetY = source.offsetZ = 0;
        Geometry = MechanicalCollisionGeometry.Get(api, source, mergeAdjacent: true);

        this.origin = origin;
        this.axis = [axis.Normali.X, axis.Normali.Y, axis.Normali.Z];
        this.pivot = pivot?.Clone() ?? new Vec3d(0.5, 0.5, 0.5);

        Quaterniond.RotateX(mounting, mounting, shape.rotateX * GameMath.DEG2RAD_DOUBLE);
        Quaterniond.RotateY(mounting, mounting, shape.rotateY * GameMath.DEG2RAD_DOUBLE);
        Quaterniond.RotateZ(mounting, mounting, shape.rotateZ * GameMath.DEG2RAD_DOUBLE);
        ColliderTransform mount = new(0, 0, 0, mounting[0], mounting[1], mounting[2], mounting[3]);
        mount.TransformDirection(this.pivot.X - 0.5, this.pivot.Y - 0.5, this.pivot.Z - 0.5, out double x, out double y, out double z);
        placedPivot = new Vec3d(origin.X + 0.5 + shape.offsetX + x, origin.Y + 0.5 + shape.offsetY + y, origin.Z + 0.5 + shape.offsetZ + z);

        min = origin.Copy();
        max = origin.Copy();
        scratch.Position.Set(origin, origin.dimension);
        checkBlock = checkTerrain;
        Sweep = new MechanicalRotationSweep(Geometry.Boxes, this.pivot, axis.Axis, getPose);
        Sweep.Begin(0, Math.Tau);
        setBounds();
        minChunk = new Vec3i(min.X / GlobalConstants.ChunkSize, min.InternalY / GlobalConstants.ChunkSize, min.Z / GlobalConstants.ChunkSize);
        maxChunk = new Vec3i(max.X / GlobalConstants.ChunkSize, max.InternalY / GlobalConstants.ChunkSize, max.Z / GlobalConstants.ChunkSize);
    }

    public bool IsLoaded(IBlockAccessor accessor)
    {
        for (int x = minChunk.X; x <= maxChunk.X; x++)
        {
            for (int y = minChunk.Y; y <= maxChunk.Y; y++)
            {
                for (int z = minChunk.Z; z <= maxChunk.Z; z++)
                {
                    if (accessor.GetChunk(x, y, z) == null) return false;
                }
            }
        }
        return true;
    }

    public void Update(ICoreAPI api, MechanicalPartCollider collider, double angle, int firstSelectionIndex, float dt)
    {
        collider.Update(api, origin, Geometry.Boxes, getPose(angle), firstSelectionIndex, dt);
    }

    public Cuboidf[] GetSelectionBoxes(double angle, Cuboidf[] baseBoxes)
    {
        if (selectionBoxes != null && angle == selectionAngle && baseBoxes == baseSelectionBoxes) return selectionBoxes;

        ColliderTransform pose = getPose(angle);
        ColliderTransform local = new(pose.X - origin.X, pose.Y - origin.Y, pose.Z - origin.Z, pose.QuaternionX, pose.QuaternionY, pose.QuaternionZ, pose.QuaternionW);
        selectionBoxes = Geometry.GetSelectionBoxes(local, baseBoxes);
        baseSelectionBoxes = baseBoxes;
        selectionAngle = angle;
        return selectionBoxes;
    }

    ColliderTransform getPose(double angle)
    {
        Quaterniond.SetAxisAngle(rotation, axis, angle);
        Quaterniond.Multiply(rotation, rotation, mounting);
        ColliderTransform pose = new(0, 0, 0, rotation[0], rotation[1], rotation[2], rotation[3]);
        pose.TransformPoint(pivot.X, pivot.Y, pivot.Z, out double x, out double y, out double z);
        return new ColliderTransform(placedPivot.X - x, placedPivot.Y - y, placedPivot.Z - z, pose.QuaternionX, pose.QuaternionY, pose.QuaternionZ, pose.QuaternionW);
    }

    public bool CanFit(IWorldAccessor world, double angle, long colliderId)
    {
        if (!IsLoaded(world.BlockAccessor) || GetMotionFraction(world, angle, angle + Math.Tau, colliderId) < 1) return false;

        // Only the fitted pose needs to clear entities
        Sweep.Begin(angle, angle);
        Cuboidd bounds = Sweep.Bounds;
        float range = (float)Math.Max(bounds.Width, Math.Max(bounds.Height, bounds.Length)) + 2;
        Vec3d center = new(bounds.MidX, bounds.MidY + (origin.InternalY - origin.Y), bounds.MidZ);
        return world.GetNearestEntity(center, range, range, entity =>
        {
            if (!entity.IsInteractable || entity.Pos.Dimension != origin.dimension) return false;
            scratch.Obstacle.Set(entity.CollisionBox).Offset(entity.Pos.X, entity.Pos.Y, entity.Pos.Z);
            return Sweep.GetMotionFraction(scratch.Terrain.Set(scratch.Obstacle)) < 1;
        }) == null;
    }

    public double GetNetworkMoveLimit(BEBehaviorMPBase node, double fromAngle, double toAngle, long colliderId)
    {
        double from = node.GetShaftAngle(fromAngle);
        LinkageAngleTransform? linkage = node.AngleTransform;
        if (linkage == null) return GetMotionFraction(node.Api.World, from, node.GetShaftAngle(toAngle), colliderId, node.Network, fromAngle, toAngle);

        double travel = toAngle - fromAngle;
        int steps = (int)Math.Clamp(Math.Ceiling(Math.Abs(travel) * linkage.MaxInputRatio / linkageStep), 1, maxLinkageSteps);
        double start = 0;
        bool forward = linkage.GetSpeedFactor(fromAngle) > 0;
        for (int i = 1; i <= steps + 1; i++)
        {
            double end = 1;
            if (i <= steps)
            {
                end = (double)i / steps;
                if (forward == (linkage.GetSpeedFactor(fromAngle + travel * end) > 0)) continue;

                double low = (double)(i - 1) / steps;
                while (end - low > fractionTolerance)
                {
                    double mid = (low + end) / 2;
                    if (forward == (linkage.GetSpeedFactor(fromAngle + travel * mid) > 0)) low = mid;
                    else end = mid;
                }
                forward = !forward;
            }

            double to = node.GetShaftAngle(fromAngle + travel * end);
            double limit = GetMotionFraction(node.Api.World, from, to, colliderId);
            if (limit < 1)
            {
                if (limit == 0) return start;
                double fraction = GetNetworkContactFraction(node, fromAngle + travel * start, fromAngle + travel * end, from, to, limit);
                return start + (end - start) * fraction;
            }
            start = end;
            from = to;
            if (end == 1) break;
        }
        return 1;
    }

    // Convert a contact on one stroke of a linkage back to the network's non-uniform travel.
    public static double GetNetworkContactFraction(BEBehaviorMPBase node, double fromAngle, double toAngle, double from, double to, double limit)
    {
        double contact = from + (to - from) * limit;
        double start = 0;
        double end = 1;
        while (end - start > fractionTolerance)
        {
            double mid = (start + end) / 2;
            double phase = node.GetShaftAngle(fromAngle + (toAngle - fromAngle) * mid);
            if (to > from ? phase < contact : phase > contact) start = mid;
            else end = mid;
        }
        return start;
    }

    public double GetMotionFraction(IWorldAccessor world, double from, double to, long colliderId, MechanicalNetwork? network = null, double fromAngle = 0, double toAngle = 0)
    {
        Sweep.Begin(from, to);
        setBounds();
        limit = 1;
        accessor = world.BlockAccessor;
        // Recheck the actual boxes at a held contact, including in-place chisel edits!
        if (blockedAt != null)
        {
            checkTerrain(accessor.GetBlock(blockedAt), blockedAt.X, blockedAt.Y, blockedAt.Z);
            if (limit == 0) return 0;
            blockedAt = null;
        }
        accessor.WalkBlocks(min, max, checkBlock);
        if (limit == 0) return 0;

        world.CollisionScene.GetColliders(Sweep.Bounds, origin.dimension, scratch.Colliders, new CollisionQueryFilter(CollisionLayer.Solid, CollisionLayer.Solid));
        foreach (Collider collider in scratch.Colliders)
        {
            if (collider.Id == colliderId || collider.OwnerEntityId != 0) continue;

            if (network != null && collider.SelectionPosition != null && network.nodes.TryGetValue(collider.SelectionPosition, out var node) && node is BEBehaviorMPBase device)
            {
                MechanicalRotationSweep? other = device.GetRotationSweep(collider.Id, fromAngle, toAngle);
                if (other != null)
                {
                    limit = Sweep.GetMotionFraction(other, limit);
                    if (limit == 0) return 0;
                    continue;
                }
            }

            // Reject misses in local space before requesting all the world-space boxes.
            if (collider.IsTransformed && !Sweep.Intersects(collider)) continue;
            for (int i = 0; i < collider.CollisionBoxCount; i++)
            {
                Cuboidd box = collider.GetCollisionBox(i);
                if (box is RotatedCuboidd rotated) scratch.Terrain.Set(box, rotated.GetRotationMatrix());
                else scratch.Terrain.Set(box);
                limit = Sweep.GetMotionFraction(scratch.Terrain, limit);
                if (limit == 0) return 0;
            }
        }
        return limit;
    }

    void setBounds()
    {
        Cuboidd box = Sweep.Bounds;
        min.Set((int)Math.Floor(box.X1), Math.Max(0, (int)Math.Floor(box.Y1) - 1), (int)Math.Floor(box.Z1));
        max.Set((int)Math.Ceiling(box.X2) - 1, (int)Math.Ceiling(box.Y2) - 1, (int)Math.Ceiling(box.Z2) - 1);
    }

    void checkTerrain(Block block, int x, int y, int z)
    {
        if (block.Id == 0 || limit == 0 || block is BlockSnowLayer or BlockSnow) return;
        BlockPos pos = scratch.Position.Set(x, y, z);
        if (pos.Equals(origin) || IgnoreTerrain?.Invoke(block, pos) == true) return;
        foreach (Cuboidf box in block.GetCollisionBoxes(accessor, pos) ?? [])
        {
            scratch.SetTerrain(box, pos);
            limit = Sweep.GetMotionFraction(scratch.Terrain, limit);
            if (limit == 0)
            {
                blockedAt ??= pos.Copy();
                return;
            }
        }
    }
}
