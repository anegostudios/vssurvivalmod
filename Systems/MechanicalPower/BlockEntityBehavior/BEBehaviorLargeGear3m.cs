using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPLargeGear3m : BEBehaviorMPBase
    {
        readonly MechanicalPartCollider collider = new();
        public MechanicalRotor Rotor { get; private set; }
        public Cuboidf[] RotorSelectionBoxes => Rotor?.GetSelectionBoxes(UnwrappedAngleRad, []);
        public override bool RequiresNetworkTick => true;
        public override bool IsMotionLoaded => Rotor == null || Rotor.IsLoaded(Api.World.BlockAccessor);
        public override BlockFacing ContactGearFace => Rotor?.Sweep.ContactBoxIndex == BlockLargeGear3m.AxleIndex ? null : BodyFace;

        const float bodyFriction = 0.004f - BEBehaviorMPAxle.FrictionResistance;
        readonly Vec2f axleUvOffset = new();
        bool legacyAxle;

        ItemStack axleStack => PlacedStack?.Attributes.GetItemstack(BlockLargeGear3m.AxleAttribute);
        public bool HasAxle => axleStack?.Block is BlockAxle;
        public BlockFacing BodyFace => BlockLargeGear3m.GetStubFacing(Block);

        public float ratio = 5.5f;

        EnumAxis gearAxis => BlockLargeGear3m.GetGearAxis(Block);

        BlockFacing[] axleFacings => BlockLargeGear3m.GetAxleFacings(Block);

        BlockFacing[] ringFacings => BlockLargeGear3m.GetRingFacings(Block);

        // The disc sits opposite the axle stub where the rim meets its ring gears.
        bool rimMirrored
        {
            get
            {
                BlockFacing stub = Block == null ? BlockFacing.UP : BlockLargeGear3m.GetStubFacing(Block);
                return stub == BlockFacing.DOWN || stub == BlockFacing.SOUTH || stub == BlockFacing.EAST;
            }
        }

        public bool IsRimInverted()
        {
            return (GetPropagationDirection() == axleFacings[1]) ^ rimMirrored;
        }

        public BEBehaviorMPLargeGear3m(BlockEntity blockentity) : base(blockentity)
        {
        }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            SetRotorAxis(gearAxis);
            refreshAxle(api.World);
            refreshRotor();
        }

        void refreshRotor()
        {
            var gear = (BlockLargeGear3m)Block;
            if (gear.CollisionShape == null) return;
            if (!HasAxle)
            {
                collider.Unregister(Api);
                Rotor = null;
                return;
            }

            Rotor ??= gear.CreateRotor(Api, Pos, isCageGear);
            Rotor.Update(Api, collider, UnwrappedAngleRad, 0, 0);
        }

        bool isCageGear(Block block, BlockPos pos)
        {
            return block is BlockAngledGears gear && gear.IsCageGear && ((BELargeGear3m)Blockentity).HasGearAt(pos)
                && pos.FacingFrom(Pos) == gear.Facings[0];
        }

        public override MechanicalRotationSweep GetRotationSweep(long colliderId, double fromAngle, double toAngle)
        {
            if (colliderId != collider.Id || AngleTransform != null || Rotor == null) return null;
            Rotor.Sweep.Begin(GetShaftAngle(fromAngle), GetShaftAngle(toAngle));
            return Rotor.Sweep;
        }

        public override double GetNetworkMoveLimit(double fromAngle, double toAngle, float dt)
        {
            return Rotor?.GetNetworkMoveLimit(this, fromAngle, toAngle, collider.Id) ?? 1;
        }

        public override void OnNetworkTick(double fromAngle, double toAngle, float dt)
        {
            Rotor?.Update(Api, collider, GetShaftAngle(toAngle), 0, dt);
        }

        public override void OnBlockRemoved()
        {
            collider.Unregister(Api);
            base.OnBlockRemoved();
        }

        public override void OnBlockUnloaded()
        {
            collider.Unregister(Api);
            base.OnBlockUnloaded();
        }

        public ItemStack GetAxleStack() => HasAxle ? axleStack.Clone() : null;

        public void SetAxleStack(ItemStack stack)
        {
            BlockLargeGear3m.SetAxle(PlacedStack, stack);
            legacyAxle = false;
            updateAxleMaterial();
            updateShape(Api.World);
            refreshRotor();
            Blockentity.MarkDirty(true);
        }

        protected override CompositeShape GetShape()
        {
            return PlacedStack?.Attributes.GetBool(BlockLargeGear3m.BodyAttribute) == true ? ((BlockLargeGear3m)Block).BodyShape : base.GetShape();
        }

        public override void OnBlockPlaced(ItemStack byItemStack = null)
        {
            legacyAxle = false;
            base.OnBlockPlaced(byItemStack);
            refreshAxle(Api.World);
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            legacyAxle = false;
            base.FromTreeAttributes(tree, worldAccessForResolve);
            refreshAxle(worldAccessForResolve);
            if (Api != null) refreshRotor();
        }

        void refreshAxle(IWorldAccessor world)
        {
            if (PlacedStack == null)
            {
                base.OnBlockPlaced(new ItemStack(world.GetBlock(Block.CodeWithVariant("orientation", "u"))));
            }
            ItemStack axle = axleStack;
            if (axle == null && !PlacedStack.Attributes.GetBool(BlockLargeGear3m.BodyAttribute)
                && !PlacedStack.Attributes.HasAttribute(BlockLargeGear3m.AxleAttribute))
            {
                BlockAxle block = ((BlockLargeGear3m)Block).LegacyAxle;
                if (block != null)
                {
                    axle = new ItemStack(block);
                    string wood = PlacedStack.Attributes.GetString("wood");
                    if (wood != null) axle.Attributes.SetString("wood", wood);
                    PlacedStack.Attributes.SetItemstack(BlockLargeGear3m.AxleAttribute, axle);
                    legacyAxle = true;
                }
            }
            else if (axle != null && axle.Collectible == null)
            {
                axle.ResolveBlockOrItem(world);
            }
            updateAxleMaterial();
        }

        public override void OnLoadCollectibleMappings(IWorldAccessor worldForNewMappings, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, int schematicSeed, bool resolveImports)
        {
            ItemStack localAxle = legacyAxle ? axleStack : null;
            if (localAxle != null) PlacedStack.Attributes.RemoveAttribute(BlockLargeGear3m.AxleAttribute);
            base.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, schematicSeed, resolveImports);
            if (localAxle != null) PlacedStack?.Attributes.SetItemstack(BlockLargeGear3m.AxleAttribute, localAxle);
            refreshAxle(worldForNewMappings);
            updateShape(worldForNewMappings);
            if (Api != null) refreshRotor();
        }

        void updateAxleMaterial()
        {
            if (Api is ICoreClientAPI capi && Block is BlockLargeGear3m gear)
            {
                gear.GetMaterialUvOffset(capi, "axle", BlockMPBase.GetShaftMaterial(axleStack), axleUvOffset);
            }
        }

        public override bool TryGetMaterialUvOffset(string textureCode, Vec2f offset)
        {
            if (textureCode != "axle") return base.TryGetMaterialUvOffset(textureCode, offset);
            offset.X = axleUvOffset.X;
            offset.Y = axleUvOffset.Y;
            return true;
        }

        public override string GetShaftMaterial(BlockFacing face) => face.Axis == gearAxis && HasAxle ? BlockMPBase.GetShaftMaterial(axleStack) : null;

        public override BlockFacing GetLoadGearFace(BlockFacing side, BlockFacing meshFace) => side.Axis == gearAxis ? null : BodyFace;

        public override float GetMaxTorque(BlockFacing gearFace)
        {
            if (gearFace == BodyFace) return base.GetMaxTorque(null);
            ItemStack axle = axleStack;
            return gearFace == null && axle?.Block is BlockAxle shaft ? shaft.GetMaxTorque(axle) : 0;
        }

        public override float GetRotationalInertia() => base.GetRotationalInertia() + ((axleStack?.Block as BlockAxle)?.RotationalInertia ?? 0);

        public override float GetRotationalInertia(BlockFacing gearFace) => gearFace == BodyFace ? base.GetRotationalInertia() : 0;

        protected override IEnumerable<ItemStack> getHeatParts()
        {
            foreach (ItemStack part in base.getHeatParts()) yield return part;
            if (HasAxle) yield return axleStack;
        }

        protected override ItemStack getHeatPartForDisplay(IPlayer forPlayer)
        {
            BlockSelection selection = forPlayer?.CurrentBlockSelection;
            return selection?.Position == Pos && selection.SelectionBoxIndex == BlockLargeGear3m.AxleIndex && HasAxle ? axleStack : PlacedStack;
        }

        public override void AddFrictionWork(float work, BlockFacing gearFace = null)
        {
            addFrictionWork(gearFace == null ? axleStack : PlacedStack, work);
        }

        protected override void burnPart(ItemStack part)
        {
            ((BlockLargeGear3m)Block).RemovePart(Api.World, Pos, part == axleStack, false);
        }

        public override void BreakFromOverload(BlockFacing gearFace)
        {
            ((BlockLargeGear3m)Block).RemovePart(Api.World, Pos, gearFace == null);
        }

        public override bool IsInvertedNetworkFor(BlockPos pos)
        {
            return propagationDir == axleFacings[1]; // [1] = DOWN / SOUTH / EAST
        }

        public override void SetPropagationDirection(MechPowerPath path)
        {
            BlockFacing turnDir = getPropagationDirection(path);
            var axles = axleFacings;
            float gearedRatio = path.gearingRatio;
            if (path.NetworkDir().IsAdjacent(axles[0]))
            {
                gearedRatio /= ratio;
            }

            base.SetPropagationDirection(new MechPowerPath(turnDir, gearedRatio, null, false, path.AngleTransform));
        }

        BlockFacing getPropagationDirection(MechPowerPath path)
        {
            BlockFacing turnDir = path.NetworkDir();
            var axles = axleFacings;
            if (!turnDir.IsAdjacent(axles[0])) return turnDir;
            return path.IsInvertedTowards(Position) ^ rimMirrored ? axles[0] : axles[1];
        }

        protected override bool isPropagationDirectionConsistent(MechPowerPath path)
        {
            return propagationDir == getPropagationDirection(path);
        }

        public override bool IsPropagationDirection(BlockPos fromPos, BlockFacing test)
        {
            if (propagationDir == test) return true;

            var axles = axleFacings;
            if (test.IsAdjacent(axles[0])) // Ring gear face.
            {
                BlockFacing facing = Position.FacingFrom(fromPos);
                if (facing == test) return propagationDir == (rimMirrored ? axles[0] : axles[1]);
                if (facing == test.Opposite) return propagationDir == (rimMirrored ? axles[1] : axles[0]);
            }

            return false;
        }

        public override float GetGearedRatio(BlockFacing face)
        {
            return face.IsAdjacent(axleFacings[0]) ? this.GearedRatio * ratio : this.GearedRatio;
        }


        public override MechPowerPath[] GetMechPowerExits(MechPowerPath pathDir)
        {
            if (!HasAxle) return [];
            BlockFacing face = pathDir.OutFacing;
            BELargeGear3m beg = Blockentity as BELargeGear3m;
            var axles = axleFacings;
            var ring = ringFacings;
            BlockPos ringPos = new BlockPos(Position.dimension);
            int index = 0;

            if (face.Axis == axles[0].Axis) // Axle entry or exit.
            {
                MechPowerPath[] paths = new MechPowerPath[2 + beg.CountGears(Api)];
                paths[index] = pathDir;
                paths[++index] = pathDir.PropagatedClone(pathDir.OutFacing.Opposite, !pathDir.invert);
                bool ringInvert = face == axles[1] ^ pathDir.invert ^ rimMirrored;
                foreach (BlockFacing ringFace in ring)
                {
                    if (beg.HasGearAt(Api, ringPos.Set(Position).Add(ringFace)))
                    {
                        // Invert all ring output paths.
                        paths[++index] = new MechPowerPath(ringFace, pathDir.gearingRatio * ratio, null, ringInvert, pathDir.AngleTransform);
                    }
                }
                return addPinionPaths(paths);
            }

            MechPowerPath[] pathss = new MechPowerPath[2 + beg.CountGears(Api)];
            bool invert = pathDir.IsInvertedTowards(Position);
            pathss[0] = new MechPowerPath(axles[1], pathDir.gearingRatio / ratio, null, invert ^ rimMirrored, pathDir.AngleTransform);
            pathss[1] = new MechPowerPath(axles[0], pathDir.gearingRatio / ratio, null, !invert ^ rimMirrored, pathDir.AngleTransform);
            index = 1;
            // Ring paths invert in the opposite sense when power enters from the ring instead of the axle.
            foreach (BlockFacing ringFace in ring)
            {
                if (beg.HasGearAt(Api, ringPos.Set(Position).Add(ringFace)))
                {
                    pathss[++index] = pathDir.PropagatedClone(ringFace, !invert);  // Ring outputs keep the input ratio.
                }
            }
            return addPinionPaths(pathss);
        }

        MechPowerPath[] addPinionPaths(MechPowerPath[] paths)
        {
            List<MechPowerPath> withPinions = null;
            foreach (BlockFacing ringFace in ringFacings)
            {
                BEBehaviorMPSpurGear pinion = ((BlockLargeGear3m)Block).GetPinion(Api.World, Position, ringFace);
                if (pinion == null) continue;
                withPinions ??= [.. paths];
                withPinions.Add(GetPinionPath(pinion, ringFace));
            }
            return withPinions?.ToArray() ?? paths;
        }

        public MechPowerPath GetPinionPath(BEBehaviorMPSpurGear pinion, BlockFacing ringFace)
        {
            float pinionRatio = GearedRatio * BlockLargeGear3m.RimTeeth / pinion.GetExternalSpurToothCount(pinion.Facing);
            return new MechPowerPath(ringFace, pinionRatio, null, false, AngleTransform, propagationDir.Opposite, pinion.Facing) { LoadFrom = this };
        }

        public MechPowerPath GetPinionEntryPath(BEBehaviorMPSpurGear pinion, BlockFacing ringFace)
        {
            BlockFacing turnDir = pinion.GetPropagationDirection().Opposite;
            float rimRatio = pinion.GearedRatio * pinion.GetExternalSpurToothCount(pinion.Facing) / BlockLargeGear3m.RimTeeth * ratio;
            return new MechPowerPath(ringFace.Opposite, rimRatio, null, (turnDir == axleFacings[0]) ^ rimMirrored, pinion.AngleTransform, null, pinion.Facing) { LoadFrom = pinion };
        }

        protected override bool spreadTo(ICoreAPI api, MechanicalNetwork network, BlockPos exitPos, MechPowerPath propagatePath, out Vec3i missingChunkPos)
        {
            if (((BlockLargeGear3m)Block).GetPinion(api.World, Position, propagatePath.OutFacing) != null)
            {
                exitPos.Add(propagatePath.OutFacing);
            }
            return base.spreadTo(api, network, exitPos, propagatePath, out missingChunkPos);
        }

        public bool AngledGearNotAlreadyAdded(BlockPos position)
        {
            return ((BELargeGear3m)Blockentity).AngledGearNotAlreadyAdded(position);
        }

        public override float GetResistance()
        {
            return HasAxle ? BEBehaviorMPAxle.FrictionResistance : 0;
        }

        public override float GetFrictionResistance(BlockFacing gearFace = null) => gearFace == null ? GetResistance() : gearFace == BodyFace ? bodyFriction : 0;

        internal bool OnInteract(IPlayer byPlayer)
        {
            return true;
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder sb)
        {
            base.GetBlockInfo(forPlayer, sb);
            if (Api.World.EntityDebugMode)
            {
                //sb.AppendLine(string.Format(Lang.Get("Rotation: {0} - {1} - {2} - {3}", this.isRotationReversed(), propagationDir, network?.TurnDir, this.GearedRatio)));
            }
        }

        internal float GetSmallgearAngleRad()
        {
            float angle = rimMirrored ? GameMath.TWOPI - AngleRad : AngleRad;
            return angle * ratio;
        }
    }
}
