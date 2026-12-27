using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public class IngotMoldRenderer : IRenderer
    {
        BlockPos pos;
        ICoreClientAPI api;
        MeshRef quadModelRef;
        Matrixf ModelMat = new Matrixf();

        public double RenderOrder => 0.5;
        public int RenderRange => 24;

        /// <summary>
        /// 0..100
        /// </summary>
        public int LevelLeft = 0;
        public int LevelRight = 0;
        /// <summary>
        /// 0..1300
        /// </summary>
        public float TemperatureLeft = 0;
        public float TemperatureRight = 0;

        int texIdLeft = -1;
        public AssetLocation TextureNameLeft
        {
            set
            {
                texIdLeft = value == null ? -1 : api.Render.GetOrLoadTexture(value);
            }
        }

        int texIdRight = -1;
        public AssetLocation TextureNameRight
        {
            set
            {
                texIdRight = value == null ? -1 : api.Render.GetOrLoadTexture(value);
            }
        }

        public int QuantityMolds = 1;
        private readonly BlockEntityIngotMold entity;

        public ItemStack stack;
        Vec4f lightrgbs = new Vec4f();
        Vec4f glowcolor = new Vec4f();

        public IngotMoldRenderer(BlockEntityIngotMold beim, ICoreClientAPI api)
        {
            this.pos = beim.Pos;
            this.api = api;
            entity = beim;

            MeshData modeldata = QuadMeshUtil.GetQuad();
            modeldata.Uv = new float[]
            {
                3/16f, 7/16f,
                0, 7/16f,
                0, 0,
                3/16f, 0
            };

            modeldata.Rgba = new byte[4 * 4];
            modeldata.Rgba.Fill((byte)255);
            modeldata.Flags = new int[4 * 4];
            quadModelRef = api.Render.UploadMesh(modeldata);
        }


        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (LevelLeft <= 0 && LevelRight <= 0) return;

            IRenderAPI rpi = api.Render;
            IClientWorldAccessor worldAccess = api.World;
            Vec3d camPos = worldAccess.Player.Entity.CameraPos;

            rpi.GlDisableCullFace();
            IStandardShaderProgram prog = rpi.StandardShader;
            prog.Use();
            prog.RgbaAmbientIn = rpi.AmbientColor;
            prog.RgbaFogIn = rpi.FogColor;
            prog.FogMinIn = rpi.FogMin;
            prog.FogDensityIn = rpi.FogDensity;
            prog.RgbaTint = ColorUtil.WhiteArgbVec;
            prog.DontWarpVertices = 0;
            prog.ExtraGodray = 0;
            prog.AddRenderFlags = 0;
            if (stack != null)
            {
                prog.AverageColor = ColorUtil.ToRGBAVec4f(api.BlockTextureAtlas.GetAverageColor((stack.Item?.FirstTexture ?? stack.Block.FirstTextureInventory).Baked.TextureSubId));
                prog.TempGlowMode = 1;
            }

            bool renderLeft = LevelLeft > 0 && texIdLeft > 0;
            bool renderRight = LevelRight > 0 && QuantityMolds > 1 && texIdRight > 0;

            if (renderLeft || renderRight)
            {
                api.World.BlockAccessor.GetLightRGBs(pos.X, pos.InternalY, pos.Z, ref lightrgbs);
                prog.RgbaLightIn = lightrgbs;
                prog.NormalShaded = 0;
                prog.ProjectionMatrix = rpi.CurrentProjectionMatrix;
                prog.ViewMatrix = rpi.CameraMatrixOriginf;
            }

            if (renderLeft)
            {
                ColorUtil.GetIncandescenceColorAsColor4f((int)TemperatureLeft, ref glowcolor);
                int extraGlow = (int)GameMath.Clamp((TemperatureLeft - 550) / 1.5f, 0, 255);
                glowcolor.W = extraGlow / 255f;

                
                prog.RgbaGlowIn = glowcolor;
                prog.ExtraGlow = extraGlow;
                rpi.BindTexture2d(texIdLeft);

                float xzOffset = QuantityMolds > 1 ? 4.5f : 8.5f;

                ModelMat
                    .Identity()
                    .Translate(pos.X - camPos.X, pos.InternalY - camPos.Y, pos.Z - camPos.Z)
                    .Translate(0.5f,0f,0.5f)
                    .RotateY(entity.MeshAngle)
                    .Translate(-0.5f,0f,-0.5f)
                    .Translate(xzOffset / 16f, 1 / 16f + LevelLeft / 850f, 8.5f / 16)
                    .RotateX(90 * GameMath.DEG2RAD)
                    .Scale(0.5f * 3 / 16f, 0.5f * 7 / 16f, 0.5f)
                ;

                prog.ModelMatrix = ModelMat.Values;                
                rpi.RenderMesh(quadModelRef);
            }

            if (renderRight)
            {
                ColorUtil.GetIncandescenceColorAsColor4f((int)TemperatureRight, ref glowcolor);
                int extraGlow = (int)GameMath.Clamp((TemperatureRight - 550) / 1.5f, 0, 255);
                glowcolor.W = extraGlow / 255f;

                prog.RgbaGlowIn = glowcolor;
                prog.ExtraGlow = extraGlow;
                rpi.BindTexture2d(texIdRight);

                ModelMat
                    .Identity()
                    .Translate(pos.X - camPos.X, pos.InternalY - camPos.Y, pos.Z - camPos.Z)
                    .Translate(0.5f,0f,0.5f)
                    .RotateY(entity.MeshAngle)
                    .Translate(-0.5f,0f,-0.5f)
                    .Translate(11.5f / 16f, 1 / 16f + LevelRight / 850f, 8.5f / 16)
                    .RotateX(90 * GameMath.DEG2RAD)
                    .Scale(0.5f * 3 / 16f, 0.5f * 7 / 16f, 0.5f)
                ;

                prog.ModelMatrix = ModelMat.Values;
                rpi.RenderMesh(quadModelRef);
            }


            prog.Stop();
            rpi.GlEnableCullFace();
        }

        public void Dispose()
        {
            api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);

            quadModelRef?.Dispose();
        }
    }
}
