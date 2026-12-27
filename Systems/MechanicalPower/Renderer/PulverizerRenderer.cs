using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class PulverizerRenderer : MechBlockRenderer, ITexPositionSource
    {
        // this is pretty lame, make not hardcoded
        public static string[] metals = new string[] { "nometal", "tinbronze", "bismuthbronze", "blackbronze", "iron", "meteoriciron", "steel" };

        readonly Dictionary<CollectibleObject, MaterialMeshPool> togglePools = [];
        readonly Dictionary<(CollectibleObject, int), MaterialMeshPool> lPounderPools = [];
        readonly Dictionary<(CollectibleObject, int), MaterialMeshPool> rPounderPools = [];
        readonly Block textureSourceBlock;
        readonly Vec3f rotation;
        readonly Vec3f axisCenter = new Vec3f(0.5f, 0.5f, 0.5f);
        readonly float[] lightAndTransform = new float[InstanceDataSize];

        public Size2i AtlasSize => capi.BlockTextureAtlas.Size;

        public TextureAtlasPosition this[string textureCode] {
            get
            {
                if (textureCode == "cap")
                {
                    return texSource["capmetal-" + metal];
                }

                return texSource[textureCode];
            }
        }


        ITexPositionSource texSource;
        string metal;

        public PulverizerRenderer(ICoreClientAPI capi, MechanicalPowerMod mechanicalPowerMod, Block textureSoureBlock, CompositeShape shapeLoc) : base(capi, mechanicalPowerMod)
        {
            this.textureSourceBlock = textureSoureBlock;
            rotation = new Vec3f(shapeLoc.rotateX, ((BlockPulverizer)textureSoureBlock).FrameRotationY, shapeLoc.rotateZ);
            texSource = capi.Tesselator.GetTextureSource(textureSoureBlock);
        }
        
        MaterialMeshPool getPounderPool(Dictionary<(CollectibleObject, int), MaterialMeshPool> pools, string side, ItemStack pounder, int metalIndex)
        {
            if (pools.TryGetValue((pounder.Collectible, metalIndex), out MaterialMeshPool pool)) return pool;

            AssetLocation path = PulverizerPounder.GetShape(pounder, side);
            Shape shape = API.Common.Shape.TryGet(capi, path.WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json"));

            // The caps faces resolve their metal through this texture source.
            metal = metals[metalIndex];
            pool = uploadMaterialMeshPool(tesselateMaterialPieces(textureSourceBlock, shape, rotation, materialProperties: getPartMaterial(pounder.Collectible), textureSource: this));
            pools[(pounder.Collectible, metalIndex)] = pool;
            return pool;
        }

        protected override void UpdateLightAndTransformMatrix(int index, Vec3f distToCamera, float angle, IMechanicalPowerRenderable dev)
        {
            var behavior = (BEBehaviorMPPulverizer)dev;
            BEPulverizer pulverizer = behavior.bepu;
            if (pulverizer.ToggleStack != null)
            {
                UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, angle * dev.AxisSign[0], angle * dev.AxisSign[2], axisCenter, 0f);
                addPartInstance(getPartMeshPool(togglePools, textureSourceBlock, pulverizer.ToggleStack, this.rotation), pulverizer.ToggleStack, lightAndTransform);
            }

            if (pulverizer.LeftPounderStack != null && pulverizer.CapMetalIndexL >= 0)
            {
                UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, 0f, 0f, axisCenter, (float)behavior.LeftHeight);
                addPartInstance(getPounderPool(lPounderPools, "left", pulverizer.LeftPounderStack, pulverizer.CapMetalIndexL), pulverizer.LeftPounderStack, lightAndTransform);
            }

            if (pulverizer.RightPounderStack != null && pulverizer.CapMetalIndexR >= 0)
            {
                UpdateLightAndTransformMatrix(lightAndTransform, 0, distToCamera, dev.LightRgba, 0f, 0f, axisCenter, (float)behavior.RightHeight);
                addPartInstance(getPounderPool(rPounderPools, "right", pulverizer.RightPounderStack, pulverizer.CapMetalIndexR), pulverizer.RightPounderStack, lightAndTransform);
            }
        }

        /// <summary>
        /// The initialTransform parameter is either null, to start with the Identity matrix and apply the camera transform, or for movable+rotating sub-elements can pass in an existing matrix which represents the current positioning of the sub-element (prior to the sub-element's own rotation)
        /// </summary>
        protected void UpdateLightAndTransformMatrix(float[] values, int index, Vec3f distToCamera, Vec4f lightRgba, float rotX, float rotZ, Vec3f axis, float translate)
        {
            Mat4f.Identity(tmpMat);
            Mat4f.Translate(tmpMat, tmpMat, distToCamera.X + axis.X, distToCamera.Y + axis.Y + translate, distToCamera.Z + axis.Z);

            quat[0] = 0;
            quat[1] = 0;
            quat[2] = 0;
            quat[3] = 1;
            if (rotX != 0f) Quaterniond.RotateX(quat, quat, rotX);
            if (rotZ != 0f) Quaterniond.RotateZ(quat, quat, rotZ);

            Mat4f.MulQuat(tmpMat, quat);

            Mat4f.Translate(tmpMat, tmpMat, -axis.X, -axis.Y, -axis.Z);

            int j = index * 20;
            values[j] = lightRgba.R;
            values[++j] = lightRgba.G;
            values[++j] = lightRgba.B;
            values[++j] = lightRgba.A;

            for (int i = 0; i < 16; i++)
            {
                values[++j] = tmpMat[i];
            }
        }

        public override void OnRenderFrame(float deltaTime, IShaderProgram prog)
        {
            foreach (MaterialMeshPool pool in togglePools.Values) pool.Count = 0;
            foreach (MaterialMeshPool pool in lPounderPools.Values) pool.Count = 0;
            foreach (MaterialMeshPool pool in rPounderPools.Values) pool.Count = 0;

            UpdateCustomFloatBuffer();

            foreach (MaterialMeshPool pool in togglePools.Values) renderMaterialMeshPool(prog, pool);
            foreach (MaterialMeshPool pool in lPounderPools.Values) renderMaterialMeshPool(prog, pool);
            foreach (MaterialMeshPool pool in rPounderPools.Values) renderMaterialMeshPool(prog, pool);
        }

        public override void Dispose()
        {
            base.Dispose();

            foreach (MaterialMeshPool pool in togglePools.Values) disposeMaterialMeshPool(pool);
            foreach (MaterialMeshPool pool in lPounderPools.Values) disposeMaterialMeshPool(pool);
            foreach (MaterialMeshPool pool in rPounderPools.Values) disposeMaterialMeshPool(pool);
        }
    }
}

