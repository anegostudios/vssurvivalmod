using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics
{
    // The point is to draw the toggle fitted to each stand, so the same stand can hold a wooden or a metal toggle.
    public class ToggleRenderer(ICoreClientAPI capi, MechanicalPowerMod mechanicalPowerMod, Block textureSourceBlock, CompositeShape shapeLoc) : MechBlockRenderer(capi, mechanicalPowerMod)
    {
        readonly Dictionary<CollectibleObject, MaterialMeshPool> togglePools = [];
        readonly Vec3f meshRotation = new(shapeLoc.rotateX, shapeLoc.rotateY, shapeLoc.rotateZ);
        readonly float[] lightAndTransform = new float[InstanceDataSize];

        protected override void UpdateLightAndTransformMatrix(int index, Vec3f distToCamera, float rotation, IMechanicalPowerRenderable dev)
        {
            var toggle = (BEBehaviorMPToggle)dev;
            toggle.GetToggleRotation(rotation, out float rotX, out float rotY, out float rotZ);

            UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, rotX, rotY, rotZ);
            addPartInstance(getPartMeshPool(togglePools, textureSourceBlock, toggle.ToggleStack, meshRotation), toggle.ToggleStack, lightAndTransform);
        }

        public override void OnRenderFrame(float deltaTime, IShaderProgram prog)
        {
            foreach (MaterialMeshPool pool in togglePools.Values) pool.Count = 0;

            UpdateCustomFloatBuffer();

            foreach (MaterialMeshPool pool in togglePools.Values) renderMaterialMeshPool(prog, pool);
        }

        public override void Dispose()
        {
            base.Dispose();

            foreach (MaterialMeshPool pool in togglePools.Values) disposeMaterialMeshPool(pool);
        }
    }
}
