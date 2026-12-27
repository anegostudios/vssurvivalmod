using System;
using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;

namespace Vintagestory.GameContent;

public interface IArmorGridRepairTool
{
    float MinimumDurabilityFraction { get; }

    float RepairEfficiency { get; }
}

/// <summary>
/// Tool for repairing armor pieces on crafting stand
/// </summary>
public class CollectibleBehaviorArmorRepairTool : CollectibleBehaviorArmorTool, IArmorRepairTool, IArmorGridRepairTool
{
    public CollectibleBehaviorArmorRepairTool(CollectibleObject collObj) : base(collObj)
    {
    }



    public float MinimumDurabilityFraction { get; set; } = 0;

    public float RepairEfficiency { get; set; } = 1;


    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        MinimumDurabilityFraction = properties["minimumDurabilityFraction"]?.AsFloat(MinimumDurabilityFraction) ?? MinimumDurabilityFraction;
        RepairEfficiency = properties["repairEfficiency"]?.AsFloat(RepairEfficiency) ?? RepairEfficiency;
    }

    public virtual bool CanRepair(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        if (toolSlot.Itemstack == null) return false;

        int toolDurability = toolSlot.Itemstack.Collectible.GetRemainingDurability(toolSlot.Itemstack);
        int availableDurability = (int)Math.Floor(toolDurability * RepairEfficiency);

        foreach (ItemSlot bitSlot in bitsSlots)
        {
            if (availableDurability <= 0) break;

            if (bitSlot.Itemstack == null || !ArmorBitIsSupported(bitSlot)) continue;

            bool canRepair = CalculateRepairValues(bitSlot.Itemstack, toolDurability, out int repairedDamage, out int toolDamage, out _);

            if (canRepair) return true;
        }

        return false;
    }

    public virtual void Repair(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        if (toolSlot.Itemstack == null) return;

        DummySlot currentToolSlot = new(toolSlot.TakeOut(1));

        if (currentToolSlot.Itemstack == null) return;

        int toolDurability = currentToolSlot.Itemstack.Collectible.GetRemainingDurability(currentToolSlot.Itemstack);
        int availableDurability = (int)Math.Floor(toolDurability * RepairEfficiency);

        foreach (ItemSlot bitSlot in bitsSlots)
        {
            if (availableDurability <= 0) break;

            if (bitSlot.Itemstack == null || !ArmorBitIsSupported(bitSlot)) continue;

            bool canRepair = CalculateRepairValues(bitSlot.Itemstack, toolDurability, out int repairedDamage, out int toolDamage, out _);

            if (!canRepair) continue;

            bitSlot.Itemstack.Collectible.DamageItem(byEntity.World, byEntity, bitSlot, -repairedDamage);
            currentToolSlot.Itemstack.Collectible.DamageItem(byEntity.World, byEntity, currentToolSlot, toolDamage);

            int pieceMaxDurability = bitSlot.Itemstack.Collectible.GetMaxDurability(bitSlot.Itemstack);
            int pieceRemainingDurability = bitSlot.Itemstack.Collectible.GetRemainingDurability(bitSlot.Itemstack);

            if (pieceMaxDurability == pieceRemainingDurability)
            {
                bitSlot.Itemstack.Attributes.RemoveAttribute("durability");
            }

            bitSlot.MarkDirty();

            if (currentToolSlot.Itemstack == null) break;

            availableDurability -= toolDamage;
        }

        if (currentToolSlot.TryPutInto(byEntity.World, toolSlot) <= 0 && currentToolSlot.Itemstack != null)
        {
            ItemStack unusedTool = currentToolSlot.TakeOutWhole();
            if (!byEntity.TryGiveItemStack(unusedTool))
            {
                byEntity.World.SpawnItemEntity(unusedTool, byEntity.Pos.AsBlockPos);
            }
        }
        currentToolSlot.MarkDirty();

        OnUsed(toolSlot, bitsSlots, byEntity, craftingStand);
    }

    public virtual string? CantRepairErrorMessage(ItemSlot toolSlot, IEnumerable<ItemSlot> bitsSlots, EntityAgent byEntity, ILayeredContainer craftingStand)
    {
        if (toolSlot.Itemstack == null) return null;

        int toolDurability = toolSlot.Itemstack.Collectible.GetRemainingDurability(toolSlot.Itemstack);

        foreach (ItemSlot bitSlot in bitsSlots)
        {
            if (bitSlot.Itemstack == null || !ArmorBitIsSupported(bitSlot)) continue;

            bool canRepair = CalculateRepairValues(bitSlot.Itemstack, toolDurability, out int repairedDamage, out int toolDamage, out string? errorMessage);

            if (!canRepair && errorMessage != null) return errorMessage;
        }

        return null;
    }

    public virtual bool CalculateRepairValues(ItemStack bit, int toolDurability, out int repairedDamage, out int toolDamage, out string? errorMessage)
    {
        int maxDurability = bit.Collectible.GetMaxDurability(bit);
        int remainingDurability = bit.Collectible.GetRemainingDurability(bit);
        toolDamage = (int)Math.Ceiling((maxDurability - remainingDurability) / RepairEfficiency);
        toolDamage = Math.Min(toolDurability, toolDamage);
        repairedDamage = Math.Min((int)Math.Floor(toolDamage * RepairEfficiency), maxDurability - remainingDurability);
        float remainingFraction = (float)remainingDurability / maxDurability;

        if (maxDurability == remainingDurability)
        {
            errorMessage = null;
        }
        else if (remainingFraction < MinimumDurabilityFraction)
        {
            errorMessage = Lang.Get("armor-repair-bit-too-damaged");
        }
        else if (repairedDamage == 0)
        {
            errorMessage = Lang.Get("armor-repair-tool-too-damaged");
        }
        else
        {
            errorMessage = null;
        }

        return repairedDamage != 0 && remainingFraction >= MinimumDurabilityFraction;
    }
}
