using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Vintagestory.GameContent.Mechanics
{
    // Mechanical load n' stress
    // - ✔ Remember real connections during discovery and loops included
    // - ✔ Work out the torque each part actually carries, not just the network total!
    // - ✔ Show it in the entity debug info
    // - ✔ Hosted gears as their own parts
    // - ✔ Load ratings, strain, and popping an overloaded part off as an item
    // - ✔ Warnings before anything breaks: info text, creaking, shaking, splinters
    // - ✔ Frictional heating and component fires
    // - Structural overspeed warnings and failure
    public partial class MechanicalNetwork
    {
        // updateNetwork() keeps a 'stalled' system creeping at 0.000001, so that counts as stopped
        const double stoppedSpeed = 0.0000011;
        const double linkageDerivativeStep = 0.0001;
        const float strainWarningRatio = 0.8f;

        readonly Dictionary<(BEBehaviorMPBase Owner, BlockFacing? GearFace), MechanicalPowerPart> loadParts = [];
        readonly List<(MechanicalPowerPart A, MechanicalPowerPart B)> loadConnections = [];
        readonly Dictionary<(BlockPos Position, BlockFacing? GearFace), float> clientLoads = [];
        readonly Dictionary<BlockPos, float> strainedBlocks = [];
        MechanicalLoadGraph loadGraph = new();
        MechanicalPowerPart? overloadedPart;
        bool loadGraphDirty;
        bool loadSamplesComplete;
        double[] loadInputs = [];
        double[] loadRatios = [];
        double[] loadAccelerations = [];

        public bool LoadsValid { get; private set; }

        public bool TryGetLoad(BEBehaviorMPBase device, BlockFacing? gearFace, out float load)
        {
            if (loadParts.TryGetValue((device, gearFace), out MechanicalPowerPart? part))
            {
                load = part.Load;
                return true;
            }
            return clientLoads.TryGetValue((device.Position, gearFace), out load);
        }

        // Both devices need their geared ratio for this network first
        // Face points from 'from' to 'to', so a hosted gear on that side can take the connection
        public void ConnectLoad(BEBehaviorMPBase? from, BEBehaviorMPBase to, BlockFacing? face = null, BlockFacing? meshFace = null)
        {
            if (from == null || from == to || from.GearedRatio == 0 || to.GearedRatio == 0 || mechanicalPowerMod.Api.Side != EnumAppSide.Server) return;

            connectLoadParts(getLoadPort(from, face, meshFace), getLoadPort(to, face?.Opposite, meshFace));
        }

        public void ClearLoadTopology()
        {
            loadParts.Clear();
            loadConnections.Clear();
            loadGraph = new();
            loadGraphDirty = false;
            LoadsValid = false;
            overloadedPart = null;
        }

        void removeLoadPart(IMechanicalPowerNode node)
        {
            if (node is not BEBehaviorMPBase device || !loadParts.Remove((device, null))) return;

            foreach (BlockFacing face in BlockFacing.ALLFACES) loadParts.Remove((device, face));
            loadConnections.RemoveAll(connection => connection.A.Owner == device || connection.B.Owner == device);
            loadGraphDirty = true;
            LoadsValid = false;
        }

        MechanicalPowerPart getLoadPart(BEBehaviorMPBase device, BlockFacing? gearFace)
        {
            if (loadGraphDirty) rebuildLoadGraph();
            if (loadParts.TryGetValue((device, gearFace), out MechanicalPowerPart? part)) return part;

            part = new(device, gearFace, loadGraph.AddNode());
            loadParts.Add((device, gearFace), part);
            return part;
        }

        MechanicalPowerPart getLoadPort(BEBehaviorMPBase device, BlockFacing? side, BlockFacing? meshFace)
        {
            MechanicalPowerPart part = getLoadPart(device, null);
            BlockFacing? gearFace = side == null ? null : device.GetLoadGearFace(side, meshFace);
            if (gearFace == null) return part;

            MechanicalPowerPart gear = getLoadPart(device, gearFace);
            connectLoadParts(part, gear);
            return gear;
        }

        void connectLoadParts(MechanicalPowerPart a, MechanicalPowerPart b)
        {
            if (loadGraph.Connect(a.Index, b.Index, getCompliance(a, b))) loadConnections.Add((a, b));
        }

        void rebuildLoadGraph()
        {
            loadGraph = new();
            foreach (MechanicalPowerPart part in loadParts.Values) part.Index = loadGraph.AddNode();
            foreach (var (a, b) in loadConnections) loadGraph.Connect(a.Index, b.Index, getCompliance(a, b));
            loadGraphDirty = false;
        }

        // Every connection is equally springy for now and scaled by its gearing
        static double getCompliance(MechanicalPowerPart a, MechanicalPowerPart b)
        {
            double ra = a.Owner.GearedRatio;
            double rb = b.Owner.GearedRatio;
            return 1 / (ra * ra) + 1 / (rb * rb);
        }

        void beginLoadSamples()
        {
            loadSamplesComplete = true;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                part.Torque = 0;
                part.Resistance = 0;
                part.AirResistance = 0;
                part.FrictionResistance = 0;
                part.AppliedFrictionResistance = 0;
                part.Inertia = 0;
            }
        }

        // Reuse the speed update's numbers, calling GetTorque() again would advance rotors twice
        void sampleLoad(IMechanicalPowerNode node, float torque, float resistance, float inertia)
        {
            if (node is not BEBehaviorMPBase device)
            {
                loadSamplesComplete = false;
                return;
            }

            MechanicalPowerPart part = getLoadPart(device, null);
            part.Torque = torque;
            part.Resistance = resistance;
            part.AirResistance = 1 / 1000f;
            part.FrictionResistance = device.GetFrictionResistance();
            part.Inertia = inertia;

            foreach (BlockFacing face in BlockFacing.ALLFACES)
            {
                if (device.GetFrictionResistance(face) <= 0) continue;
                MechanicalPowerPart gear = getLoadPart(device, face);
                gear.Inertia = device.GetRotationalInertia(face);
                part.Inertia -= gear.Inertia;
                connectLoadParts(part, gear);
            }
        }

        float sampleHostedFriction()
        {
            float resistance = 0;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                if (part.GearFace == null) continue;
                part.FrictionResistance = part.Owner.GetFrictionResistance(part.GearFace);
                part.Resistance = part.FrictionResistance;
                resistance += (float)Math.Abs(part.GetRatio(angle)) * part.Resistance;
            }
            return resistance;
        }

        void updateLoads(float shaftSpeed, float dt, BEBehaviorMPBase? contact = null, double? contactAcceleration = null, bool updateStrain = true)
        {
            LoadsValid = false;
            MechanicalPowerPart? contactPart = null;
            if (!Valid || !fullyLoaded || !loadSamplesComplete ||
                (contact != null && !loadParts.TryGetValue((contact, contact.ContactGearFace), out contactPart)))
            {
                clearLoads();
                return;
            }
            if (loadGraphDirty) rebuildLoadGraph();
            if (loadInputs.Length != loadGraph.Count)
            {
                loadInputs = new double[loadGraph.Count];
                loadRatios = new double[loadGraph.Count];
                loadAccelerations = new double[loadGraph.Count];
            }

            double phase = angle;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                if (part.AngleTransform != null && Math.Abs(part.GetRatio(phase)) < 0.00001)
                {
                    // A rocking linkage has no speed at dead centre, so look just past it
                    phase += linkageDerivativeStep;
                    break;
                }
            }

            double torque = 0;
            double capacity = 0;
            double inertia = 0;
            double changingRatioTorque = 0;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                double r = part.GetRatio(phase);
                if (r == 0 || !double.IsFinite(r))
                {
                    clearLoads();
                    return;
                }

                double ratioChange = part.AngleTransform == null ? 0 : (part.GetRatio(phase + linkageDerivativeStep) - part.GetRatio(phase - linkageDerivativeStep)) / (2 * linkageDerivativeStep);
                double acceleration = ratioChange * shaftSpeed * shaftSpeed * 0.5;
                loadRatios[part.Index] = r;
                loadAccelerations[part.Index] = acceleration;
                changingRatioTorque += part.Inertia * r * acceleration;
                torque += r * part.Torque;
                capacity += getResistance(part, r, shaftSpeed);
                inertia += part.Inertia * r * r;
            }

            double direction = Math.Abs(shaftSpeed) <= stoppedSpeed ? Math.Sign(torque) : Math.Sign(shaftSpeed);
            double resistanceScale = getResistanceScale(torque, capacity, inertia, shaftSpeed, dt / torqueUpdateInterval);
            double freeTorque = torque - direction * capacity * resistanceScale - changingRatioTorque;
            double shaftAcceleration = contactAcceleration ?? (inertia > 0 ? freeTorque / inertia : 0);
            double contactReaction = contactPart == null ? 0 : freeTorque - inertia * shaftAcceleration;
            if (contactReaction * direction < 0)
            {
                contactReaction = 0;
                shaftAcceleration = inertia > 0 ? freeTorque / inertia : 0;
            }
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                int i = part.Index;
                double r = loadRatios[i];
                loadInputs[i] = r * part.Torque - direction * getResistance(part, r, shaftSpeed) * resistanceScale - part.Inertia * r * (r * shaftAcceleration + loadAccelerations[i]);
                if (part == contactPart) loadInputs[i] -= contactReaction;
            }

            LoadsValid = loadGraph.Solve(loadInputs);
            if (!LoadsValid)
            {
                clearLoads();
                return;
            }

            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                double reaction = part == contactPart ? Math.Abs(contactReaction / loadRatios[part.Index]) : 0;
                part.Load = (float)Math.Max(loadGraph.GetLoad(part.Index) / Math.Abs(loadRatios[part.Index]), Math.Max(part.Resistance * resistanceScale, reaction));
            }
            if (updateStrain) advanceLoadStrain(dt);
        }

        void advanceLoadStrain(float dt)
        {
            if (!LoadsValid) return;

            float limitScale = mechanicalPowerMod.WearLimitScale;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                part.UpdateStrain(dt, limitScale);
                if (part.Strain >= 1 && part.Strain > (overloadedPart?.Strain ?? 0)) overloadedPart = part;
            }
        }

        // For the client load overlay, where the most loaded part in a block sets its colour
        public void AddLoadRatios(Dictionary<BlockPos, float> ratios)
        {
            float limitScale = mechanicalPowerMod.WearLimitScale;
            if (limitScale == 0) limitScale = 1;   // With failures off, still show load against the plain rating
            IBlockAccessor accessor = mechanicalPowerMod.Api.World.BlockAccessor;
            foreach (var ((pos, gearFace), load) in clientLoads)
            {
                float limit = (accessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPBase>()?.GetMaxTorque(gearFace) ?? 0) * limitScale;
                if (limit > 0) ratios[pos] = Math.Max(ratios.GetValueOrDefault(pos), load / limit);
            }
        }

        public float GetStrainedLoad(BlockPos pos) => strainedBlocks.GetValueOrDefault(pos);

        public void UpdateStrainWarnings()
        {
            strainedBlocks.Clear();
            if (mechanicalPowerMod.WearLimitScale == 0) return;

            AddLoadRatios(strainedBlocks);
            BlockPos? worstPos = null;
            float worstRatio = 0;
            foreach (var (pos, ratio) in strainedBlocks)
            {
                if (ratio < strainWarningRatio)
                {
                    strainedBlocks.Remove(pos);
                }
                else if (ratio > worstRatio)
                {
                    worstPos = pos;
                    worstRatio = ratio;
                }
            }
            if (worstPos == null) return;

            // This is so only the worst stressed part makes noise.
            IWorldAccessor world = mechanicalPowerMod.Api.World;
            if (world.Rand.NextDouble() < worstRatio - strainWarningRatio)
            {
                world.PlaySoundAt(new AssetLocation("sounds/block/woodcreak"), worstPos, 0, null, true, 20);
            }
            if (worstRatio > 1)
            {
                world.SpawnCubeParticles(worstPos, worstPos.ToVec3d().Add(0.5, 0.5, 0.5), 0.3f, 4, 0.5f);
            }
        }

        // Runs after every network has ticked, so the rebuild can't happen inside a network update
        public void BreakOverloadedPart()
        {
            MechanicalPowerPart? part = overloadedPart;
            if (part == null) return;
            overloadedPart = null;

            BEBehaviorMPBase owner = part.Owner;
            IWorldAccessor world = owner.Api.World;
            if (owner.disconnected || world.BlockAccessor.GetBlockEntity(owner.Position) != owner.Blockentity) return;

            world.PlaySoundAt(new AssetLocation("sounds/effect/toolbreak"), owner.Position, 0, null, false, 20, 1f);
            world.Logger.Audit("Mechanical part at {0} broke from overload, {1:G3} torque against a rating of {2:G3}.", owner.Position, part.Load, part.MaxTorque);
            owner.BreakFromOverload(part.GearFace);
        }

        static double getResistance(MechanicalPowerPart part, double r, double shaftSpeed)
        {
            return Math.Abs(r) * (part.Resistance + r * r * shaftSpeed * shaftSpeed * part.AirResistance);
        }

        // Brakes and machines only push back as hard as it takes to hold or slow the train
        static double getResistanceScale(double torque, double capacity, double inertia, double speed, double timeStep)
        {
            if (capacity == 0) return 0;
            if (Math.Abs(speed) <= stoppedSpeed) return Math.Min(1, Math.Abs(torque) / capacity);

            double stoppingTorque = Math.Sign(speed) * torque + inertia * Math.Abs(speed) / timeStep;
            return Math.Clamp(stoppingTorque / capacity, 0, 1);
        }

        void clearLoads()
        {
            LoadsValid = false;
            foreach (MechanicalPowerPart part in loadParts.Values) part.Load = 0;
        }

        MechanicalPartLoad[] getPartLoads()
        {
            if (!LoadsValid) return [];

            MechanicalPartLoad[] loads = new MechanicalPartLoad[loadParts.Count];
            int i = 0;
            foreach (MechanicalPowerPart part in loadParts.Values)
            {
                loads[i++] = new() { Position = part.Owner.Position, GearSlot = part.GearFace == null ? 0 : 1 + part.GearFace.Index, Load = part.Load };
            }
            return loads;
        }

        void setClientLoads(MechanicalPartLoad[]? loads)
        {
            clientLoads.Clear();
            if (loads == null) return;
            foreach (MechanicalPartLoad load in loads)
            {
                BlockFacing? gearFace = load.GearSlot == 0 ? null : BlockFacing.ALLFACES[load.GearSlot - 1];
                clientLoads[(load.Position, gearFace)] = load.Load;
            }
        }
    }
}
