using System;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Vintagestory.GameContent
{
    public class ModSystemNightVision : ModSystem, IRenderer
    {
        public double RenderOrder => 0;

        public int RenderRange => 1;

        private ICoreClientAPI? capi;
        private ICoreServerAPI? sapi;
        private EntityBehaviorPlayerInventory? bh;
        private double lastCheckTotalHours;

        public override bool ShouldLoad(EnumAppSide forSide) => true;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.RegisterRenderer(this, EnumRenderStage.Before, "nightvision");
            api.Event.LevelFinalize += Event_LevelFinalize;
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            base.StartServerSide(api);
            sapi = api;
            api.Event.RegisterGameTickListener(onTickServer1s, 1000, 200);
        }

        private void onTickServer1s(float dt)
        {
            if (sapi == null) return;

            double totalHours = sapi.World.Calendar.TotalHours;
            double hoursPassed = totalHours - lastCheckTotalHours;

            if (hoursPassed > 0.05)
            {
                foreach (var plr in sapi.World.AllOnlinePlayers)
                {
                    var inv = plr.InventoryManager.GetOwnInventory(GlobalConstants.characterInvClassName);
                    if (inv == null) continue;

                    var headArmorSlot = inv[(int)EnumCharacterDressType.ArmorHead];
                    INightVisionDevice? invd = headArmorSlot?.Itemstack?.Collectible.GetCollectibleInterface<INightVisionDevice>();
                    if (headArmorSlot != null && invd != null && invd.IsOn(headArmorSlot, plr.Entity))
                    {
                        invd.AddFuelHours(headArmorSlot, plr.Entity, -hoursPassed);
                        headArmorSlot.MarkDirty();
                    }
                }

                lastCheckTotalHours = totalHours;
            }
        }

        private void Event_LevelFinalize()
        {
            bh = capi?.World.Player.Entity.GetBehavior<EntityBehaviorPlayerInventory>();
        }

        public void OnRenderFrame(float deltaTime, EnumRenderStage stage)
        {
            if (bh?.Inventory == null || capi == null) return;

            var headSlot = bh.Inventory[(int)EnumCharacterDressType.ArmorHead];
            var stack = headSlot?.Itemstack;
            var itemnvd = stack?.Collectible.GetCollectibleInterface<INightVisionDevice>();

            if (headSlot != null && itemnvd != null && itemnvd.IsOn(headSlot, capi.World.Player.Entity))
            {
                var fuelLeft = itemnvd == null ? 0 : itemnvd.GetFuelHours(headSlot, capi.World.Player.Entity);
                capi.Render.ShaderUniforms.NightVisionStrength = (float)GameMath.Clamp(fuelLeft * 20, 0, 0.8);
            }
            else
            {
                capi.Render.ShaderUniforms.NightVisionStrength = 0;
            }
        }

    }

    public interface INightVisionDevice
    {
        double GetFuelHours(ItemSlot slot, EntityAgent? wearer);

        void AddFuelHours(ItemSlot slot, EntityAgent? wearer, double fuelHours);

        bool IsOn(ItemSlot slot, EntityAgent? wearer);
    }

    public class ItemNightvisiondevice : Item, INightVisionDevice
    {
        protected float fuelHoursCapacity = 24;

        public virtual double GetFuelHours(ItemSlot slot, EntityAgent? wearer)
        {
            if (slot.Itemstack?.Attributes == null) return 0;

            return Math.Max(0, slot.Itemstack.Attributes.GetDecimal("fuelHours"));
        }

        public virtual void SetFuelHours(ItemSlot slot, EntityAgent? wearer, double fuelHours)
        {
            slot.Itemstack?.Attributes?.SetDouble("fuelHours", fuelHours);
        }

        public virtual bool IsOn(ItemSlot slot, EntityAgent? wearer)
        {
            if (slot.Itemstack == null) return false;

            return slot.Itemstack.ItemAttributes?["turnedOn"].AsBool(true) ?? true;
        }

        public virtual void AddFuelHours(ItemSlot slot, EntityAgent? wearer, double fuelHours)
        {
            slot.Itemstack?.Attributes?.SetDouble("fuelHours", Math.Max(0, fuelHours + GetFuelHours(slot, wearer)));
        }

        public virtual float GetStackFuel(ItemStack stack)
        {
            return stack.ItemAttributes?["nightVisionFuelHours"].AsFloat(0) ?? 0;
        }

        public override int GetMergableQuantity(ItemStack sinkStack, ItemStack sourceStack, EnumMergePriority priority)
        {
            if (priority == EnumMergePriority.DirectMerge)
            {
                float fuel = GetStackFuel(sourceStack);
                if (fuel == 0) return base.GetMergableQuantity(sinkStack, sourceStack, priority);
                return 1;
            }

            return base.GetMergableQuantity(sinkStack, sourceStack, priority);
        }

        public override void TryMergeStacks(ItemStackMergeOperation op)
        {
            if (op.CurrentPriority == EnumMergePriority.DirectMerge && op.SourceSlot.Itemstack != null)
            {
                float fuel = GetStackFuel(op.SourceSlot.Itemstack);
                double fuelHoursLeft = GetFuelHours(op.SinkSlot, op.ActingPlayer?.Entity);
                if (fuel > 0 && fuelHoursLeft + fuel/2 < fuelHoursCapacity && op.SinkSlot.Itemstack != null)
                {
                    SetFuelHours(op.SinkSlot, op.ActingPlayer?.Entity, fuel + fuelHoursLeft);
                    op.MovedQuantity = 1;
                    op.SourceSlot.TakeOut(1);
                    op.SinkSlot.MarkDirty();
                    return;
                }

                if (api.Side == EnumAppSide.Client)
                {
                    (api as ICoreClientAPI)?.TriggerIngameError(this, "maskfull", Lang.Get("ingameerror-mask-full"));
                }
            }
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);

            if (world is not IClientWorldAccessor clientWorld) return;

            double fuelLeft = GetFuelHours(inSlot, clientWorld.Player.Entity);
            dsc.AppendLine(Lang.Get("Has fuel for {0:0.#} hours", fuelLeft));
            if (fuelLeft <= 0)
            {
                dsc.AppendLine(Lang.Get("Add temporal gear to refuel"));
            }
        }
    }
}
