using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Vintagestory.GameContent
{
    public interface IBellowsAirReceiver
    {
        void BlowAirInto(IWorldAccessor world, BlockPos pos, float amount, BlockFacing direction);
    }

    public class BlockEntityBellows : BlockEntity
    {
        const int strokePacketId = 1001;

        public float PumpingSpeed = 1;

        protected float animationDuration = 4f / 3f;
        protected long interactStartTotalMs;
        protected float originalAnimationSpeed = 1;
        protected float airPerStroke = 0.2f;
        protected AnimationMetaData? animation;

        public override void Initialize(ICoreAPI api)
        {
            base.Initialize(api);
            animation = Block.Attributes?["bellowAnimation"].AsObject<AnimationMetaData>();
            originalAnimationSpeed = animation?.AnimationSpeed ?? 1;
            airPerStroke = Block.Attributes?["airPerStroke"].AsFloat(airPerStroke) ?? airPerStroke;
        }

        public virtual bool Interact(IPlayer byPlayer)
        {
            var world = Api.World;
            if ((world.ElapsedMilliseconds - interactStartTotalMs) / 1000f < animationDuration / PumpingSpeed) return false;
            interactStartTotalMs = world.ElapsedMilliseconds;

            var facing = BlockFacing.FromCode(Block.Variant["side"]);

            RegisterDelayedCallback(_ =>
            {
                var facingPos = Pos.AddCopy(facing);
                var block = world.BlockAccessor.GetBlock(facingPos);
                block.GetInterface<IBellowsAirReceiver>(world, facingPos)?.BlowAirInto(world, facingPos, airPerStroke, facing);
                GetBehavior<BEBehaviorDurability>()?.DamageBlock(1);

            }, (int)(733 / PumpingSpeed));

            if (Api is ICoreServerAPI sapi)
            {
                sapi.Network.BroadcastBlockEntityPacket(new FastBlockPos(Pos), strokePacketId, default, (IServerPlayer)byPlayer);
            }
            else startStrokeAnimation();

            return true;
        }

        public override void OnReceivedServerPacket(int packetId, SerializedData packetData)
        {
            if (packetId == strokePacketId)
            {
                interactStartTotalMs = Api.World.ElapsedMilliseconds;
                startStrokeAnimation();
            }

            base.OnReceivedServerPacket(packetId, packetData);
        }

        void startStrokeAnimation()
        {
            BlockEntityAnimationUtil? animUtil = GetBehavior<BEBehaviorAnimatable>()?.animUtil;
            if (animUtil == null || animation == null) return;

            animation.AnimationSpeed = originalAnimationSpeed * PumpingSpeed;
            animUtil.StartAnimation(animation);

            var ranim = animUtil.animator?.GetAnimationState(animation.Code);
            if (ranim != null)
            {
                ranim.SoundPlayedAtIteration = null;
                ranim.CurrentFrame = 0;
                ranim.Iterations = 0;
            }
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tessThreadTesselator)
        {
            BlockEntityAnimationUtil? animUtil = GetBehavior<BEBehaviorAnimatable>()?.animUtil;
            if (animUtil?.animator == null)
            {
                animUtil?.InitializeAnimator("bellows" + Block.Code, null, null, new Vec3f(0, Block.Shape.rotateY, 0));
            }

            return base.OnTesselation(mesher, tessThreadTesselator);
        }
    }
}
