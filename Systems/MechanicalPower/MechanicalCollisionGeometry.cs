using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent.Mechanics;

public sealed class MechanicalCollisionGeometry
{
    public const CollisionLayer OperatingEnvelopeLayer = (CollisionLayer)(1UL << 5);
    const double seamOverlap = 0.04 / 16;

    [ThreadStatic]
    static ClearanceScratch? threadClearanceScratch;

    public sealed class ClearanceScratch
    {
        public readonly Cuboidd Bounds = new();
        public readonly Cuboidd Obstacle = new();
        public readonly TransformedCuboidd Query = new();
        public readonly TransformedCuboidd Terrain = new();
        public readonly BlockPos Position = new(0);
        public readonly List<Collider> Colliders = [];
        readonly double[] rotation = Mat4d.Create();

        public void SetTerrain(Cuboidf terrain, BlockPos pos)
        {
            Obstacle.Set(terrain);
            if (terrain is RotatedCuboidf rotated && rotated.IsRotated())
            {
                OBBMath.Widen(rotated.GetRotationMatrix(), rotation);
                rotation[12] += pos.X;
                rotation[13] += pos.Y;
                rotation[14] += pos.Z;
                Terrain.Set(Obstacle, rotation);
            }
            else Terrain.Set(Obstacle.Offset(pos.X, pos.Y, pos.Z));
        }
    }

    readonly double[] modelTransform;

    public Shape Shape { get; }
    public CompositeShape Source { get; }
    public Cuboidd[] Boxes { get; }

    MechanicalCollisionGeometry(ICoreAPI api, CompositeShape source, bool mergeAdjacent)
    {
        Source = source;
        AssetLocation path = source.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
        Shape = API.Common.Shape.TryGet(api, path) ?? throw new InvalidOperationException($"Could not load mechanical collision shape {path}.");
        if (Shape.Elements == null) throw new InvalidOperationException($"Mechanical collision shape {path} has no elements.");

        foreach (ShapeElement element in Shape.Elements) element.ResolveReferences();
        modelTransform = getModelTransform(source);
        Boxes = ShapeColliderBuilder.Build(Shape, source.SelectiveElements, source.IgnoreElements, modelTransform);
        if (mergeAdjacent) Boxes = mergeAdjacentBoxes(Boxes);
        if (Boxes.Length == 0) throw new InvalidOperationException($"Mechanical collision shape {path} did not select any solid cuboid elements.");
    }

    public static MechanicalCollisionGeometry? Get(ICoreAPI api, ItemStack? stack)
    {
        if (stack?.Collectible.Attributes?["collisionShape"].Exists != true) return null;

        CompositeShape? source = stack.Collectible.Attributes["collisionShape"].AsObject<CompositeShape>(null, stack.Collectible.Code.Domain);
        if (source?.Base == null) throw new InvalidOperationException($"Part {stack.Collectible.Code} requires a base path for its mechanical collision shape.");
        return Get(api, source, false);
    }

    public static MechanicalCollisionGeometry Get(ICoreAPI api, CompositeShape source, bool mergeAdjacent)
    {
        if (source.Format != EnumShapeFormat.VintageStory || source.Alternates != null || source.Overlays != null)
        {
            throw new InvalidOperationException($"Shape {source.Base} requires a Vintage Story JSON mechanical collision shape without alternates or overlays.");
        }

        var cache = ObjectCacheUtil.GetOrCreate(api, "mechanicalCollisionGeometry", () => new ConcurrentDictionary<string, MechanicalCollisionGeometry>());
        string key = FormattableString.Invariant($"{source.Base}|{mergeAdjacent}|{source.Format}|{source.rotateX:R},{source.rotateY:R},{source.rotateZ:R}|{source.offsetX:R},{source.offsetY:R},{source.offsetZ:R}|{source.Scale:R}|{string.Join(';', source.SelectiveElements ?? [])}|{string.Join(';', source.IgnoreElements ?? [])}");
        return cache.GetOrAdd(key, _ => new MechanicalCollisionGeometry(api, source, mergeAdjacent));
    }

    // Join repeated panels only where they share a complete face in the same local axes.
    static Cuboidd[] mergeAdjacentBoxes(Cuboidd[] boxes)
    {
        const double tolerance = 0.000001;
        double[] identity = Mat4d.Create();
        double[] inverse = Mat4d.Create();
        double[] relative = Mat4d.Create();
        int count = boxes.Length;
        for (int i = count - 2; i >= 0; i--)
        {
            Cuboidd a = boxes[i];
            Mat4d.Invert(inverse, (a as RotatedCuboidd)?.GetRotationMatrix() ?? identity);
            for (int j = i + 1; j < count; j++)
            {
                Cuboidd b = boxes[j];
                Mat4d.Mul(relative, inverse, (b as RotatedCuboidd)?.GetRotationMatrix() ?? identity);
                if (!Mat4d.IsTranslationOnly(relative)) continue;

                double dx = b.MidX + relative[12] - a.MidX;
                double dy = b.MidY + relative[13] - a.MidY;
                double dz = b.MidZ + relative[14] - a.MidZ;
                bool sameX = Math.Abs(dx) < tolerance && Math.Abs(a.Width - b.Width) < tolerance;
                bool sameY = Math.Abs(dy) < tolerance && Math.Abs(a.Height - b.Height) < tolerance;
                bool sameZ = Math.Abs(dz) < tolerance && Math.Abs(a.Length - b.Length) < tolerance;
                if (sameY && sameZ && Math.Abs(Math.Abs(dx) - a.HalfExtentX - b.HalfExtentX) < tolerance)
                {
                    if (dx < 0) a.X1 -= b.Width;
                    else a.X2 += b.Width;
                }
                else if (sameX && sameZ && Math.Abs(Math.Abs(dy) - a.HalfExtentY - b.HalfExtentY) < tolerance)
                {
                    if (dy < 0) a.Y1 -= b.Height;
                    else a.Y2 += b.Height;
                }
                else if (sameX && sameY && Math.Abs(Math.Abs(dz) - a.HalfExtentZ - b.HalfExtentZ) < tolerance)
                {
                    if (dz < 0) a.Z1 -= b.Length;
                    else a.Z2 += b.Length;
                }
                else continue;

                boxes[j] = boxes[--count];
                j = i;
            }
        }
        return count == boxes.Length ? boxes : boxes[..count];
    }

    public Cuboidd[] GetBoxes(string[] elements) => ShapeColliderBuilder.Build(Shape, elements, modelTransform: modelTransform);

    public Cuboidf[] GetSelectionBoxes(ColliderTransform pose, Cuboidf[] baseBoxes)
    {
        Cuboidf[] boxes = new Cuboidf[baseBoxes.Length + Boxes.Length];
        Array.Copy(baseBoxes, boxes, baseBoxes.Length);
        BoxTransform transform = new();
        TransformedCuboidd transformed = new();
        transform.SetPose(pose);
        for (int i = 0; i < Boxes.Length; i++)
        {
            transform.Transform(Boxes[i], transformed);
            RotatedCuboidd box = transformed.ToRotatedCuboidd();
            double[] q = box.GetRotationQuaternion();
            boxes[baseBoxes.Length + i] = new RotatedCuboidf(box.ToFloat(), box.RotationCenterDouble.ToVec3f(), [(float)q[0], (float)q[1], (float)q[2], (float)q[3]]);
        }
        return boxes;
    }

    /// <summary>
    /// Bounds a rigid rotation on a fixed axis through the models local pivot.
    /// The pose callback MUST use unscaled radians around that pivot.
    /// </summary>
    public Cuboidd[] GetRotationEnvelope(System.Func<double, ColliderTransform> pose, double minAngle, double maxAngle, Vec3d pivot)
    {
        var sweep = new MechanicalRotationSweep(Boxes, pivot, null, pose);
        sweep.Begin(minAngle, maxAngle, GameMath.DEG2RAD_DOUBLE);
        return sweep.BoxBounds;
    }

    public static bool IsClear(ICoreAPI api, Cuboidd[] boxes, BlockPos origin, BlockPos[] ignoredTerrain, long[] ignoredColliders)
    {
        ClearanceScratch scratch = threadClearanceScratch ??= new ClearanceScratch();
        IBlockAccessor accessor = api.World.BlockAccessor;
        BlockPos pos = scratch.Position.Set(origin, origin.dimension);
        foreach (Cuboidd box in boxes)
        {
            scratch.Bounds.Set(box);
            Cuboidd bounds = scratch.Bounds.GrowBy(-seamOverlap, -seamOverlap, -seamOverlap).Offset(origin.X, origin.Y, origin.Z);
            scratch.Query.Set(bounds);
            api.World.CollisionScene.GetIntersectingColliders(scratch.Query, origin.dimension, scratch.Colliders, false, new CollisionQueryFilter(OperatingEnvelopeLayer, CollisionLayer.Solid | OperatingEnvelopeLayer));
            foreach (Collider collider in scratch.Colliders)
            {
                if (Array.IndexOf(ignoredColliders, collider.Id) < 0) return false;
            }
            for (int x = (int)Math.Floor(bounds.X1); x < Math.Ceiling(bounds.X2); x++)
            {
                for (int y = (int)Math.Floor(bounds.Y1); y < Math.Ceiling(bounds.Y2); y++)
                {
                    for (int z = (int)Math.Floor(bounds.Z1); z < Math.Ceiling(bounds.Z2); z++)
                    {
                        pos.Set(x, y, z);
                        if (!accessor.IsValidPos(pos) || accessor.GetChunkAtBlockPos(pos) == null) return false;
                        if (Array.IndexOf(ignoredTerrain, pos) >= 0) continue;
                        foreach (Cuboidf terrain in accessor.GetBlock(pos).GetCollisionBoxes(accessor, pos) ?? [])
                        {
                            scratch.SetTerrain(terrain, pos);
                            if (scratch.Query.Intersects(scratch.Terrain)) return false;
                        }
                    }
                }
            }
        }
        return true;
    }

    public sealed class BoxTransform
    {
        readonly double[] matrix = Mat4d.Create();
        readonly double[] combined = Mat4d.Create();
        readonly double[] quaternion = new double[4];

        public void SetPose(ColliderTransform pose)
        {
            quaternion[0] = pose.QuaternionX;
            quaternion[1] = pose.QuaternionY;
            quaternion[2] = pose.QuaternionZ;
            quaternion[3] = pose.QuaternionW;
            Mat4d.FromQuat(matrix, quaternion);
            matrix[12] = pose.X;
            matrix[13] = pose.Y;
            matrix[14] = pose.Z;
        }

        public void Transform(Cuboidd box, TransformedCuboidd destination)
        {
            if (box is RotatedCuboidd rotated)
            {
                Mat4d.Mul(combined, matrix, rotated.GetRotationMatrix());
                destination.Set(box, combined);
            }
            else destination.Set(box, matrix);
        }
    }

    static double[] getModelTransform(CompositeShape source)
    {
        double[] transform = Mat4d.Create();
        Mat4d.Translate(transform, transform, source.offsetX, source.offsetY, source.offsetZ);
        Mat4d.Translate(transform, transform, 0.5, 0.5, 0.5);
        Mat4d.RotateX(transform, transform, source.rotateX * GameMath.DEG2RAD_DOUBLE);
        Mat4d.RotateY(transform, transform, source.rotateY * GameMath.DEG2RAD_DOUBLE);
        Mat4d.RotateZ(transform, transform, source.rotateZ * GameMath.DEG2RAD_DOUBLE);
        Mat4d.Translate(transform, transform, -0.5, -0.5, -0.5);
        if (source.Scale != 1)
        {
            Mat4d.Translate(transform, transform, 0.5, 0, 0.5);
            Mat4d.Scale(transform, source.Scale, source.Scale, source.Scale);
            Mat4d.Translate(transform, transform, -0.5, 0, -0.5);
        }
        return transform;
    }
}

public sealed class MechanicalPartCollider
{
    ColliderTransform lastTransform;
    bool wasMoving;

    public long Id { get; private set; }
    public long EnvelopeId { get; private set; }

    public void RegisterEnvelope(ICoreAPI api, BlockPos pos, Cuboidd[] boxes)
    {
        if (boxes.Length == 0) return;
        const CollisionLayer layer = MechanicalCollisionGeometry.OperatingEnvelopeLayer;
        EnvelopeId = api.World.CollisionScene.RegisterTransformedCollider(pos.dimension, boxes, new ColliderTransform(pos.X, pos.Y, pos.Z), collisionLayer: layer, collisionMask: layer);
    }

    public void Update(ICoreAPI api, BlockPos pos, Cuboidd[] boxes, ColliderTransform transform, int firstSelectionIndex, float dt)
    {
        if (Id == 0)
        {
            int[] indices = new int[boxes.Length];
            for (int i = 0; i < indices.Length; i++) indices[i] = firstSelectionIndex + i;
            Id = api.World.CollisionScene.RegisterTransformedCollider(pos.dimension, boxes, transform, canCarryEntities: true, selectionPosition: pos, selectionBoxIndices: indices);
        }
        else
        {
            bool moving = !transform.Equals(lastTransform);
            if (!moving && !wasMoving) return;
            api.World.CollisionScene.UpdateColliderTransform(Id, pos.dimension, transform, dt);
            wasMoving = moving;
        }
        lastTransform = transform;
    }

    public void Unregister(ICoreAPI api)
    {
        if (Id != 0) api.World.CollisionScene.UnregisterCollider(Id);
        if (EnvelopeId != 0) api.World.CollisionScene.UnregisterCollider(EnvelopeId);
        Id = EnvelopeId = 0;
        wasMoving = false;
    }
}
