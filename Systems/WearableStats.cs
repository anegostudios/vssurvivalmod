using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

using static Vintagestory.API.Common.EntityAgent;

namespace Vintagestory.GameContent
{
    public class ModSystemWearableStats : ModSystem
    {
        public bool SendDetailedDamageLog { get; set; } = false;

        private ICoreAPI? api;
        private ICoreClientAPI? capi;

        private Dictionary<int, EnumCharacterDressType[]> clothingDamageTargetsByAttackTacket = new()
        {
            { 0, new EnumCharacterDressType[] { EnumCharacterDressType.Head, EnumCharacterDressType.Face, EnumCharacterDressType.Neck } },
            { 1, new EnumCharacterDressType[] { EnumCharacterDressType.UpperBody, EnumCharacterDressType.UpperBodyOver, EnumCharacterDressType.Shoulder, EnumCharacterDressType.Arm, EnumCharacterDressType.Hand } },
            { 2, new EnumCharacterDressType[] { EnumCharacterDressType.LowerBody, EnumCharacterDressType.Foot } }
        };

        public HashSet<EnumDamageType> DamageTypesBlockedByArmor { get; set; } = [
            EnumDamageType.BluntAttack,
            EnumDamageType.PiercingAttack,
            EnumDamageType.SlashingAttack,
            EnumDamageType.Tearing
        ];

        public override bool ShouldLoad(EnumAppSide forSide)
        {
            return true;
        }

        public override void Start(ICoreAPI api)
        {
            this.api = api;

            TextCommandResult handleCommand(TextCommandCallingArgs args)
            {
                SendDetailedDamageLog = !SendDetailedDamageLog;
                return TextCommandResult.Success(SendDetailedDamageLog ? "detailed damage log ON" : "detailed damage log OFF");
            }

            api.ChatCommands.GetOrCreate("debug")
                .BeginSubCommand("detaileddamagelog")
                    .WithAlias("ddl")
                    .WithDescription("Switch detailed damage log")
                    .HandleWith(handleCommand)
                .EndSubCommand();
        }

        public override void AssetsFinalize(ICoreAPI api)
        {
            ProtectionModifiers.LoadDamageReductionTable(api);
        }


        public override void StartClientSide(ICoreClientAPI api)
        {
            base.StartClientSide(api);

            api.Event.LevelFinalize += Event_LevelFinalize;


            capi = api;
        }

        private void Event_LevelFinalize()
        {
            if (capi == null) return;
            capi.World.Player.Entity.OnFootStep += () => onFootStep(capi.World.Player.Entity);
            capi.World.Player.Entity.OnImpact += (motionY) => onFallToGround(capi.World.Player.Entity, motionY);
            var bh = capi.World.Player.Entity.GetBehavior<EntityBehaviorHealth>();
            if (bh != null) bh.onDamaged += (dmg, dmgSource) => handleDamaged(capi.World.Player, dmg, dmgSource);
            capi.Logger.VerboseDebug("Done wearable stats");
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);

            api.Event.PlayerJoin += Event_PlayerJoin;
        }

        private void Event_PlayerJoin(IServerPlayer byPlayer)
        {
            IInventory? inv = byPlayer.InventoryManager?.GetOwnInventory(GlobalConstants.characterInvClassName);
            if (inv == null)
            {
                api?.Logger.Warning($"Failed to get '{GlobalConstants.characterInvClassName}' inventory from '{byPlayer.PlayerName}' player to setup stats updates");
                return;
            }

            inv.SlotModified += (slotid) => updateWearableStats(inv, byPlayer);

            var bh = byPlayer.Entity.GetBehavior<EntityBehaviorHealth>();
            if (bh != null)
            {
                bh.onDamaged += (dmg, dmgSource) => handleDamaged(byPlayer, dmg, dmgSource);
            }

            byPlayer.Entity.OnFootStep += () => onFootStep(byPlayer.Entity);
            byPlayer.Entity.OnImpact += (motionY) => onFallToGround(byPlayer.Entity, motionY);

            updateWearableStats(inv, byPlayer);
        }


        private void onFallToGround(EntityPlayer entity, double motionY)
        {
            if (Math.Abs(motionY) > 0.1)
            {
                onFootStep(entity);
            }
        }


        private void onFootStep(EntityPlayer entity)
        {
            var inv = entity.GetBehavior<EntityBehaviorPlayerInventory>()?.Inventory;
            if (inv == null || api == null) return;

            foreach (var slot in inv)
            {
                if (slot.Empty || slot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>() is not IWearableStatsSupplier wearableStats) continue;

                AssetLocation[] soundlocs = wearableStats.GetFootStepSounds(slot);
                if (soundlocs == null || soundlocs.Length == 0) continue;

                AssetLocation loc = soundlocs[api.World.Rand.Next(soundlocs.Length)];

                float pitch = (float)api.World.Rand.NextDouble() * 0.5f + 0.7f;
                float volume = entity.Player.Entity.Controls.Sneak ? 0.5f : 1f + (float)api.World.Rand.NextDouble() * 0.3f + 0.7f;
                api.World.PlaySoundAt(loc, entity, api.Side == EnumAppSide.Server ? entity.Player : null, pitch, 16f, volume);
            }
        }

        private AssetLocation ripSound = new("sounds/effect/clothrip");

        private float handleDamaged(IPlayer player, float damage, DamageSource dmgSource)
        {
            EnumDamageType type = dmgSource.Type;

            // Does not protect against non-attack damages
            if (!DamageTypesBlockedByArmor.Contains(type)) return damage;
            if (dmgSource.Source == EnumDamageSource.Internal || dmgSource.Source == EnumDamageSource.Suicide) return damage;

            // Reduce damage if player holds a shield
            damage = applyShieldProtection(player, damage, dmgSource);

            if (damage <= 0) return 0;
            // The code below only the server needs to execute
            if (api == null || api.Side == EnumAppSide.Client) return damage;

            ItemSlot? armorSlot;
            IInventory? inv = player.InventoryManager.GetOwnInventory(GlobalConstants.characterInvClassName);
            if (inv == null)
            {
                api?.Logger.Warning($"Failed to get '{GlobalConstants.characterInvClassName}' inventory from '{player.PlayerName}' when handeling received damage");
                return damage;
            }

            double rnd = api.World.Rand.NextDouble();

            int attackTarget;

            if ((rnd -= 0.2) < 0)
            {
                // Head
                armorSlot = inv[12];
                attackTarget = 0;
            }
            else if ((rnd -= 0.5) < 0)
            {
                // Body
                armorSlot = inv[13];
                attackTarget = 1;
            }
            else
            {
                // Legs
                armorSlot = inv[14];
                attackTarget = 2;
            }

            if (armorSlot == null)
            {
                api?.Logger.Warning($"Failed to get armor slot from '{GlobalConstants.characterInvClassName}' inventory for '{player.PlayerName}' when handeling received damage");
                return damage;
            }

            // Apply full damage if no armor is in this slot
            if (armorSlot.Empty
                || !(armorSlot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>() is IWearableStatsSupplier wearableStats && wearableStats.IsArmorType(armorSlot))
                || armorSlot.Itemstack.Collectible.GetRemainingDurability(armorSlot.Itemstack) <= 0)
            {
                EnumCharacterDressType[] dressTargets = clothingDamageTargetsByAttackTacket[attackTarget];
                EnumCharacterDressType target = dressTargets[api.World.Rand.Next(dressTargets.Length)];

                ItemSlot? targetslot = inv[(int)target];
                if (targetslot != null && !targetslot.Empty)
                {
                    // Wolf: 10 hp damage = 10% condition loss
                    // Ram: 10 hp damage = 2.5% condition loss
                    // Bronze locust: 10 hp damage = 5% condition loss
                    float mul = 0.25f;
                    if (type == EnumDamageType.SlashingAttack) mul = 1f;
                    if (type == EnumDamageType.PiercingAttack) mul = 0.5f;

                    float diff = -damage / 100 * mul;

                    if (Math.Abs(diff) > 0.05)
                    {
                        api.World.PlaySoundAt(ripSound, player.Entity);
                    }

                    targetslot.Itemstack.Collectible.GetCollectibleInterface<IWearable>()?.ChangeCondition(targetslot, diff);
                }

                return damage;
            }


            IProtectionModifiers? protMods;
            string hitToken = "";

            ICustomArmor? combinedArmor = armorSlot.Itemstack.Collectible.GetCollectibleInterface<ICustomArmor>();
            if (combinedArmor != null)
            {
                protMods = combinedArmor.GetProtectionModifiers(armorSlot, out hitToken);

                if (SendDetailedDamageLog)
                {
                    Entity? source = dmgSource.CauseEntity ?? dmgSource.SourceEntity;
                    string sourceEntry = source == null ? "" : $"'{source.GetName()}' deal ";

                    string damageLogEntry = $"{sourceEntry}{damage} ({dmgSource.DamageTier}t {dmgSource.Type}) at slot '{(EnumCharacterDressType)inv.GetSlotId(armorSlot)}' at bit '{hitToken}'";

                    (player as IServerPlayer)?.SendMessage(GlobalConstants.DamageLogChatGroup, damageLogEntry, EnumChatType.Notification);
                }
            }
            else
            {
                protMods = armorSlot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>()?.GetProtectionModifiers(armorSlot);
            }

            if (protMods == null) return damage;

            protMods.Apply(ref damage, out int durabilityLossInt, player.Entity, dmgSource);

            if (combinedArmor != null)
            {
                combinedArmor.DamageArmor(api.World, player.Entity, armorSlot, durabilityLossInt, hitToken);
            }
            else
            {
                armorSlot.Itemstack.Collectible.DamageItem(api.World, player.Entity, armorSlot, durabilityLossInt);
            }
            

            if (armorSlot.Empty)
            {
                api.World.PlaySoundAt(new AssetLocation("sounds/effect/toolbreak"), player);
            }

            return damage;
        }


        private float applyShieldProtection(IPlayer player, float damage, DamageSource dmgSource)
        {
            if (api == null) return damage;



            double horizontalAngleProtectionRange = 120 / 2 * GameMath.DEG2RAD;
            float unabsorbedDamage = damage;

            ItemSlot[] shieldSlots = [player.Entity.LeftHandItemSlot, player.Entity.RightHandItemSlot];

            for (int i = 0; i < shieldSlots.Length; i++)
            {
                var shieldSlot = shieldSlots[i];
                var attr = shieldSlot.Itemstack?.ItemAttributes?["shield"];
                if (attr == null || !attr.Exists || shieldSlot == null) continue;

                bool projectile = dmgSource.SourceEntity?.Properties.Attributes?["isProjectile"].AsBool(false) ?? false;
                string usetype = player.Entity.Controls.Sneak && player.Entity.Attributes.GetInt("aiming") != 1 ? "active" : "passive";

                float flatdmgabsorb = 0;
                float chance = 0;
                if (projectile && attr["protectionChance"][usetype + "-projectile"].Exists)
                {
                    chance = attr["protectionChance"][usetype + "-projectile"].AsFloat(0);
                    flatdmgabsorb = attr["projectileDamageAbsorption"].AsFloat(2);
                } else
                {
                    chance = attr["protectionChance"][usetype].AsFloat(0);
                    flatdmgabsorb = attr["damageAbsorption"].AsFloat(2);
                }

                if (!dmgSource.GetAttackAngle(player.Entity.Pos.XYZ, out var attackYaw, out var attackPitch))
                {
                    break;
                }

                bool verticalAttack = Math.Abs(attackPitch) > 65 * GameMath.DEG2RAD;
                double playerYaw = player.Entity.Pos.Yaw;
                double playerPitch = GameMath.PI - player.Entity.Pos.Pitch;

                if (projectile && dmgSource.SourceEntity != null)
                {
                    var dx = dmgSource.SourceEntity.Pos.Motion.X;
                    var dy = dmgSource.SourceEntity.Pos.Motion.Y;
                    var dz = dmgSource.SourceEntity.Pos.Motion.Z;
                    verticalAttack = Math.Sqrt(dx * dx + dz * dz) * 1.2f < Math.Abs(dy);
                }

                bool inProtectionRange;
                if (verticalAttack)
                {
                    inProtectionRange = Math.Abs(GameMath.AngleRadDistance((float)playerPitch, (float)attackPitch)) < 30 * GameMath.DEG2RAD;
                } else
                {
                    inProtectionRange = Math.Abs(GameMath.AngleRadDistance((float)playerYaw, (float)attackYaw)) < horizontalAngleProtectionRange;
                }

                if (inProtectionRange)
                {
                    float totaldmgabsorb = 0;
                    var rndval = api.World.Rand.NextDouble();

                    if (rndval < chance)
                    {
                        totaldmgabsorb += flatdmgabsorb;
                    }

                    (player as IServerPlayer)?.SendMessage(GlobalConstants.DamageLogChatGroup, Lang.Get("absorbed-damageamount-of-total-damageamount-blocked-by-shield-in-mode", Math.Min(totaldmgabsorb, damage), damage, usetype), EnumChatType.Notification);
                    damage = Math.Max(0, damage - totaldmgabsorb);

                    string key = "blockSound" + ((unabsorbedDamage > 6) ? "Heavy" : "Light");
                    var loc = shieldSlot.Itemstack?.ItemAttributes["shield"][key].AsString("held/shieldblock-wood-light");
                    var sloc = AssetLocation.Create(loc, shieldSlot.Itemstack?.Collectible?.Code.Domain).WithPathPrefixOnce("sounds/").WithPathAppendixOnce(".ogg");
                    api.World.PlaySoundAt(sloc, player, null);

                    if (rndval < chance)
                    {
                        (api as ICoreServerAPI)?.Network.BroadcastEntityPacket(player.Entity.EntityId, (int)EntityServerPacketId.PlayPlayerAnim, SerializerUtil.Serialize("shieldBlock" + ((i == 0) ? "L" : "R")));
                    }


                    if (api.Side == EnumAppSide.Server)
                    {
                        shieldSlot.Itemstack?.Collectible.DamageItem(api.World, dmgSource.SourceEntity ?? player.Entity, shieldSlot, 1);
                        shieldSlot.MarkDirty();
                    }
                }
            }

            return damage;
        }

        private void updateWearableStats(IInventory inv, IServerPlayer player)
        {
            StatModifiers allmod = new StatModifiers();

            float walkSpeedmul = player.Entity.Stats.GetBlended("armorWalkSpeedAffectedness");

            foreach (var slot in inv)
            {
                if (slot.Empty || slot.Itemstack.Collectible.GetCollectibleInterface<IWearableStatsSupplier>() is not IWearableStatsSupplier wearableStats) continue;
                StatModifiers statmod = wearableStats.GetStatModifiers(slot);
                if (statmod == null) continue;

                // No positive effects when broken
                bool broken = slot.Itemstack.Collectible.GetRemainingDurability(slot.Itemstack) == 0;

                allmod.AddFrom(statmod, broken, walkSpeedDebufMultiplier: walkSpeedmul);
            }

            EntityPlayer entity = player.Entity;

            allmod.Apply(entity.Stats, "wearablemod");

            entity.walkSpeed = entity.Stats.GetBlended("walkspeed");

            entity.WatchedAttributes.SetBool("canEat", allmod.canEat);
        }

    }
}
