using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class RegionTurbulenceSources
    {
        public Dictionary<BlockPos, float> RadiiByPosition = new Dictionary<BlockPos, float>();
    }

    public class ModSystemWindTurbulence : ModSystem
    {
        Dictionary<long, RegionTurbulenceSources> windmillsByRegion = new();
        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;
        int regionSize;

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            regionSize = api.World.BlockAccessor.RegionSize;
        }

        public void SetTurbulence(BlockPos pos, float radius)
        {
            RegionTurbulenceSources sources = getorCreateSources(pos);
            sources.RadiiByPosition[pos.Copy()] = radius;
        }
        public void RemoveTurbulence(BlockPos pos)
        {
            RegionTurbulenceSources sources = getSources(pos);
            if (sources == null) return;
            sources.RadiiByPosition.Remove(pos);
        }


        /// <summary>
        /// Returns maxvalue if no source found
        /// </summary>
        /// <param name="pos"></param>
        /// <returns></returns>
        public float GetNearestTurbulenceDistance(BlockPos pos)
        {
            float mindistsq = float.MaxValue;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    float distsq = getSourceMinDist(pos, getSources(pos.AddCopy(dx * regionSize, 0, dz * regionSize)));
                    if (distsq < mindistsq) mindistsq = distsq;
                }
            }

            return mindistsq;
        }


        private static float getSourceMinDist(BlockPos pos, RegionTurbulenceSources src)
        {
            if (src == null) return float.MaxValue;
            float minDist = float.MaxValue;

            foreach (var val in src.RadiiByPosition)
            {
                if (val.Key == pos) continue; // Don't check self

                float dist = Math.Max(0, pos.DistanceTo(val.Key) - val.Value);
                if (dist < minDist)
                {
                    minDist = dist;
                }
            }

            return minDist;
        }

        private RegionTurbulenceSources getorCreateSources(BlockPos pos)
        {
            long key = (((long)pos.Z / regionSize) << 31) + (pos.X / regionSize);
            RegionTurbulenceSources sources;
            if (!windmillsByRegion.TryGetValue(key, out sources))
            {
                sources = windmillsByRegion[key] = new RegionTurbulenceSources();
            }

            return sources;
        }

        private RegionTurbulenceSources getSources(BlockPos pos)
        {
            long key = (((long)pos.Z / regionSize) << 31) + (pos.X / regionSize);
            RegionTurbulenceSources sources;
            if (!windmillsByRegion.TryGetValue(key, out sources))
            {
                return null;
            }
            return sources;
        }

    }

    public class BEBehaviorWindmillRotor : BEBehaviorMPRotor
    {
        protected WeatherSystemBase weatherSystem;
        protected double windSpeed;
        protected int sailLength = 0;
        public int SailLength => sailLength;

        private AssetLocation sound;
        protected override AssetLocation Sound => sound;
        protected override float GetSoundVolume() => (0.5f + 0.5f * (float)windSpeed * (turbulenceExposed ? 0.5f : 1f)) * sailLength / 3f;
        protected override float Resistance => 0.003f;
        protected override double AccelerationFactor => 0.05d;
        protected override float TargetSpeed => (float)Math.Min(0.6f, windSpeed);
        protected override float TorqueFactor => sailLength / 4f * powerMul * (turbulenceExposed ? 0.5f : 1f);    // Should stay at /4f (5 sails are supposed to have "125% power output")

        protected bool turbulenceExposed;

        protected virtual float SelfTurbulenceRadius => sailLength * 1.5f;

        protected float powerMul = 1f;

        public override bool RequiresNetworkTick => true;

        public BEBehaviorWindmillRotor(BlockEntity blockentity) : base(blockentity) { }

        public override void Initialize(ICoreAPI api, JsonObject properties)
        {
            base.Initialize(api, properties);

            loadRotor();
            powerMul = properties["powerMul"].AsFloat(1);
            this.sound = new AssetLocation("sounds/effect/swoosh");
            weatherSystem = Api.ModLoader.GetModSystem<WeatherSystemBase>();
            Blockentity.RegisterGameTickListener(CheckWindSpeed, 1000);

            if (api.Side == EnumAppSide.Server)
            {
                api.ModLoader.GetModSystem<ModSystemWindTurbulence>().SetTurbulence(Pos, SelfTurbulenceRadius);
                if (SailLength > 0) turbulenceExposed = api.ModLoader.GetModSystem<ModSystemWindTurbulence>().GetNearestTurbulenceDistance(Pos) < SelfTurbulenceRadius;
            }
        }

        protected void CheckWindSpeed(float dt)
        {
            windSpeed = weatherSystem.WeatherDataSlowAccess.GetWindSpeed(Blockentity.Pos.ToVec3d());
            if (Api.World.BlockAccessor.GetLightLevel(Blockentity.Pos, EnumLightLevelType.OnlySunLight) < 5 && Api.World.Config.GetString("undergroundWindmills", "false") != "true") windSpeed = 0;


            if (Api.Side == EnumAppSide.Server && sailLength > 0 && Api.World.Rand.NextDouble() < 0.1)
            {
                bool prevTurb = turbulenceExposed;
                var dist = Api.ModLoader.GetModSystem<ModSystemWindTurbulence>().GetNearestTurbulenceDistance(Pos);
                turbulenceExposed = dist < SelfTurbulenceRadius;
                if (prevTurb != turbulenceExposed) Blockentity.MarkDirty(true);
            }
        }

        public override void OnBlockBroken(IPlayer byPlayer = null)
        {
            var sailStack = SailStack;
            if (sailStack != null)
            {
                Api.World.Logger.Audit("{0} Got {1}x{2} dropped from breaking the rotor at {3}.",
                    byPlayer?.PlayerName,
                    sailStack.StackSize * sailLength,
                    sailStack.Collectible.Code,
                    Pos
                );
                while (sailLength-- > 0)
                {
                    Api.World.SpawnItemEntity(sailStack, Blockentity.Pos);
                }
            }

            base.OnBlockBroken(byPlayer);
        }

        public ItemStack SailStack
        {
            get
            {
                var jstack = Block.Attributes?["sailStack"].AsObject<JsonItemStack>();
                if (jstack == null) return null;

                var mechBlock = Block as BlockMPBase;
                if (mechBlock?.UsesMaterialAttributes == true)
                {
                    foreach ((string material, string value) in mechBlock.MaterialProperties.GetMaterialValues(PlacedStack) ?? [])
                    {
                        jstack.FillPlaceHolder(material, value);
                    }
                }

                jstack.Resolve(Api.World, Block.Code + " sail stack");
                return jstack.ResolvedItemstack;
            }
        }

        public bool OnInteract(IPlayer byPlayer)
        {
            if (sailLength >= ((BlockWindmillRotor)Block).MaxSailLength) return false;

            ItemSlot slot = byPlayer.InventoryManager.ActiveHotbarSlot;
            if (slot.Empty) return false;

            var sailStack = SailStack;

            if (sailStack != null)
            {
                if (slot.Itemstack.Class != sailStack.Class || slot.Itemstack.Id != sailStack.Id)
                {
                    (Api as ICoreClientAPI)?.TriggerIngameError(this, "notsailitem", Lang.Get("ingameerror-windmillroter-notsailitem"));
                    return false;
                }

                if (!slot.Itemstack.Attributes.Equals(Api.World, sailStack.Attributes, GlobalConstants.IgnoredStackAttributes))
                {
                    (Api as ICoreClientAPI)?.TriggerIngameError(this, "wrongsailmaterial", Lang.Get("ingameerror-windmillroter-wrongsailmaterial"));
                    return false;
                }

                if (slot.StackSize < 4)
                {
                    (Api as ICoreClientAPI)?.TriggerIngameError(this, "notenoughsails", Lang.Get("ingameerror-windmillroter-notenoughsails"));
                    return false;
                }
            }

            MechanicalRotor extended = ((BlockWindmillRotor)Block).CreateRotor(Api, Position, sailLength + 1);
            if (!extended.CanFit(Api.World, UnwrappedAngleRad, collider.Id))
            {
                (Api as ICoreClientAPI)?.TriggerIngameError(this, "notenoughspace", Lang.Get("ingameerror-windmillroter-obstructed"));
                return false;
            }

            if (sailStack != null && byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(sailStack.StackSize);
                slot.MarkDirty();
            }
            Api.World.Logger.Audit("{0} Put {1}x{2} onto rotor at {3}.",
                byPlayer.PlayerName,
                sailStack?.StackSize ?? 0,
                sailStack?.Collectible.Code ?? string.Empty,
                Pos
            );

            sailLength++;
            refreshRotor(extended);
            updateShape(Api.World);

            if (Api.Side == EnumAppSide.Server)
            {
                Api.ModLoader.GetModSystem<ModSystemWindTurbulence>().SetTurbulence(Pos, SelfTurbulenceRadius);
            }

            Blockentity.MarkDirty(true);
            return true;
        }

        void loadRotor()
        {
            refreshRotor(rotor ?? ((BlockWindmillRotor)Block).CreateRotor(Api, Position, sailLength));
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            int previousLength = sailLength;
            sailLength = tree.GetInt("sailLength");
            if (previousLength != sailLength) rotor = null;
            turbulenceExposed = tree.GetBool("turbulenceExposed");

            base.FromTreeAttributes(tree, worldAccessForResolve);
            if (Api != null) loadRotor();
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            tree.SetInt("sailLength", sailLength);
            tree.SetBool("turbulenceExposed", turbulenceExposed);
            base.ToTreeAttributes(tree);
        }

        public override void OnBlockRemoved()
        {
            base.OnBlockRemoved();
            if (Api.Side == EnumAppSide.Server)
            {
                Api.ModLoader.GetModSystem<ModSystemWindTurbulence>().RemoveTurbulence(Pos);
            }
        }

        public override void OnBlockUnloaded()
        {
            base.OnBlockUnloaded();
            if (Api.Side == EnumAppSide.Server)
            {
                Api.ModLoader.GetModSystem<ModSystemWindTurbulence>().RemoveTurbulence(Pos);
            }
        }

        protected override void updateShape(IWorldAccessor worldForResolve)
        {
            if (worldForResolve.Side != EnumAppSide.Client || Block == null)
            {
                return;
            }

            Shape = ((BlockWindmillRotor)Block).GetRotorShape(sailLength);
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder sb)
        {
            sb.AppendLine(string.Format(Lang.Get("Wind speed: {0}%", (int)(100*windSpeed))));
            sb.AppendLine(Lang.Get("Sails power output: {0} kN", (int)(sailLength / 5f * 100f * powerMul * (turbulenceExposed ? 0.5f : 1f))));

            if (turbulenceExposed) sb.AppendLine("Exposed to turbulence from nearby windmill, power output reduced by 50%.");

            base.GetBlockInfo(forPlayer, sb);
        }
    }
}
