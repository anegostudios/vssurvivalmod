using System.Collections.Generic;
using Vintagestory.API.Common;

namespace Vintagestory.GameContent;

public class CollectibleBehaviorArmorUnlockTool : CollectibleBehaviorArmorTool, IArmorUnlockTool
{
    public CollectibleBehaviorArmorUnlockTool(CollectibleObject collObj) : base(collObj)
    {
    }

    public virtual bool CanUnlock(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        return Supported(toolSlot, bitsSlots, byEntity, craftingStand);
    }

    public virtual void OnUnlocked(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        OnUsed(toolSlot, bitsSlots, byEntity, craftingStand);
    }
}
