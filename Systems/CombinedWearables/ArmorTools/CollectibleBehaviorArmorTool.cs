using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent;

/// <summary>
/// Base class for armor crafting tools that implements common functionality of checking if bits are supported, and spending durability on use
/// </summary>
public class CollectibleBehaviorArmorTool : CollectibleBehavior
{
    public CollectibleBehaviorArmorTool(CollectibleObject collObj) : base(collObj)
    {
    }

    public TagSet? SupportedArmorBitsByTags { get; set; }

    public AssetLocation? SupportedArmorBitsByWildcard { get; set; }

    public int LoseDurabilityOnCombined { get; set; } = 0;

    public int LoseDurabilityOnCombinedPerBit { get; set; } = 0;

    public bool BreakTool { get; set; } = true;

    public bool Consume { get; set; } = false;

    public SoundAttributes? UseSound { get; set; }



    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        SupportedArmorBitsByWildcard = properties["bitsWildcard"].AsObject<AssetLocation>();
        SupportedArmorBitsByTags = properties["bitsTags"].AsObject<TagSet>();
        LoseDurabilityOnCombined = properties["durabilityCost"].AsInt(LoseDurabilityOnCombined);
        LoseDurabilityOnCombinedPerBit = properties["durabilityCostPerBit"].AsInt(LoseDurabilityOnCombinedPerBit);
        BreakTool = properties["breakTool"].AsBool(BreakTool);
        Consume = properties["consume"].AsBool(Consume);
        UseSound = properties["useSound"].AsObject<SoundAttributes?>(null, collObj.Code.Domain, true);
    }

    public virtual bool Supported(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        return bitsSlots.Where(slot => slot.Itemstack != null).All(ArmorBitIsSupported);
    }

    public virtual void OnUsed(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        if (toolSlot.Itemstack == null) return;

        if (UseSound != null && byEntity.Api.Side == EnumAppSide.Server)
        {
            byEntity.Api.World.PlaySoundAt(UseSound.Value, byEntity);
        }

        int durabilityDamage = LoseDurabilityOnCombined + bitsSlots.Count(slot => !slot.Empty) * LoseDurabilityOnCombinedPerBit;

        if (durabilityDamage <= 0)
        {
            if (Consume) toolSlot.TakeOut(1);
            return;
        }

        if (toolSlot.StackSize == 1)
        {
            toolSlot.Itemstack.Collectible.DamageItem(byEntity.World, byEntity, toolSlot, durabilityDamage, destroyOnZeroDurability: BreakTool);
        }
        else
        {

            DummySlot tempSlot = new(toolSlot.TakeOut(toolSlot.StackSize - 1));
            toolSlot.Itemstack.Collectible.DamageItem(byEntity.World, byEntity, toolSlot, durabilityDamage, destroyOnZeroDurability: BreakTool);
            if (!byEntity.TryGiveItemStack(tempSlot.Itemstack))
            {
                byEntity.Api.World.SpawnItemEntity(tempSlot.Itemstack, byEntity.Pos.AsBlockPos, byEntity.Pos.Motion);
            }
        }

        if (!toolSlot.Empty && Consume)
        {
            toolSlot.TakeOut(1);
        }
    }



    protected virtual bool ArmorBitIsSupported(ItemSlot slot)
    {
        if (slot.Itemstack == null) return false;

        if (SupportedArmorBitsByTags != null && slot.Itemstack.Collectible.Tags.Overlaps(SupportedArmorBitsByTags.Value)) return true;

        if (SupportedArmorBitsByWildcard != null && WildcardUtil.Match(SupportedArmorBitsByWildcard, slot.Itemstack.Collectible.Code)) return true;

        return SupportedArmorBitsByWildcard == null || SupportedArmorBitsByWildcard == null;
    }
}
