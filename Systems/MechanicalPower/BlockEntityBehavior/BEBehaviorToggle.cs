using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPToggle : BEBehaviorMPBase, IRenderer
    {
        protected readonly BlockFacing[] orients = new BlockFacing[2];

        protected readonly BlockPos[] sides = new BlockPos[2];

        ICoreClientAPI capi;
        string orientations;
        AssetLocation toggleStandLoc;
        ItemStack toggleStack;
        bool legacyToggleMigrated;
        MechanicalCollisionGeometry collisionGeometry;
        CollectibleObject colliderPart;
        readonly MechanicalPartCollider collider = new();
        float hammerInertia;
        Cuboidd[] envelope = [];
        bool colliderReversed;
        readonly double[] poseQuaternion = new double[4];
        readonly BlockPos[] ignoredTerrain = new BlockPos[5];
        readonly long[] ignoredColliders = new long[6];

        static readonly AssetLocation legacyToggleCode = new("helvehammertoggle");

        public BEBehaviorMPToggle(BlockEntity blockentity) : base(blockentity)
        {
        }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            toggleStandLoc = AssetLocation.Create("block/wood/mechanics/toggle-stand.json", Block.Code?.Domain);
            if (Block.Attributes?["toggleStandLoc"].Exists == true)
            {
                toggleStandLoc = Block.Attributes?["toggleStandLoc"].AsObject<AssetLocation>();
            }
            toggleStandLoc.WithPathAppendixOnce(".json").WithPathPrefixOnce("shapes/");

            if (api.Side == EnumAppSide.Client)
            {
                capi = api as ICoreClientAPI;
            }

            orientations = Block.Variant["orientation"];
            switch (orientations)
            {
                case "ns":
                    AxisSign = new int[] { 0, 0, -1 };
                    orients[0] = BlockFacing.NORTH;
                    orients[1] = BlockFacing.SOUTH;

                    sides[0] = Position.AddCopy(BlockFacing.WEST);
                    sides[1] = Position.AddCopy(BlockFacing.EAST);
                    break;

                case "we":
                    AxisSign = new int[] { -1, 0, 0 };
                    orients[0] = BlockFacing.WEST;
                    orients[1] = BlockFacing.EAST;

                    sides[0] = Position.AddCopy(BlockFacing.NORTH);
                    sides[1] = Position.AddCopy(BlockFacing.SOUTH);
                    break;
            }
            ignoredTerrain[3] = Position.Copy();
            ignoredTerrain[4] = Position.Copy();
            if (capi != null) capi.Event.RegisterRenderer(this, EnumRenderStage.Before, "togglephysics");
            refreshCollider();
        }

        public bool HasToggle => toggleStack?.Collectible != null;

        public ItemStack ToggleStack => toggleStack;
        public long ColliderId => collider.Id;
        public long EnvelopeId => collider.EnvelopeId;
        public override bool RequiresNetworkTick => true;

        public void GetToggleRotation(double phase, out float rotX, out float rotY, out float rotZ)
        {
            float angle = (float)GameMath.Mod(phase, Math.Tau);
            rotX = angle * AxisSign[0];
            rotY = angle * AxisSign[1];
            rotZ = angle * AxisSign[2];
            if (AxisSign[0] == 0 ^ IsRotationReversed())
            {
                rotY = GameMath.PI;
                rotZ = -rotZ;
            }
        }

        public ColliderTransform GetToggleTransform(double phase, bool worldPosition = true)
        {
            GetToggleRotation(phase, out float rotX, out float rotY, out float rotZ);
            poseQuaternion[0] = poseQuaternion[1] = poseQuaternion[2] = 0;
            poseQuaternion[3] = 1;
            Quaterniond.RotateX(poseQuaternion, poseQuaternion, rotX);
            Quaterniond.RotateY(poseQuaternion, poseQuaternion, rotY);
            Quaterniond.RotateZ(poseQuaternion, poseQuaternion, rotZ);
            Quaterniond.RotateX(poseQuaternion, poseQuaternion, Block.Shape.rotateX * GameMath.DEG2RAD_DOUBLE);
            Quaterniond.RotateY(poseQuaternion, poseQuaternion, Block.Shape.rotateY * GameMath.DEG2RAD_DOUBLE);
            Quaterniond.RotateZ(poseQuaternion, poseQuaternion, Block.Shape.rotateZ * GameMath.DEG2RAD_DOUBLE);
            ColliderTransform rotation = new(0, 0, 0, poseQuaternion[0], poseQuaternion[1], poseQuaternion[2], poseQuaternion[3]);
            rotation.TransformPoint(0.5, 0.5, 0.5, out double x, out double y, out double z);
            return new ColliderTransform(0.5 - x + (worldPosition ? Position.X : 0), 0.5 - y + (worldPosition ? Position.Y : 0), 0.5 - z + (worldPosition ? Position.Z : 0), rotation.QuaternionX, rotation.QuaternionY, rotation.QuaternionZ, rotation.QuaternionW);
        }

        public override double GetNetworkMoveLimit(double fromAngle, double toAngle, float dt)
        {
            refreshCollider();
            BEHelveHammer first = getHammer(sides[0]);
            BEHelveHammer second = getHammer(sides[1]);
            if (!isClear(envelope, first, second)) return 0;
            if (first?.CanMoveHammer(this) == false || second?.CanMoveHammer(this) == false) return 0;
            return 1;
        }

        public override void OnNetworkTick(double fromAngle, double toAngle, float dt)
        {
            refreshCollider();
            foreach (BlockPos pos in sides)
            {
                (Api.World.BlockAccessor.GetBlockEntity(pos) as BEHelveHammer)?.AdvanceHammer(this, fromAngle, toAngle, dt);
            }
            if (Api.Side == EnumAppSide.Server) updateCollider(dt);
        }

        public ItemStack GetToggleStack() => HasToggle ? toggleStack.Clone() : null;

        public override string GetShaftMaterial(BlockFacing face) => ((BlockToggle)Block).IsOrientedTo(face) ? BlockMPBase.GetShaftMaterial(toggleStack) : null;

        public override EnumMechanicalPowerConnectorFlags ConnectorFlags => BlockMPBase.GetConnectorFlags(toggleStack) ?? base.ConnectorFlags;

        public bool TryInsertToggle(IPlayer byPlayer)
        {
            ItemSlot slot = byPlayer.InventoryManager.ActiveHotbarSlot;
            if (HasToggle || slot.Empty || !slot.Itemstack.Collectible.GetTags(slot.Itemstack).Overlaps(((BlockToggle)Block).ToggleTag)) return false;
            if (!BlockMPBase.FitsShaftsAlong(Api.World, Position, orients[0], BlockMPBase.GetShaftMaterial(slot.Itemstack)))
            {
                capi?.TriggerIngameError(this, "shaftmaterial", Lang.Get("placefailure-shaftmaterial"));
                return false;
            }
            if (!CanFitToggle(slot.Itemstack))
            {
                capi?.TriggerIngameError(this, "obstructed", Lang.Get("ingameerror-helvehammer-obstructed"));
                return false;
            }

            toggleStack = slot.Itemstack.Clone();
            toggleStack.StackSize = 1;
            if (byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }

            Api.World.PlaySoundAt(Block.Sounds.Place, Position, -0.25, byPlayer);
            updateShape(Api.World);
            refreshCollider();
            Blockentity.MarkDirty(true);

            if (Api.Side == EnumAppSide.Server)
            {
                CreateJoinAndDiscoverNetwork(orients[0]);
                CreateJoinAndDiscoverNetwork(orients[1]);
                tryConnect(orients[0]);
            }
            return true;
        }

        protected override bool tryConnectToNetwork(BlockFacing toFacing, out Vec3i unloadedChunkPos)
        {
            unloadedChunkPos = null;
            return HasToggle && base.tryConnectToNetwork(toFacing, out unloadedChunkPos);
        }

        protected override float? getSpeedForDisplay(IPlayer forPlayer) => HasToggle ? CurrentSpeed : null;

        protected override CompositeShape GetShape() => HasToggle ? base.GetShape() : null;

        protected override void updateShape(IWorldAccessor worldForResolve)
        {
            bool rendered = Shape != null;
            base.updateShape(worldForResolve);
            if (!rendered) manager?.AddDeviceForRender(this);
        }

        public override bool TryGetMaterialUvOffset(string textureCode, Vec2f offset)
        {
            ((BlockMPBase)Block).GetMaterialUvOffset(capi, toggleStack, textureCode, offset);
            return true;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            legacyToggleMigrated = !tree.HasAttribute("toggleStack");
            if (legacyToggleMigrated)
            {
                Item item = worldAccessForResolve.GetItem(legacyToggleCode);
                toggleStack = item == null ? null : new ItemStack(item);
            }
            else
            {
                toggleStack = tree.GetItemstack("toggleStack");
                toggleStack?.ResolveBlockOrItem(worldAccessForResolve);
            }

            base.FromTreeAttributes(tree, worldAccessForResolve);
            if (Api != null && sides[0] != null) refreshCollider();
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetItemstack("toggleStack", toggleStack);
        }

        public override void OnLoadCollectibleMappings(IWorldAccessor worldForNewMappings, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, int schematicSeed, bool resolveImports)
        {
            base.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, schematicSeed, resolveImports);
            
            if (legacyToggleMigrated || toggleStack == null)
            {
                legacyToggleMigrated = false;
                return;
            }

            if (!toggleStack.FixMapping(oldBlockIdMapping, oldItemIdMapping, worldForNewMappings))
            {
                toggleStack = null;
                return;
            }
            toggleStack.Collectible.OnLoadCollectibleMappings(worldForNewMappings, new DummySlot(toggleStack), oldBlockIdMapping, oldItemIdMapping, resolveImports);
        }

        public override void OnStoreCollectibleMappings(Dictionary<int, AssetLocation> blockIdMapping, Dictionary<int, AssetLocation> itemIdMapping)
        {
            base.OnStoreCollectibleMappings(blockIdMapping, itemIdMapping);
            toggleStack?.Collectible?.OnStoreCollectibleMappings(Api.World, new DummySlot(toggleStack), blockIdMapping, itemIdMapping);
        }

        public bool ValidHammerBase(BlockPos pos)
        {
            return sides[0] == pos || sides[1] == pos;
        }

        public override float GetMaxTorque(BlockFacing gearFace)
        {
            if (gearFace != null || !HasToggle) return 0;
            return toggleStack.Collectible.GetCollectibleBehavior<CollectibleBehaviorMechanicalMaterial>(true)?.GetMaxTorque(toggleStack) ?? 0;
        }

        public override void BreakFromOverload(BlockFacing gearFace)
        {
            if (!HasToggle) return;
            ItemStack dropped = toggleStack;
            toggleStack = null;
            manager.OnNodeRemoved(this);
            updateShape(Api.World);
            refreshCollider();
            Blockentity.MarkDirty(true);
            Api.World.SpawnItemEntity(dropped, Position.ToVec3d().Add(0.5, 0.5, 0.5));
        }

        public override float GetResistance() => 0.0005f;

        public override float GetTorque(long tick, float speed, out float resistance)
        {
            float torque = base.GetTorque(tick, speed, out resistance);
            hammerInertia = 0;
            foreach (BlockPos pos in sides)
            {
                BEHelveHammer hammer = getHammer(pos);
                if (hammer == null) continue;
                resistance += hammer.GetHammerResistance(this, speed, out float inertia);
                hammerInertia += inertia;
            }
            return torque;
        }

        public override float GetRotationalInertia() => base.GetRotationalInertia() + hammerInertia;

        public Cuboidf[] GetToggleSelectionBoxes(Cuboidf[] baseBoxes) => collisionGeometry?.GetSelectionBoxes(GetToggleTransform(AngleRad, false), baseBoxes) ?? baseBoxes;

        public bool CanFitToggle(ItemStack stack)
        {
            MechanicalCollisionGeometry geometry = MechanicalCollisionGeometry.Get(Api, stack);
            if (geometry == null) return true;
            BEHelveHammer first = getHammer(sides[0]);
            BEHelveHammer second = getHammer(sides[1]);
            return isClear(createEnvelope(geometry), first, second)
                && first?.CanFitToggle(this, stack) != false
                && second?.CanFitToggle(this, stack) != false;
        }

        Cuboidd[] createEnvelope(MechanicalCollisionGeometry geometry)
        {
            return geometry.GetRotationEnvelope(phase => GetToggleTransform(phase, false), 0, Math.Tau, new Vec3d(0.5, 0.5, 0.5));
        }

        BEHelveHammer getHammer(BlockPos pos)
        {
            BEHelveHammer hammer = Api.World.BlockAccessor.GetBlockEntity(pos) as BEHelveHammer;
            return hammer?.IsDrivenBy(this) == true ? hammer : null;
        }

        bool isClear(Cuboidd[] boxes, BEHelveHammer first, BEHelveHammer second)
        {
            ignoredTerrain[0] = Position;
            ignoredTerrain[1] = first?.Pos ?? Position;
            ignoredTerrain[2] = second?.Pos ?? Position;
            for (int i = 0; i < orients.Length; i++)
            {
                BlockPos pos = ignoredTerrain[i + 3].Set(Position).Add(orients[i]);
                BlockMPBase block = Api.World.BlockAccessor.GetBlock(pos) as BlockMPBase;
                if (block == null || !HasCompatibleConnector(block) || !block.HasMechPowerConnectorAt(Api.World, pos, orients[i].Opposite, Block as BlockMPBase)) pos.Set(Position);
            }
            ignoredColliders[0] = ColliderId;
            ignoredColliders[1] = EnvelopeId;
            ignoredColliders[2] = first?.ColliderId ?? 0;
            ignoredColliders[3] = first?.EnvelopeId ?? 0;
            ignoredColliders[4] = second?.ColliderId ?? 0;
            ignoredColliders[5] = second?.EnvelopeId ?? 0;
            return MechanicalCollisionGeometry.IsClear(Api, boxes, Position, ignoredTerrain, ignoredColliders);
        }

        void refreshCollider()
        {
            bool reversed = IsRotationReversed();
            if (colliderPart == toggleStack?.Collectible && colliderReversed == reversed) return;
            collider.Unregister(Api);
            colliderPart = toggleStack?.Collectible;
            colliderReversed = reversed;
            collisionGeometry = MechanicalCollisionGeometry.Get(Api, toggleStack);
            envelope = collisionGeometry == null ? [] : createEnvelope(collisionGeometry);
            collider.RegisterEnvelope(Api, Position, envelope);
            updateCollider(0);
        }

        void updateCollider(float dt)
        {
            if (collisionGeometry == null) return;
            collider.Update(Api, Position, collisionGeometry.Boxes, GetToggleTransform(AngleRad), Block.SelectionBoxes?.Length ?? 0, dt);
        }

        public double RenderOrder => 0.002;
        public int RenderRange => 9999;

        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (capi.IsGamePaused) return;
            updateCollider(deltaTime);
        }

        public void Dispose()
        {
            capi?.Event.UnregisterRenderer(this, EnumRenderStage.Before);
            collider.Unregister(Api);
        }

        public override void OnBlockRemoved()
        {
            Dispose();
            base.OnBlockRemoved();
        }

        public override void OnBlockUnloaded()
        {
            Dispose();
            base.OnBlockUnloaded();
        }

        public bool IsAttachedToBlock()
        {
            if (orientations == "ns" || orientations == "we")
            {
                return 
                    Api.World.BlockAccessor.IsSideSolid(Position.X, Position.Y - 1, Position.Z, BlockFacing.UP) ||
                    Api.World.BlockAccessor.IsSideSolid(Position.X, Position.Y + 1, Position.Z, BlockFacing.DOWN)
                ;
            }

            return false;
        }


        MeshData getStandMesh(string orient)
        {
            BlockMPBase toggleBlock = Block as BlockMPBase;
            ItemStack stack = PlacedStack;
            string materialKey = toggleBlock?.GetMaterialKey(stack);
            string cacheKey = materialKey == null ? $"{Block.Code}-{orient}-stand" : $"{Block.Code}-{orient}-stand-{materialKey}";
            return ObjectCacheUtil.GetOrCreate(Api, cacheKey, () =>
            {
                Shape shape = API.Common.Shape.TryGet(capi, toggleStandLoc);
                MeshData mesh;
                if (materialKey == null)
                {
                    capi.Tesselator.TesselateShape(Block, shape, out mesh);
                }
                else
                {
                    string sourceForLogging = $"{Block.Code} stand";
                    capi.Tesselator.TesselateShape(sourceForLogging, shape, out mesh, toggleBlock.GetMaterialTextureSource(capi, shape, sourceForLogging, stack));
                }

                if (orient == "ns")
                {
                    mesh.Rotate(0, GameMath.PIHALF, 0);
                }

                return mesh;
            });
        }


        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            MeshData mesh = getStandMesh(Block.Variant["orientation"]);
            mesher.AddMeshData(mesh);

            return base.OnTesselation(mesher, tesselator);
        }


    }
}
