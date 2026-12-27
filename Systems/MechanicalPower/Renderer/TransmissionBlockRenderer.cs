using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class TransmissionBlockRenderer : MechBlockRenderer
    {
        readonly MaterialMeshPool leftPool;
        readonly MaterialMeshPool rightPool;
        readonly bool perHalfMaterial;
        readonly float[] lightAndTransform = new float[InstanceDataSize];
        readonly Vec2f materialUvOffset = new();

        // The legacy transmission draws its halves from the shape and its first overlay.
        // The inline clutch selects them from one shape, since a same-file overlay would cancel the file out of the renderer key.
        public TransmissionBlockRenderer(ICoreClientAPI capi, MechanicalPowerMod mechanicalPowerMod, Block textureSoureBlock, CompositeShape shapeLoc) : base(capi, mechanicalPowerMod)
        {
            Vec3f rotation = new(shapeLoc.rotateX, shapeLoc.rotateY, shapeLoc.rotateZ);
            Shape shape = getShape(shapeLoc);
            if (textureSoureBlock is not BlockInlineClutch clutch)
            {
                leftPool = createMaterialMeshPool(textureSoureBlock, shape, rotation, shapeLoc.SelectiveElements);
                try
                {
                    CompositeShape rightShapeLoc = shapeLoc.Overlays[0];
                    rightPool = createMaterialMeshPool(textureSoureBlock, getShape(rightShapeLoc), rotation, rightShapeLoc.SelectiveElements);
                }
                catch
                {
                    disposeMaterialMeshPool(leftPool);
                    throw;
                }
                return;
            }

            perHalfMaterial = true;
            string[] halves = clutch.HalfElements;
            if (shapeLoc.SelectiveElements.Contains(halves[0])) leftPool = createMaterialMeshPool(clutch, shape, rotation, [halves[0]]);
            try
            {
                if (shapeLoc.SelectiveElements.Contains(halves[1])) rightPool = createMaterialMeshPool(clutch, shape, rotation, [halves[1]]);
            }
            catch
            {
                if (leftPool != null) disposeMaterialMeshPool(leftPool);
                throw;
            }
        }

        Shape getShape(CompositeShape shapeLoc)
        {
            return API.Common.Shape.TryGet(capi, shapeLoc.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json"));
        }

        protected override void UpdateLightAndTransformMatrix(int index, Vec3f distToCamera, float rotation, IMechanicalPowerRenderable dev)
        {
            BEBehaviorMPTransmission trans = dev as BEBehaviorMPTransmission;
            if (trans == null) return;

            if (leftPool != null)
            {
                float rot1 = trans.RotationNeighbour(1, true);
                UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, rot1 * dev.AxisSign[0], rot1 * dev.AxisSign[1], rot1 * dev.AxisSign[2]);
                updateMaterialInstances(leftPool, trans, 1, index);
            }

            if (rightPool != null)
            {
                float rot2 = trans.RotationNeighbour(0, true);
                UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, rot2 * dev.AxisSign[0], rot2 * dev.AxisSign[1], rot2 * dev.AxisSign[2]);
                updateMaterialInstances(rightPool, trans, 0, index);
            }
        }

        void updateMaterialInstances(MaterialMeshPool pool, BEBehaviorMPTransmission trans, int side, int index)
        {
            foreach (var piece in pool.Pieces)
            {
                materialUvOffset.X = materialUvOffset.Y = 0;
                if (piece.MaterialTextureCode != null)
                {
                    if (perHalfMaterial) trans.GetHalfMaterialUvOffset(side, piece.MaterialTextureCode, materialUvOffset);
                    else trans.TryGetMaterialUvOffset(piece.MaterialTextureCode, materialUvOffset);
                }
                setMaterialInstance(piece.Floats.Values, index, lightAndTransform, materialUvOffset);
            }
        }

        public override void OnRenderFrame(float deltaTime, IShaderProgram prog)
        {
            UpdateCustomFloatBuffer();

            if (quantityBlocks > 0)
            {
                if (leftPool != null)
                {
                    leftPool.Count = quantityBlocks;
                    renderMaterialMeshPool(prog, leftPool);
                }
                if (rightPool != null)
                {
                    rightPool.Count = quantityBlocks;
                    renderMaterialMeshPool(prog, rightPool);
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();

            if (leftPool != null) disposeMaterialMeshPool(leftPool);
            if (rightPool != null) disposeMaterialMeshPool(rightPool);
        }
    }
}
