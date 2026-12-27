using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    // Concept:
    // ✔ One fitted hammer per anvil.
    // ✔ Gravity return, cam contact and moving collision geometry.
    public class BEHelveHammer : BlockEntity, ITexPositionSource, IRenderer
    {
        const int anvilDistance = 3;

        const int maxLinkageSteps = 256;

        BEBehaviorMPToggle mptoggle;
        ITexPositionSource blockTexSource;

        public ItemStack PlacedStack { get; private set; }

        ItemStack hammerStack;
        public ItemStack HammerStack
        {
            get
            {
                return hammerStack;
            }
            set
            {
                if (hammerStack?.Collectible != value?.Collectible) motion = default;
                hammerStack = value;
                refreshHammer();
                MarkDirty(false);
            }
        }

        public BlockFacing facing;
        private BlockPos togglePos;
        private BlockPos anvilPos;
        BlockEntityAnvil targetAnvil;

        HelveHammerKinematics kinematics;
        MechanicalCollisionGeometry hammerGeometry;
        bool geometryInitialized;
        HelveHammerMotion motion;
        CollectibleObject camPart;
        bool camReversed;
        readonly MechanicalPartCollider collider = new();
        Cuboidd[] envelope;
        float syncElapsed;
        long motionVersion;
        double lastSyncedAngle;
        double lastSyncedVelocity;
        double strikeHeight = -1;
        double strikeAngle;
        readonly BlockPos[] ignoredTerrain = new BlockPos[3];
        readonly long[] ignoredColliders = new long[4];

        ICoreClientAPI capi;

        public float Angle => (float)motion.Angle;
        public long ColliderId => collider.Id;
        public long EnvelopeId => collider.EnvelopeId;
        public bool IsDrivenBy(BEBehaviorMPToggle toggle) => togglePos != null && toggle.Position.Equals(togglePos);

        public ColliderTransform HammerTransform => kinematics?.GetHammerTransform(motion.Angle, Pos) ?? getStationaryTransform(true);

        public Cuboidf[] GetHammerSelectionBoxes(Cuboidf[] baseBoxes)
        {
            if (kinematics != null) return kinematics.GetSelectionBoxes(motion.Angle, baseBoxes);
            return hammerGeometry?.GetSelectionBoxes(getStationaryTransform(false), baseBoxes) ?? baseBoxes;
        }

        ColliderTransform getStationaryTransform(bool worldPosition)
        {
            double angle = Block.Shape.rotateY * GameMath.DEG2RAD_DOUBLE / 2;
            ColliderTransform rotation = new(0, 0, 0, 0, Math.Sin(angle), 0, Math.Cos(angle));
            rotation.TransformPoint(0.5, 0, 0.5, out double x, out _, out double z);
            return new ColliderTransform(0.5 - x + (worldPosition ? Pos.X : 0), worldPosition ? Pos.Y : 0, 0.5 - z + (worldPosition ? Pos.Z : 0), rotation.QuaternionX, rotation.QuaternionY, rotation.QuaternionZ, rotation.QuaternionW);
        }

        public Size2i AtlasSize => capi.BlockTextureAtlas.Size;

        public TextureAtlasPosition this[string textureCode]
        {
            get
            {
                if (textureCode == "metal")
                {
                    if (hammerStack.Item.Textures.TryGetValue(textureCode, out CompositeTexture ctex))
                    {
                        AssetLocation texturePath = ctex.Base;
                        return capi.BlockTextureAtlas[texturePath];
                    }
                }

                return blockTexSource[textureCode];
            }
        }


        HelveHammerRenderer renderer;

        public override void Initialize(ICoreAPI api)
        {
            base.Initialize(api);
            facing = BlockFacing.FromCode(Block.Variant["side"]);
            if (facing == null) { Api.World.BlockAccessor.SetBlock(0, Pos); return; }
            anvilPos = Pos.AddCopy(facing, anvilDistance);
            togglePos = Pos.AddCopy(facing);

            if (api.Side == EnumAppSide.Server) RegisterGameTickListener(onEvery25ms, 25);

            capi = api as ICoreClientAPI;

            if (capi != null)
            {
                blockTexSource = capi.Tesselator.GetTextureSource(Block);
                capi.Event.RegisterRenderer(this, EnumRenderStage.Before, "helvehammerphysics");
            }

            setRenderer();
            refreshEnvironment();
            updateKinematics();
        }

        public bool CanUseAnvil(out string failureCode)
        {
            failureCode = null;
            IBlockAccessor accessor = Api.World.BlockAccessor;
            BlockPos pos = new(anvilPos.dimension);
            foreach (BlockFacing face in BlockFacing.HORIZONTALS)
            {
                pos.Set(anvilPos).Add(face, -anvilDistance);
                if (pos.Equals(Pos) || !accessor.IsValidPos(pos)) continue;
                if (accessor.GetChunkAtBlockPos(pos) == null) return false;

                Block block = accessor.GetBlock(pos);
                if (block is not BlockHelveHammer || block.Variant["side"] != face.Code) continue;

                BEHelveHammer hammer = accessor.GetBlockEntity(pos) as BEHelveHammer;
                if (hammer?.HammerStack != null)
                {
                    failureCode = "helvehammer-anviloccupied";
                    return false;
                }
            }
            return true;
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder sb)
        {
            base.GetBlockInfo(forPlayer, sb);
            if (HammerStack != null && !CanUseAnvil(out string failureCode) && failureCode != null) sb.AppendLine(Lang.Get("ingameerror-" + failureCode));
        }


        public override void OnBlockPlaced(ItemStack byItemStack = null)
        {
            base.OnBlockPlaced(byItemStack);

            if (byItemStack != null)
            {
                PlacedStack = byItemStack.Clone();
                PlacedStack.StackSize = 1;
                MarkDirty(true);
            }

        }

        public void updateAngle()
        {

        }

        void setRenderer()
        {
            if (capi == null) return;

            renderer?.Dispose();
            renderer = null;
            if (HammerStack == null) return;

            renderer = new HelveHammerRenderer(capi, this, Pos, GenHammerMesh());
            capi.Event.RegisterRenderer(renderer, EnumRenderStage.Opaque, "helvehammer");
            capi.Event.RegisterRenderer(renderer, EnumRenderStage.ShadowFar, "helvehammer");
            capi.Event.RegisterRenderer(renderer, EnumRenderStage.ShadowNear, "helvehammer");
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            BlockHelveHammer block = (BlockHelveHammer)Block;
            if (block.MaterialProperties?.GetMaterialKey(PlacedStack) == null) return base.OnTesselation(mesher, tesselator);

            Shape shape = capi.TesselatorManager.GetCachedShape(block.Shape.Base);
            tesselator.TesselateShape(block.Code + " base", shape, out MeshData mesh, block.GetMaterialTextureSource(capi, shape, block.Code + " base", PlacedStack), new Vec3f(0, block.Shape.rotateY, 0));
            mesher.AddMeshData(mesh);
            return true;
        }

        public override void OnBlockBroken(IPlayer byPlayer = null)
        {
            if (HammerStack != null)
            {
                Api.World.SpawnItemEntity(HammerStack, Pos);
            }
            base.OnBlockBroken(byPlayer);
        }

        private MeshData GenHammerMesh()
        {
            Block block = Api.World.BlockAccessor.GetBlock(Pos);
            if (block.BlockId == 0) return null;
            ITesselatorAPI mesher = ((ICoreClientAPI)Api).Tesselator;
            Shape shape = capi.TesselatorManager.GetCachedShape(HammerStack.Item.Shape.Base);
            var materialBehavior = HammerStack.Collectible.GetCollectibleBehavior<CollectibleBehaviorMechanicalMaterial>(true);
            ITexPositionSource textureSource = materialBehavior?.GetMaterialTextureSource(shape, HammerStack, capi.BlockTextureAtlas) ?? this;
            mesher.TesselateShape("helvehammerhead", shape, out MeshData mesh, textureSource);

            return mesh;
        }

        private void onEvery25ms(float dt)
        {
            if (HammerStack == null) return;
            refreshEnvironment();
            updateKinematics();
            MechanicalNetwork network = mptoggle?.Network;
            if (network == null || !network.Valid || !network.fullyLoaded) advanceMotion(dt);
            syncElapsed += dt;
            if (syncElapsed >= 0.1f)
            {
                syncElapsed = 0;
                if (lastSyncedAngle != motion.Angle || lastSyncedVelocity != motion.AngularVelocity)
                {
                    lastSyncedAngle = motion.Angle;
                    lastSyncedVelocity = motion.AngularVelocity;
                    motionVersion++;
                    MarkDirty();
                }
            }
        }

        public double RenderOrder => 0.001;
        public int RenderRange => 9999;

        public void OnRenderFrame(float dt, EnumRenderStage stage)
        {
            if (capi.IsGamePaused || HammerStack == null) return;
            refreshEnvironment();
            updateKinematics();
            if (mptoggle?.Network == null) advanceMotion(dt);
            updateCollider(dt);
        }

        public bool CanMoveHammer(BEBehaviorMPToggle toggle)
        {
            if (HammerStack == null || !IsDrivenBy(toggle)) return true;
            refreshEnvironment();
            updateKinematics();
            return kinematics == null || isClear(envelope);
        }

        public void AdvanceHammer(BEBehaviorMPToggle toggle, double fromAngle, double toAngle, float dt)
        {
            if (HammerStack == null || !IsDrivenBy(toggle)) return;
            // Moving intervals already validated the assembly during the network preview.
            if (fromAngle == toAngle || toggle != mptoggle)
            {
                refreshEnvironment();
                updateKinematics();
                if (!isClear(envelope)) return;
            }
            if (kinematics == null) return;
            onHits(advanceNetworkMotion(toggle, fromAngle, toAngle, dt));
            if (Api.Side == EnumAppSide.Server) updateCollider(dt);
        }

        public float GetHammerResistance(BEBehaviorMPToggle toggle, float speed, out float inertia)
        {
            inertia = 0;
            if (HammerStack == null || !IsDrivenBy(toggle)) return 0;
            if (mptoggle != toggle) refreshEnvironment();
            updateKinematics();
            if (kinematics == null) return 0;

            // Average over the travel since the last torques sample which includes gaps betweel lobes
            if (motion.Travel > 0)
            {
                float resistance = (float)(motion.LiftWork / motion.Travel);
                inertia = (float)(motion.InertiaIntegral / motion.Travel);
                motion.Travel = motion.LiftWork = motion.InertiaIntegral = 0;
                return resistance;
            }

            double phase = toggle.AngleRad;
            double direction = toggle.IsRotationReversed() ? -speed : speed;
            inertia = (float)kinematics.GetEffectiveInertia(motion, phase, direction);
            return (float)Math.Abs(kinematics.GetLiftingTorque(motion, phase, direction) * kinematics.LoadScale);
        }

        void refreshEnvironment()
        {
            targetAnvil = Api.World.BlockAccessor.GetBlockEntity(anvilPos) as BlockEntityAnvil;
            BEBehaviorMPToggle toggle = Api.World.BlockAccessor.GetBlockEntity(togglePos)?.GetBehavior<BEBehaviorMPToggle>();
            bool validToggle = toggle?.ValidHammerBase(Pos) == true;
            ignoredTerrain[0] = Pos;
            ignoredTerrain[1] = validToggle ? togglePos : Pos;
            ignoredTerrain[2] = targetAnvil != null ? anvilPos : Pos;
            mptoggle = validToggle && toggle.HasToggle ? toggle : null;
        }

        void refreshHammer()
        {
            kinematics = null;
            hammerGeometry = null;
            geometryInitialized = false;
            collider.Unregister(Api);
            setRenderer();
            if (Api == null || facing == null) return;
            updateKinematics();
        }

        void updateKinematics()
        {
            if (HammerStack == null) return;
            CollectibleObject part = mptoggle?.ToggleStack?.Collectible;
            bool reversed = mptoggle?.IsRotationReversed() == true;
            if (geometryInitialized && camPart == part && camReversed == reversed) return;
            collider.Unregister(Api);
            motion.Travel = motion.LiftWork = motion.InertiaIntegral = 0;
            camPart = part;
            camReversed = reversed;
            hammerGeometry = MechanicalCollisionGeometry.Get(Api, HammerStack);
            kinematics = ((BlockHelveHammer)Block).GetKinematics(HammerStack, hammerGeometry, mptoggle);
            strikeHeight = -1;
            geometryInitialized = true;
            envelope = createEnvelope(kinematics, hammerGeometry);
            collider.RegisterEnvelope(Api, Pos, envelope);
            updateCollider(0);
        }

        double getStrikeAngle()
        {
            if (targetAnvil == null)
            {
                strikeHeight = -1;
                strikeAngle = 0;
                return strikeAngle;
            }
            double height = 0;
            IBlockAccessor accessor = Api.World.BlockAccessor;
            foreach (Cuboidf box in targetAnvil.Block.GetCollisionBoxes(accessor, anvilPos) ?? []) height = Math.Max(height, box.Y2);
            if (height != strikeHeight)
            {
                strikeHeight = height;
                strikeAngle = kinematics.GetStrikeAngle(height);
            }
            return strikeAngle;
        }

        void advanceMotion(float dt)
        {
            if (kinematics == null || HammerStack == null) return;
            if (isClear(envelope))
            {
                double phase = mptoggle?.AngleRad ?? 0;
                onHits(kinematics.Advance(ref motion, phase, phase, dt, getStrikeAngle()));
            }
            if (Api.Side == EnumAppSide.Server) updateCollider(dt);
        }

        int advanceNetworkMotion(BEBehaviorMPToggle toggle, double fromAngle, double toAngle, float dt)
        {
            double phase = toggle.GetShaftAngle(fromAngle);
            double strike = getStrikeAngle();
            bool measureLoad = Api.Side == EnumAppSide.Server;
            if (toggle.AngleTransform == null)
            {
                return kinematics.Advance(ref motion, phase, toggle.GetShaftAngle(toAngle), dt, strike, measureLoad);
            }

            double travel = Math.Abs((toAngle - fromAngle) * toggle.GearedRatio);
            int steps = (int)Math.Clamp(Math.Ceiling(travel / HelveHammerKinematics.PhaseStep), 1, maxLinkageSteps);
            int hits = 0;
            for (int step = 0; step < steps; step++)
            {
                double next = toggle.GetShaftAngle(fromAngle + (toAngle - fromAngle) * (step + 1) / steps);
                hits += kinematics.Advance(ref motion, phase, next, (double)dt / steps, strike, measureLoad);
                phase = next;
            }
            return hits;
        }

        void onHits(int hits)
        {
            if (Api.Side != EnumAppSide.Server || hits == 0 || targetAnvil == null || !CanUseAnvil(out _)) return;
            for (int i = 0; i < hits; i++)
            {
                targetAnvil.OnHelveHammerHit();
                Api.World.PlaySoundAt(new AssetLocation("sounds/effect/anvilhit"), anvilPos.X + 0.5, anvilPos.InternalY + 0.5, anvilPos.Z + 0.5, null, 0.3f + (float)Api.World.Rand.NextDouble() * 0.2f, 12, 1);
            }
        }

        Cuboidd[] createEnvelope(HelveHammerKinematics model, MechanicalCollisionGeometry geometry)
        {
            if (model != null) return model.CreateOperatingEnvelope(motion.Angle);
            return geometry?.GetRotationEnvelope(_ => getStationaryTransform(false), 0, 0, new Vec3d(0.5, 0, 0.5)) ?? [];
        }

        public bool CanFitHammer(ItemStack stack)
        {
            refreshEnvironment();
            var geometry = MechanicalCollisionGeometry.Get(Api, stack);
            return isClear(createEnvelope(((BlockHelveHammer)Block).GetKinematics(stack, geometry, mptoggle), geometry));
        }

        public bool CanFitToggle(BEBehaviorMPToggle toggle, ItemStack stack)
        {
            if (HammerStack == null || !IsDrivenBy(toggle)) return true;
            refreshEnvironment();
            Cuboidd[] boxes = createEnvelope(((BlockHelveHammer)Block).GetKinematics(HammerStack, hammerGeometry, toggle, stack), hammerGeometry);
            return isClear(boxes, toggle);
        }

        bool isClear(Cuboidd[] boxes, BEBehaviorMPToggle toggle = null)
        {
            toggle ??= mptoggle;
            ignoredColliders[0] = ColliderId;
            ignoredColliders[1] = EnvelopeId;
            ignoredColliders[2] = toggle?.ColliderId ?? 0;
            ignoredColliders[3] = toggle?.EnvelopeId ?? 0;
            return boxes == null || MechanicalCollisionGeometry.IsClear(Api, boxes, Pos, ignoredTerrain, ignoredColliders);
        }

        void updateCollider(float dt)
        {
            Cuboidd[] boxes = kinematics?.CollisionBoxes ?? hammerGeometry?.Boxes;
            if (boxes == null || HammerStack == null) return;
            collider.Update(Api, Pos, boxes, HammerTransform, Block.SelectionBoxes?.Length ?? 0, dt);
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);

            PlacedStack = tree.GetItemstack("placedStack");
            PlacedStack?.ResolveBlockOrItem(worldAccessForResolve);

            ItemStack stack = tree.GetItemstack("hammerStack");
            stack?.ResolveBlockOrItem(worldAccessForResolve);
            bool changed = hammerStack?.Collectible != stack?.Collectible;
            var materials = stack?.Collectible.GetCollectibleBehavior<CollectibleBehaviorMechanicalMaterial>(true)?.MaterialProperties;
            bool materialChanged = materials?.GetMaterialKey(hammerStack) != materials?.GetMaterialKey(stack);
            hammerStack = stack;
            long version = tree.GetLong("hammerMotionVersion");
            if (Api == null || worldAccessForResolve.Side == EnumAppSide.Server || changed)
            {
                motion.Angle = tree.GetDouble("hammerAngle");
                motion.AngularVelocity = tree.GetDouble("hammerVelocity");
            }
            else if (version != motionVersion)
            {
                motion.Angle += (tree.GetDouble("hammerAngle") - motion.Angle) * 0.5;
                motion.AngularVelocity = tree.GetDouble("hammerVelocity");
            }
            motionVersion = version;
            if (changed) refreshHammer();
            else if (materialChanged) setRenderer();
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetItemstack("hammerStack", HammerStack);
            if (PlacedStack == null) tree.RemoveAttribute("placedStack");
            else tree.SetItemstack("placedStack", PlacedStack);

            tree.SetDouble("hammerAngle", motion.Angle);
            tree.SetDouble("hammerVelocity", motion.AngularVelocity);
            tree.SetLong("hammerMotionVersion", motionVersion);
        }


        public override void OnBlockUnloaded()
        {
            base.OnBlockUnloaded();

            Dispose();
        }

        public override void OnBlockRemoved()
        {
            base.OnBlockRemoved();

            Dispose();
        }

        public void Dispose()
        {
            capi?.Event.UnregisterRenderer(this, EnumRenderStage.Before);
            renderer?.Dispose();
            renderer = null;
            collider.Unregister(Api);
            mptoggle = null;
        }


        public override void OnLoadCollectibleMappings(IWorldAccessor worldForNewMappings, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, int schematicSeed, bool resolveImports)
        {
            base.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, schematicSeed, resolveImports);

            if (PlacedStack != null)
            {
                if (!PlacedStack.FixMapping(oldBlockIdMapping, oldItemIdMapping, worldForNewMappings)) PlacedStack = null;
                else PlacedStack.Collectible.OnLoadCollectibleMappings(worldForNewMappings, new DummySlot(PlacedStack), oldBlockIdMapping, oldItemIdMapping, resolveImports);
            }

            hammerStack?.FixMapping(oldBlockIdMapping, oldItemIdMapping, worldForNewMappings);
        }

        public override void OnStoreCollectibleMappings(Dictionary<int, AssetLocation> blockIdMapping, Dictionary<int, AssetLocation> itemIdMapping)
        {
            base.OnStoreCollectibleMappings(blockIdMapping, itemIdMapping);

            PlacedStack?.Collectible.OnStoreCollectibleMappings(Api.World, new DummySlot(PlacedStack), blockIdMapping, itemIdMapping);
            hammerStack?.Collectible.OnStoreCollectibleMappings(Api.World, new DummySlot(HammerStack), blockIdMapping, itemIdMapping);
        }
    }
}
