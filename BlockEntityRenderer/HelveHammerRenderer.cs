using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent.Mechanics;

#nullable disable

namespace Vintagestory.GameContent
{
    public class HelveHammerRenderer : IRenderer
    {
        internal bool ShouldRender;
        internal bool ShouldRotateManual;
        internal bool ShouldRotateAutomated;


        BEHelveHammer be;

        private ICoreClientAPI api;
        private BlockPos pos;


        MultiTextureMeshRef meshref;
        public Matrixf ModelMat = new Matrixf();

        public float AngleRad;
        internal bool Obstructed;



        public HelveHammerRenderer(ICoreClientAPI coreClientAPI, BEHelveHammer be, BlockPos pos, MeshData mesh)
        {
            this.api = coreClientAPI;
            this.pos = pos;
            this.be = be;

            meshref = coreClientAPI.Render.UploadMultiTextureMesh(mesh);
        }

        public double RenderOrder
        {
            get { return 0.5; }
        }

        public int RenderRange => 24;



        Matrixf shadowMvpMat = new Matrixf();
        readonly double[] quaternion = new double[4];
        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (meshref == null || be.HammerStack == null) return;

            IRenderAPI rpi = api.Render;
            Vec3d camPos = api.World.Player.Entity.CameraPos;

            rpi.GlDisableCullFace();

            ColliderTransform pose = be.HammerTransform;
            quaternion[0] = pose.QuaternionX;
            quaternion[1] = pose.QuaternionY;
            quaternion[2] = pose.QuaternionZ;
            quaternion[3] = pose.QuaternionW;
            ModelMat.Identity();
            Mat4f.MulQuat(ModelMat.Values, quaternion);
            ModelMat.Values[12] = (float)(pose.X - camPos.X);
            ModelMat.Values[13] = (float)(pose.Y + pos.InternalY - pos.Y - camPos.Y);
            ModelMat.Values[14] = (float)(pose.Z - camPos.Z);
            AngleRad = be.Angle;

            if (stage == EnumRenderStage.Opaque)
            {
                IStandardShaderProgram prog = rpi.PreparedStandardShader(pos.X, pos.InternalY, pos.Z);
                prog.ModelMatrix = ModelMat.Values;
                prog.ViewMatrix = rpi.CameraMatrixOriginf;
                prog.ProjectionMatrix = rpi.CurrentProjectionMatrix;
                rpi.RenderMultiTextureMesh(meshref, "tex");
                prog.Stop();

            } else
            {
                IRenderAPI rapi = api.Render;
                shadowMvpMat.Set(rapi.CurrentProjectionMatrix).Mul(rapi.CurrentModelviewMatrix).Mul(ModelMat.Values);

                rapi.CurrentActiveShader.UniformMatrix("mvpMatrix", shadowMvpMat.Values);
                rapi.CurrentActiveShader.Uniform("origin", 0f, 0f, 0f);

                rpi.RenderMultiTextureMesh(meshref, "tex2d");
            }

        }


        public void Dispose()
        {
            api.Event.UnregisterRenderer(this, EnumRenderStage.Opaque);
            api.Event.UnregisterRenderer(this, EnumRenderStage.ShadowFar);
            api.Event.UnregisterRenderer(this, EnumRenderStage.ShadowNear);

            meshref.Dispose();
        }


    }
}
