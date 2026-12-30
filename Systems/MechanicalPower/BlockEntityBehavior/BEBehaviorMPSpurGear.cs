using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BEBehaviorMPSpurGear : BEBehaviorMPBase, IRotatable
    {
        const float frictionResistance = 0.0005f;
        const int pinionDistance = 2;
        public BlockFacing Facing => spurBlock?.SpurFacing ?? BlockFacing.FromFirstLetter(Block.Variant["orientation"][0]);
        BlockSpurGear spurBlock => Block as BlockSpurGear;
        int toothCount => spurBlock?.ToothCount ?? 16;

        // Extra discs belong to arbors that share this cell.
        readonly HostedSpurGears extraDiscs = new("extraSpur");

        SmallBoolArray meshAlongX;
        float angleOffset;
        public override float AngleRad => base.AngleRad + angleOffset;

        public BEBehaviorMPSpurGear(BlockEntity blockentity) : base(blockentity)
        {
        }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);
            resolveThroughShaftRenderBlock(api.World);

            angleOffset = getAngleOffset();
            spurBlock?.AlignTeeth(manager, this, Facing);
            extraDiscs.AlignTeeth(manager, this);

            AxisSign = [0, 0, 0];
            switch (Facing.Index)
            {
                case 0: // N
                case 2: // S
                    AxisSign[2] = -1;
                    break;
                case 1: // E
                case 3: // W
                    AxisSign[0] = -1;
                    break;
                case 4: // U
                case 5: // D
                    AxisSign[1] = 1;
                    break;
            }
        }

        // Independent arbors passing through this cell.
        public int ExternalSpurFaceCount => (spurBlock?.SpurFacings.Length ?? 0) + extraDiscs.Count;

        public bool HasExternalSpurFace(BlockFacing face)
        {
            return spurBlock?.HasGearFacing(face) == true || extraDiscs.Has(face);
        }

        bool isExternalSpurFaceSupported(BlockFacing face)
        {
            if (!HasExternalSpurFace(face)) return false;
            return BlockSpurGear.HasDiscSupport(Api.World, Pos, face);
        }

        public bool HasExtraExternalSpurFace(BlockFacing face) => extraDiscs.Has(face);

        public override BlockFacing GetLoadGearFace(BlockFacing side, BlockFacing meshFace)
        {
            if (ExternalSpurFaceCount > 1) return HasExternalSpurFace(meshFace) ? meshFace : HasExternalSpurFace(side) ? side : null;
            return side.IsAdjacent(Facing) && HasExternalSpurFace(meshFace) ? meshFace : null;
        }

        public override float GetMaxTorque(BlockFacing gearFace) => HasExtraExternalSpurFace(gearFace) ? extraDiscs.GetMaxTorque(gearFace) : base.GetMaxTorque(null);

        protected override IEnumerable<ItemStack> getHeatParts()
        {
            foreach (ItemStack part in base.getHeatParts()) yield return part;
            if (HasThroughShaft) yield return throughShaftStack;
            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                ItemStack gear = extraDiscs.GetStack(face);
                if (gear != null) yield return gear;
            }
        }

        public override float GetPartSpeed(ItemStack part)
        {
            if (ExternalSpurFaceCount <= 1) return base.GetPartSpeed(part);
            BlockFacing supportFace = part == PlacedStack ? Facing : null;
            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (extraDiscs.GetStack(face) == part) supportFace = face;
            }
            if (supportFace == null) return 0;
            BEBehaviorMPBase support = Api.World.BlockAccessor.GetBlockEntity(Pos.AddCopy(supportFace))?.GetBehavior<BEBehaviorMPBase>();
            return support?.Network?.Valid == true && (Api.Side == EnumAppSide.Client || support.Network.fullyLoaded) ? support.CurrentSpeed : 0;
        }

        protected override ItemStack getHeatPartForDisplay(IPlayer forPlayer)
        {
            if (HasThroughShaft && forPlayer?.CurrentBlockSelection?.SelectionBoxIndex == ExternalSpurFaceCount) return throughShaftStack;
            BlockFacing face = getSelectedExternalFace(forPlayer);
            return extraDiscs.GetStack(face) ?? PlacedStack;
        }

        protected override void burnPart(ItemStack part)
        {
            if (part == throughShaftStack)
            {
                List<MechanicalNetwork> networks = GetConnectedNetworks();
                throughShaftStack = null;
                throughShaftRenderBlock = null;
                updateShape(Api.World);
                Blockentity.MarkDirty(true);
                Api.World.BlockAccessor.MarkBlockDirty(Pos);
                RebuildNetworks(networks);
                RefreshPowerConnections();
                spurBlock.OnNeighbourBlockChange(Api.World, Pos, Pos);
                return;
            }
            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (extraDiscs.GetStack(face) != part) continue;
                RemoveExtraExternalSpur(face, false);
                return;
            }
            spurBlock.RemovePrimaryDisc(Api.World, Pos, this, false);
        }

        public override void BreakFromOverload(BlockFacing gearFace)
        {
            if (HasExtraExternalSpurFace(gearFace)) RemoveExtraExternalSpur(gearFace, true);
            else base.BreakFromOverload(gearFace);
        }

        public bool TryAddExternalSpur(BlockFacing face, ItemStack gearStack, ref string failureCode)
        {
            if (face == null || gearStack?.Block is not BlockSpurGear discBlock || spurBlock == null || face.IsAdjacent(Facing))
            {
                failureCode = "requiresaxle";
                return false;
            }

            if (!spurBlock.HasCompatibleConnector(discBlock))
            {
                failureCode = "incompatibleconnector";
                return false;
            }

            if (HasThroughShaft || HasExternalSpurFace(face) || !extraDiscs.TryAdd(face, gearStack))
            {
                failureCode = "notreplaceable";
                return false;
            }

            updateShape(Api.World);
            discBlock.AlignTeeth(manager, this, face);
            Blockentity.MarkDirty(true);
            Api.World.BlockAccessor.MarkBlockDirty(Position);
            RefreshPowerConnections(face);
            return true;
        }

        // Returns 0 if the face has no disc.
        public int GetExternalSpurToothCount(BlockFacing face)
        {
            if (spurBlock?.HasGearFacing(face) == true) return toothCount;
            return extraDiscs.GetToothCount(face);
        }

        // Returns 0 if the face has no disc.
        public float GetExternalSpurRadius(BlockFacing face)
        {
            if (spurBlock?.HasGearFacing(face) == true) return spurBlock.PitchRadius;
            return extraDiscs.GetRadius(face);
        }

        public bool TryGetExternalSpur(BlockFacing face, out int toothCount, out float radius)
        {
            toothCount = GetExternalSpurToothCount(face);
            radius = GetExternalSpurRadius(face);
            return toothCount > 0 && radius > 0f;
        }

        public ItemStack[] GetExtraExternalSpurDrops() => extraDiscs.GetDrops();

        public ItemStack GetExtraExternalSpurDrop(BlockFacing face) => extraDiscs.GetDrop(face);

        public BlockSpurGear GetExtraDiscBlock(BlockFacing face) => extraDiscs.GetDiscBlock(face);

        public void GetExtraDiscMaterialUvOffset(ICoreClientAPI capi, BlockFacing face, string textureCode, Vec2f offset) => extraDiscs.GetMaterialUvOffset(capi, face, textureCode, offset);

        // A merged axle carries the arbor through this cell.
        ItemStack throughShaftStack;
        Block throughShaftRenderBlock;
        public bool HasThroughShaft => throughShaftStack?.Block is BlockAxle;

        public bool TryAddThroughShaft(ItemStack axleStack, ref string failureCode)
        {
            if (HasThroughShaft || axleStack?.Block is not BlockAxle axleBlock || ExternalSpurFaceCount > 1) return false;
            if (spurBlock?.HasCompatibleConnector(axleBlock) == false) return false;
            if (!BlockMPBase.FitsShaftsAlong(Api.World, Position, Facing, BlockMPBase.GetShaftMaterial(axleStack)))
            {
                failureCode = "shaftmaterial";
                return false;
            }

            throughShaftStack = axleStack.Clone();
            throughShaftStack.StackSize = 1;
            resolveThroughShaftRenderBlock(Api.World);
            Blockentity.MarkDirty(true);
            Api.World.BlockAccessor.MarkBlockDirty(Position);
            RefreshPowerConnections(Facing.Opposite);
            return true;
        }

        public ItemStack GetThroughShaftDrop() => HasThroughShaft ? throughShaftStack.Clone() : null;

        public override string GetShaftMaterial(BlockFacing face) => HasThroughShaft && face.Axis == Facing.Axis ? BlockMPBase.GetShaftMaterial(throughShaftStack) : null;

        public Block GetThroughShaftRenderBlock() => throughShaftRenderBlock;

        public void GetThroughShaftMaterialUvOffset(ICoreClientAPI capi, string textureCode, Vec2f offset)
        {
            if (HasThroughShaft && throughShaftRenderBlock is BlockMPBase shaftBlock)
            {
                shaftBlock.GetMaterialUvOffset(capi, throughShaftStack, textureCode, offset);
                return;
            }

            offset.X = 0;
            offset.Y = 0;
        }

        void resolveThroughShaftRenderBlock(IWorldAccessor world)
        {
            BlockAxle throughShaftBlock = throughShaftStack?.Block as BlockAxle;
            if (throughShaftBlock == null)
            {
                throughShaftRenderBlock = null;
                return;
            }

            string axisCode = Facing.Axis switch
            {
                EnumAxis.X => "we",
                EnumAxis.Y => "ud",
                _ => "ns"
            };
            throughShaftRenderBlock = world.GetBlock(throughShaftBlock.CodeWithVariant("rotation", axisCode))
                ?? throughShaftBlock;
        }

        public float GetShaftRenderAngle(BEBehaviorMPAxle axleBeh)
        {
            return axleBeh?.AngleRad ?? base.AngleRad;
        }

        // Drops the cell back to one disc when an arbor breaks.
        public void RemoveExtraExternalSpur(BlockFacing face, bool dropItem)
        {
            if (!HasExtraExternalSpurFace(face)) return;

            List<MechanicalNetwork> networks = GetConnectedNetworks();

            if (dropItem && Api.World.Side == EnumAppSide.Server)
            {
                ItemStack stack = extraDiscs.GetDrop(face);
                if (stack != null) Api.World.SpawnItemEntity(stack, Position.ToVec3d().Add(0.5, 0.5, 0.5));
            }

            extraDiscs.Remove(face);
            Blockentity.MarkDirty(true);
            Api.World.BlockAccessor.MarkBlockDirty(Position);

            RebuildNetworks(networks);
            if (Network == null) RefreshPowerConnections(spurBlock?.SpurFacing);
        }

        public float GetDiscRenderAngle(BlockFacing face, BEBehaviorMPAxle axleBeh)
        {
            float angle = axleBeh?.AngleRad ?? base.AngleRad;
            if (spurBlock?.HasGearFacing(face) ?? face == Facing) return angle + angleOffset;
            return angle + getDiscAngleOffset(GetExtraDiscBlock(face), face);
        }

        public void SetMeshAxis(BlockFacing face, bool alongX)
        {
            if (meshAlongX[face.Index] == alongX) return;

            meshAlongX[face.Index] = alongX;
            if (face == Facing) angleOffset = getDiscAngleOffset(spurBlock, face);
        }

        float getDiscAngleOffset(BlockSpurGear disc, BlockFacing face)
        {
            if (disc == null) return 0;

            float phase = disc.GetMeshPhaseDeg(Pos, face, meshAlongX[face.Index]) * GameMath.DEG2RAD;
            // The disc's local Z points away from its mounting face.
            return disc.UsesQuarterPitch && face == MechanicalRotor.GetRotationAxis(face.Axis) ? -phase : phase;
        }

        SmallBoolArray forwardingFaces;

        public override void JoinNetwork(MechanicalNetwork network)
        {
            if (ExternalSpurFaceCount > 1)
            {
                if (Network != null) LeaveNetwork();
                return;
            }

            base.JoinNetwork(network);
            angleOffset = getAngleOffset();
        }
        
        float getAngleOffset()
        {
            if (isLargeGearPinion()) return 0;
            if (spurBlock == null) return BlockSpurGear.GetDefaultMeshPhaseDeg(Pos, toothCount) * GameMath.DEG2RAD;
            return getDiscAngleOffset(spurBlock, Facing);
        }

        bool isLargeGearPinion()
        {
            foreach (BlockFacing side in BlockFacing.ALLFACES)
            {
                if (side.IsAdjacent(Facing) && getLargeGear(side) != null) return true;
            }
            return false;
        }

        public override bool JoinAndSpreadNetworkToNeighbours(ICoreAPI api, MechanicalNetwork network, MechPowerPath exitTurnDir, out Vec3i missingChunkPos)
        {
            missingChunkPos = null;
            if (disconnected) return true;
            if (ExternalSpurFaceCount <= 1) return base.JoinAndSpreadNetworkToNeighbours(api, network, exitTurnDir, out missingChunkPos);

            BlockFacing activeFace = getActiveExternalFace(exitTurnDir);
            if (activeFace == null) return true;
            if (forwardingFaces[activeFace.Index])
            {
                network.ConnectLoad(exitTurnDir.LoadFrom, this, exitTurnDir.OutFacing, exitTurnDir.spurGearFace);
                return true;
            }

            if (Network != null) LeaveNetwork();

            forwardingFaces[activeFace.Index] = true;
            try
            {
                SetPropagationDirection(exitTurnDir);
                network.ConnectLoad(exitTurnDir.LoadFrom, this, exitTurnDir.OutFacing, exitTurnDir.spurGearFace);
                MechPowerPath[] paths = GetMechPowerExits(exitTurnDir);
                BlockPos exitPos = new BlockPos(Position.dimension);
                foreach (MechPowerPath path in paths)
                {
                    if (!spreadTo(api, network, exitPos.Set(Position).Add(path.OutFacing), path, out missingChunkPos)) return false;
                }
            }
            finally
            {
                forwardingFaces[activeFace.Index] = false;
            }

            return true;
        }

        public override void OnBlockBroken(IPlayer byPlayer = null)
        {
            List<MechanicalNetwork> networks = GetConnectedNetworks();
            MechanicalNetwork ownNetwork = Network;
            base.OnBlockBroken(byPlayer);
            RebuildNetworks(networks, ownNetwork);
        }

        public void RefreshPowerConnections(BlockFacing preferredFace = null)
        {
            if (ExternalSpurFaceCount > 1)
            {
                RebuildNetworks(GetConnectedNetworks());
                return;
            }

            if (Network != null)
            {
                manager?.OnNodeRemoved(this);
                return;
            }

            List<BlockFacing> faces = [];
            if (preferredFace != null)
            {
                faces.AddIfNotPresent(preferredFace);
                faces.AddIfNotPresent(preferredFace.Opposite);
            }
            foreach (BlockFacing face in BlockFacing.ALLFACES) faces.AddIfNotPresent(face);

            foreach (BlockFacing face in faces)
            {
                if (tryConnect(face)) break;
            }
        }

        public override MechPowerPath[] GetMechPowerExits(MechPowerPath entryDir)
        {
            List<MechPowerPath> paths = [];
            BlockFacing entrySide = entryDir.OutFacing.Opposite;
            BlockFacing activeFace = getActiveExternalFace(entryDir);
            if (activeFace == null) return paths.ToArray();

            if (ExternalSpurFaceCount <= 1)
            {
                foreach (BlockFacing face in BlockFacing.ALLFACES)
                {
                    if (face.IsAdjacent(Facing) || face == entrySide) continue;
                    if (!HasThroughShaft && !HasExternalSpurFace(face)) continue;
                    paths.Add(entryDir.PropagatedClone(face, entryDir.invert, propagationDir));
                }
            }
            else if (activeFace != entrySide)
            {
                paths.Add(entryDir.PropagatedClone(activeFace, entryDir.invert, propagationDir));
            }

            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (!face.IsAdjacent(Facing)) continue;
                if (tryGetMeshingToothCount(face, activeFace, out int otherTeeth)) paths.Add(createMeshedPath(face, activeFace, otherTeeth, entryDir));
                else if (getLargeGear(face) is BEBehaviorMPLargeGear3m largeGear) paths.Add(largeGear.GetPinionEntryPath(this, face.Opposite));
            }

            return paths.ToArray();
        }

        BEBehaviorMPLargeGear3m getLargeGear(BlockFacing side)
        {
            BlockPos gearPos = Position.AddCopy(side, pinionDistance);
            if (Api.World.BlockAccessor.GetBlock(gearPos) is not BlockLargeGear3m largeGear || largeGear.GetPinion(Api.World, gearPos, side.Opposite) != this) return null;
            return largeGear.GetBEBehavior<BEBehaviorMPLargeGear3m>(gearPos);
        }

        public static void CollectMeshNetworks(BlockEntity entity, List<MechanicalNetwork> networks)
        {
            BEBehaviorMPBase device = entity.GetBehavior<BEBehaviorMPBase>();
            if (device?.Api == null || device.disconnected || device is BEBehaviorMPAxle axle && axle.SpurGearFaceCount == 0) return;

            var world = device.Api.World;
            var spur = device as BEBehaviorMPSpurGear;
            foreach (BlockFacing side in BlockFacing.ALLFACES)
            {
                int offset = entity.Pos[(int)side.Axis] % GlobalConstants.ChunkSize;
                int distance = side.Negative ? offset + 1 : GlobalConstants.ChunkSize - offset;
                if (distance > pinionDistance) continue;

                if (entity.Block is BlockLargeGear3m largeGear)
                {
                    BEBehaviorMPSpurGear pinion = largeGear.GetPinion(world, entity.Pos, side);
                    if (pinion != null) addMeshNetworks(networks, device.Network, pinion.Network);
                    continue;
                }

                if (spur != null && side.IsAdjacent(spur.Facing) && spur.getLargeGear(side) is BEBehaviorMPLargeGear3m gear)
                {
                    addMeshNetworks(networks, spur.Network, gear.Network);
                    continue;
                }

                if (distance != 1) continue;
                var pos = new FastBlockPos(entity.Pos).Offset(side);
                BEBehaviorMPBase other = world.BlockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPBase>();
                if (other?.Api == null || other.disconnected) continue;

                if (spur != null) spur.collectDiscNetworks(networks, side, other);
                else if (other is BEBehaviorMPSpurGear neighbour) neighbour.collectDiscNetworks(networks, side.Opposite, device);
                else if (device is BEBehaviorMPAxle shaft && shaft.GetAxleMeshingFace(world, other as BEBehaviorMPAxle, side) != null)
                {
                    addMeshNetworks(networks, device.Network, other.Network);
                }
            }
        }

        void collectDiscNetworks(List<MechanicalNetwork> networks, BlockFacing side, BEBehaviorMPBase other)
        {
            if (!side.IsAdjacent(Facing) || !HasCompatibleConnector(other.Block as BlockMPBase)) return;
            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (!tryGetMeshingToothCount(side, face, out _, other.Blockentity)) continue;
                MechanicalNetwork neighbour = other is BEBehaviorMPSpurGear spur ? spur.getDiscNetwork(face) : other.Network;
                addMeshNetworks(networks, getDiscNetwork(face), neighbour);
            }
        }

        MechanicalNetwork getDiscNetwork(BlockFacing face)
        {
            if (ExternalSpurFaceCount <= 1) return Network;
            return Api.World.BlockAccessor.GetBlockEntity(new FastBlockPos(Pos).Offset(face))?.GetBehavior<BEBehaviorMPBase>()?.Network;
        }

        static void addMeshNetworks(List<MechanicalNetwork> networks, MechanicalNetwork first, MechanicalNetwork second)
        {
            if (first == second || first?.fullyLoaded == false || second?.fullyLoaded == false) return;
            if (first != null) networks.Add(first);
            if (second != null) networks.Add(second);
        }

        public void ConnectLargeGear()
        {
            foreach (BlockFacing side in BlockFacing.ALLFACES)
            {
                if (!side.IsAdjacent(Facing) || getLargeGear(side) is not BEBehaviorMPLargeGear3m largeGear) continue;

                MechanicalNetwork gearNetwork = largeGear.Network;
                if (Network != null && (gearNetwork == null || Network.HasPowerProducer && !gearNetwork.HasPowerProducer))
                {
                    largeGear.JoinAndSpreadNetworkToNeighbours(Api, Network, largeGear.GetPinionEntryPath(this, side.Opposite), out _);
                }
                else if (gearNetwork != null && gearNetwork != Network)
                {
                    JoinAndSpreadNetworkToNeighbours(Api, gearNetwork, largeGear.GetPinionPath(this, side.Opposite), out _);
                }
            }
        }

        protected override bool spreadTo(ICoreAPI api, MechanicalNetwork network, BlockPos exitPos, MechPowerPath propagatePath, out Vec3i missingChunkPos)
        {
            if (propagatePath.OutFacing.IsAdjacent(Facing) && getLargeGear(propagatePath.OutFacing) != null)
            {
                exitPos.Add(propagatePath.OutFacing);
            }
            return base.spreadTo(api, network, exitPos, propagatePath, out missingChunkPos);
        }

        BlockFacing getActiveExternalFace(MechPowerPath entryDir)
        {
            if (isExternalSpurFaceSupported(entryDir?.spurGearFace)) return entryDir.spurGearFace;

            BlockFacing entrySide = entryDir?.OutFacing?.Opposite;
            if (isExternalSpurFaceSupported(entrySide)) return entrySide;

            if (entryDir?.FromPos != null)
            {
                BlockFacing side = entryDir.FromPos.FacingFrom(Position);
                if (side.IsAdjacent(Facing))
                {
                    BlockFacing meshingFace = getMeshingFaceOnSide(side);
                    if (meshingFace != null) return meshingFace;
                }
                return null;
            }

            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (isExternalSpurFaceSupported(face)) return face;
            }

            return null;
        }

        BlockFacing getMeshingFaceOnSide(BlockFacing sideFace)
        {
            if (sideFace == null || !sideFace.IsAdjacent(Facing)) return null;

            var neighbourPos = new FastBlockPos(Position).Offset(sideFace);
            IBlockAccessor blockAccessor = Api.World.BlockAccessor;
            BlockEntity neighbourBe = blockAccessor.GetBlockEntity(neighbourPos);
            Block block = neighbourBe?.Block ?? blockAccessor.GetBlock(neighbourPos);
            if (block is BlockSpurGear gear)
            {
                BEBehaviorMPSpurGear other = neighbourBe?.GetBehavior<BEBehaviorMPSpurGear>();
                foreach (BlockFacing gearFace in BlockFacing.ALLFACES)
                {
                    if (!isExternalSpurFaceSupported(gearFace)) continue;
                    if (tryGetOtherSpurToothCount(gear, other, gearFace, out _)) return gearFace;
                }
            }
            else if (block is BlockAxle)
            {
                BEBehaviorMPAxle axle = neighbourBe?.GetBehavior<BEBehaviorMPAxle>();
                foreach (BlockFacing gearFace in BlockFacing.ALLFACES)
                {
                    if (!isExternalSpurFaceSupported(gearFace)) continue;
                    if (axle?.CanHostedGearMesh(gearFace, GetExternalSpurRadius(gearFace), GetExternalSpurToothCount(gearFace)) == true) return gearFace;
                }
            }

            return null;
        }

        bool tryGetMeshingToothCount(BlockFacing sideFace, BlockFacing activeFace, out int toothCount, BlockEntity neighbourBe = null)
        {
            toothCount = 0;
            if (activeFace == null || !HasExternalSpurFace(activeFace)) return false;

            var neighbourPos = new FastBlockPos(Position).Offset(sideFace);
            IBlockAccessor blockAccessor = Api.World.BlockAccessor;
            neighbourBe ??= blockAccessor.GetBlockEntity(neighbourPos);
            Block block = neighbourBe?.Block ?? blockAccessor.GetBlock(neighbourPos);
            if (block is BlockSpurGear gear)
            {
                BEBehaviorMPSpurGear other = neighbourBe?.GetBehavior<BEBehaviorMPSpurGear>();
                return tryGetOtherSpurToothCount(gear, other, activeFace, out toothCount);
            }

            if (block is BlockAxle)
            {
                BEBehaviorMPAxle axle = neighbourBe?.GetBehavior<BEBehaviorMPAxle>();
                if (axle?.CanHostedGearMesh(activeFace, GetExternalSpurRadius(activeFace), GetExternalSpurToothCount(activeFace)) == true)
                {
                    toothCount = axle.GetHostedSpurToothCount(activeFace);
                    return toothCount > 0;
                }
            }

            return false;
        }

        bool tryGetOtherSpurToothCount(BlockSpurGear gear, BEBehaviorMPSpurGear other, BlockFacing activeFace, out int toothCount)
        {
            toothCount = 0;
            if (gear == null || activeFace == null) return false;

            float otherRadius = 0f;
            if (other != null)
            {
                other.TryGetExternalSpur(activeFace, out toothCount, out otherRadius);
            }
            else if (gear.HasGearFacing(activeFace))
            {
                otherRadius = gear.PitchRadius;
                toothCount = gear.ToothCount;
            }

            return BlockSpurGear.CanMesh(GetExternalSpurRadius(activeFace), GetExternalSpurToothCount(activeFace), otherRadius, toothCount);
        }

        MechPowerPath createMeshedPath(BlockFacing outFacing, BlockFacing activeFace, int otherToothCount, MechPowerPath entryDir)
        {
            float ratio = GetExternalSpurToothCount(activeFace) / (float)otherToothCount;
            return new MechPowerPath(outFacing, entryDir.gearingRatio * ratio, null, !entryDir.invert,
                entryDir.AngleTransform, propagationDir.Opposite, activeFace);
        }


        // Paths pulled from a neighbour still need the tooth ratio added during normal spread.
        public override void SetPropagationDirection(MechPowerPath path)
        {
            if (path.FromPos != null)
            {
                BlockFacing face = path.FromPos.FacingFrom(Pos);
                if (face.IsAdjacent(Facing))
                {
                    IBlockAccessor blockAccessor = Api.World.BlockAccessor;
                    BlockEntity neighbourBe = blockAccessor.GetBlockEntity(path.FromPos);
                    Block block = neighbourBe?.Block ?? blockAccessor.GetBlock(path.FromPos);
                    if (block is BlockSpurGear neighGear)
                    {
                        BlockFacing activeFace = getMeshingFaceOnSide(face) ?? getActiveExternalFace(path);
                        BEBehaviorMPSpurGear neighBeh = neighbourBe?.GetBehavior<BEBehaviorMPSpurGear>();
                        if (tryGetOtherSpurToothCount(neighGear, neighBeh, activeFace, out int neighTeeth))
                        {
                            path.gearingRatio *= neighTeeth / (float)GetExternalSpurToothCount(activeFace);
                        }
                    }
                    else if (block is BlockAxle)
                    {
                        BEBehaviorMPAxle axle = neighbourBe?.GetBehavior<BEBehaviorMPAxle>();
                        BlockFacing activeFace = getMeshingFaceOnSide(face) ?? getActiveExternalFace(path);
                        if (activeFace != null)
                        {
                            float ownTeeth = GetExternalSpurToothCount(activeFace);
                            int hostedTeeth = axle?.CanHostedGearMesh(activeFace, GetExternalSpurRadius(activeFace), GetExternalSpurToothCount(activeFace)) == true
                                ? axle.GetHostedSpurToothCount(activeFace)
                                : 0;
                            if (hostedTeeth > 0 && ownTeeth > 0) path.gearingRatio *= hostedTeeth / ownTeeth;
                        }
                    }
                }
            }

            base.SetPropagationDirection(path);
        }

        public override BlockFacing GetPropagatingTurnDir(BlockFacing toFacing)
        {
            if (toFacing != null && toFacing.Axis == Facing.Axis) return propagationDir;
            return propagationDir.Opposite;
        }


        public override float GetResistance()
        {
            return frictionResistance;
        }

        public override float GetFrictionResistance(BlockFacing gearFace = null)
        {
            if (ExternalSpurFaceCount > 1) return HasExternalSpurFace(gearFace) ? frictionResistance : 0;
            if (HasThroughShaft && gearFace == Facing) return frictionResistance;
            return gearFace == null ? frictionResistance : 0;
        }

        public override void AddFrictionWork(float work, BlockFacing gearFace = null)
        {
            if (gearFace == null && HasThroughShaft) addFrictionWork(throughShaftStack, work);
            else addFrictionWork(extraDiscs.GetStack(gearFace) ?? PlacedStack, work);
        }

        public override float GetRotationalInertia()
        {
            BlockAxle shaft = throughShaftStack?.Block as BlockAxle;
            return base.GetRotationalInertia() + (shaft?.RotationalInertia ?? 0f);
        }

        protected override float? getSpeedForDisplay(IPlayer forPlayer)
        {
            ItemStack part = getHeatPartForDisplay(forPlayer);
            return part == null ? base.getSpeedForDisplay(forPlayer) : GetPartSpeed(part);
        }

        BlockFacing getSelectedExternalFace(IPlayer forPlayer)
        {
            return spurBlock?.GetSelectedGearFace(Api.World, Pos, forPlayer?.CurrentBlockSelection?.SelectionBoxIndex ?? -1);
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);

            if (extraDiscs.FromTreeAttributes(tree, worldAccessForResolve)) extraDiscs.AlignTeeth(manager, this);
            throughShaftStack = tree.GetItemstack("throughShaftStack");
            throughShaftStack?.ResolveBlockOrItem(worldAccessForResolve);
            resolveThroughShaftRenderBlock(worldAccessForResolve);
            updateShape(worldAccessForResolve);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);

            extraDiscs.ToTreeAttributes(tree);
            if (!HasThroughShaft) tree.RemoveAttribute("throughShaftStack");
            else tree.SetItemstack("throughShaftStack", throughShaftStack);
        }

        public override void OnLoadCollectibleMappings(IWorldAccessor worldForNewMappings, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, int schematicSeed, bool resolveImports)
        {
            base.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, schematicSeed, resolveImports);
            extraDiscs.OnLoadCollectibleMappings(worldForNewMappings, oldBlockIdMapping, oldItemIdMapping, resolveImports);

            if (throughShaftStack != null)
            {
                if (!throughShaftStack.FixMapping(oldBlockIdMapping, oldItemIdMapping, worldForNewMappings)
                    || throughShaftStack.Block is not BlockAxle)
                {
                    throughShaftStack = null;
                }
                else
                {
                    throughShaftStack.Collectible.OnLoadCollectibleMappings(worldForNewMappings, new DummySlot(throughShaftStack), oldBlockIdMapping, oldItemIdMapping, resolveImports);
                }
            }

            resolveThroughShaftRenderBlock(worldForNewMappings);
            updateShape(worldForNewMappings);
        }

        public override void OnStoreCollectibleMappings(Dictionary<int, AssetLocation> blockIdMapping, Dictionary<int, AssetLocation> itemIdMapping)
        {
            base.OnStoreCollectibleMappings(blockIdMapping, itemIdMapping);
            extraDiscs.OnStoreCollectibleMappings(Api.World, blockIdMapping, itemIdMapping);
            if (HasThroughShaft) throughShaftStack.Collectible.OnStoreCollectibleMappings(Api.World, new DummySlot(throughShaftStack), blockIdMapping, itemIdMapping);
        }

        public void OnTransformed(IWorldAccessor worldAccessor, ITreeAttribute tree, int degreeRotation, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, EnumAxis? flipAxis)
        {
            extraDiscs.OnTransformed(tree, degreeRotation, flipAxis);
        }
    }
}
