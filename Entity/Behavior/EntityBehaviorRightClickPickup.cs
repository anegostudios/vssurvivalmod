using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent
{
    public class EntityBehaviorRightClickPickup : EntityBehavior
    {
        public EntityBehaviorRightClickPickup(Entity entity) : base(entity)
        {
        }



        protected ItemStack? collectedStack { get; set; }

        protected bool requireSneaking { get; set; }

        

        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);

            JsonItemStack? collectedStackJson = attributes["collectedStack"].AsObject<JsonItemStack>();
            collectedStackJson?.Resolve(entity.World, "right click pickup collected stack for " + entity.Code, true);
            collectedStack = collectedStackJson?.ResolvedItemstack;

            requireSneaking = attributes.IsTrue("requireSneaking");
        }

        public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode, ref EnumHandling handled)
        {
            if (mode == EnumInteractMode.Interact)
            {
                handled = EnumHandling.Handled;

                if (byEntity.World.Side == EnumAppSide.Server)
                {
                    if (requireSneaking && !byEntity.Controls.ShiftKey)
                    {
                        handled = EnumHandling.PassThrough;
                        return;
                    }

                    if (!CanPickUp(byEntity))
                    {
                        handled = EnumHandling.PassThrough;
                        return;
                    }

                    byEntity.World.PlaySoundAt(HeldSounds.InvPlaceDefault, byEntity);

                    if (!byEntity.TryGiveItemStack(collectedStack))
                    {
                        byEntity.World.SpawnItemEntity(collectedStack, entity.Pos.XYZ);
                    }

                    entity.Die(EnumDespawnReason.PickedUp);
                }

                return;
            }

            base.OnInteract(byEntity, itemslot, hitPosition, mode, ref handled);
        }

        public override WorldInteraction[] GetInteractionHelp(IClientWorldAccessor world, EntitySelection es, IClientPlayer player, ref EnumHandling handled)
        {
            if (player.Entity != null && !CanPickUp(player.Entity))
            {
                return [];
            }

            string cacheKey = requireSneaking ? "rightClickPickupEntityInteractionsShift" : "rightClickPickupEntityInteractions";
            WorldInteraction[] interactions = ObjectCacheUtil.GetOrCreate(world.Api, cacheKey, () =>
            {
                return new WorldInteraction[] {
                    new()
                    {
                        ActionLangCode = "blockhelp-behavior-rightclickpickup",
                        MouseButton = EnumMouseButton.Right,
                        HotKeyCode = requireSneaking ? "shift" : null,
                        RequireFreeHand = true
                    }
                };
            });

            handled = EnumHandling.Handled;
            return interactions;
        }

        public override string PropertyName() => "rightclickpickup";

        public virtual bool CanPickUp(EntityAgent byEntity)
        {
            EntityBehaviorAttachable? behaviorAttachable = entity.GetBehavior<EntityBehaviorAttachable>();
            if (behaviorAttachable != null && (behaviorAttachable?.Inventory.Empty == false || !byEntity.RightHandItemSlot.Empty))
            {
                return false;
            }

            ILayeredContainer? container = entity.GetInterface<ILayeredContainer>();
            if (container != null && (container?.Inventory.Empty == false || !byEntity.RightHandItemSlot.Empty))
            {
                return false;
            }

            return true;
        }
    }
}
