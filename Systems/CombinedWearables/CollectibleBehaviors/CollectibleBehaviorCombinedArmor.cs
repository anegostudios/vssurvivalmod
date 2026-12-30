using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Util;


namespace Vintagestory.GameContent;

public class CollectibleBehaviorCombinedArmor : CollectibleBehavior, ICustomArmor
{
    public CollectibleBehaviorCombinedArmor(CollectibleObject collObj) : base(collObj)
    {
    }



    protected ICoreAPI? api { get; set; }

    protected Dictionary<int, Dictionary<string, float>> hitChancesCache { get; set; } = [];

    protected Dictionary<int, Dictionary<string, ProtectionModifiers>> protectionModifiersCacheBySlot { get; set; } = [];

    protected Dictionary<int, ProtectionModifiers> protectionModifiersCache { get; set; } = [];

    protected Dictionary<int, string> itemDesciptionCache { get; set; } = [];



    public override void OnDamageItem(IWorldAccessor world, Entity byEntity, ItemSlot itemslot, ref int amount, ref EnumHandling bhHandling)
    {
        bhHandling = EnumHandling.PreventSubsequent;

        // Do not damage item, durability is handled via ICustomArmor interface
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        dsc.Append(getItemDescrition(inSlot, world, withDebugInfo));
    }

    public override void OnLoaded(ICoreAPI api)
    {
        this.api = api;
    }


    public virtual IProtectionModifiers GetProtectionModifiers(ItemSlot slot, out string hitToken)
    {
        ICombinedWearable? combinedWearable = slot.Itemstack?.Collectible?.GetCollectibleInterface<ICombinedWearable>();

        hitToken = "";

        if (combinedWearable == null) return new ProtectionModifiers();

        ProtectionModifiers defaultModifiers = new();

        if (slot.Itemstack == null || api == null) return defaultModifiers;

        IEnumerable<WearableBitEntry> pieces = hitRandomSlot(slot, combinedWearable, out string? targetSlotCode);

        if (targetSlotCode == null) return defaultModifiers;

        hitToken = targetSlotCode;

        int attributesHash = combinedWearable.GetBitsCacheKey(slot.Itemstack);
        return getProtectionModifiersForSlot(pieces, attributesHash);
    }

    public virtual void DamageArmor(IWorldAccessor world, Entity byEntity, ItemSlot armorSlot, int durabilityDamage, string hitToken)
    {
        ItemStack? carrier = armorSlot.Itemstack;
        ICombinedWearable? combinedWearable = carrier?.Collectible?.GetCollectibleInterface<ICombinedWearable>();

        if (carrier == null || combinedWearable == null) return;

        IEnumerable<WearableBitEntry> pieces = combinedWearable.RetrieveBits(carrier);

        int[] layerIndexesInOrder = pieces.Select(entry => entry.LayerIndex).Distinct().Order().ToArray();
        Dictionary<int, int> layerIndexToLayerWeight = [];
        for (int layerOrderIndex = 0; layerOrderIndex < layerIndexesInOrder.Length; layerOrderIndex++)
        {
            layerIndexToLayerWeight[layerIndexesInOrder[layerOrderIndex]] = layerOrderIndex + 1;
        }

        int durabilityFractionDivider = pieces.Where(entry => entry.SlotCode == hitToken).Sum(entry => layerIndexToLayerWeight[entry.LayerIndex]);

        if (durabilityFractionDivider <= 0) return;

        DummySlot pieceTemporarySlot = new();

        int remainingDurabilityDamage = durabilityDamage;

        List<WearableBitEntry> updatePieces = [];

        IEnumerable<WearableBitEntry> piecesShuffled = pieces.Shuffle();

        foreach (WearableBitEntry entry in piecesShuffled)
        {
            if (remainingDurabilityDamage <= 0 || entry.SlotCode != hitToken)
            {
                updatePieces.Add(entry);
                continue;
            }

            int layerWeight = layerIndexToLayerWeight[entry.LayerIndex];
            int durabilityDamagePerPiece = Math.Max(1, durabilityDamage * layerWeight / durabilityFractionDivider);

            durabilityDamagePerPiece = Math.Min(durabilityDamagePerPiece, remainingDurabilityDamage);

            remainingDurabilityDamage -= durabilityDamagePerPiece;

            pieceTemporarySlot.Itemstack = entry.Stack;
            entry.Stack.Collectible.DamageItem(world, byEntity, pieceTemporarySlot, durabilityDamagePerPiece, destroyOnZeroDurability: false);

            if (pieceTemporarySlot.Itemstack != null)
            {
                WearableBitEntry updatedEntry = entry;
                updatedEntry.Stack = pieceTemporarySlot.Itemstack;
                updatePieces.Add(updatedEntry);
            }
        }

        combinedWearable.StoreBits(carrier, updatePieces);

        // so durability values update even if no bits are broken, durability is ignored for cache key generation
        int cacheKey = combinedWearable.GetBitsCacheKey(carrier);
        itemDesciptionCache.Remove(cacheKey);

        armorSlot.MarkDirty();
    }



    protected virtual IEnumerable<WearableBitEntry> hitRandomSlot(ItemSlot slot, ICombinedWearable combinedWearable, out string? hitSlotCode)
    {
        hitSlotCode = null;

        if (slot.Itemstack == null || api == null) return [];

        Dictionary<string, float> hitChances = getHitChances(slot.Itemstack, combinedWearable);

        if (hitChances.Count == 0) return [];

        float totalHitChance = hitChances.Sum(entry => entry.Value);

        double randomNumber = (float)api.World.Rand.NextDouble() * totalHitChance;

        float cumulativeHitChace = 0;
        string? targetSlotCode = null;
        foreach ((string slotCode, float hitChance) in hitChances)
        {
            cumulativeHitChace += hitChance;

            if (randomNumber <= cumulativeHitChace)
            {
                targetSlotCode = slotCode;
                break;
            }
        }

        if (targetSlotCode == null) return [];

        hitSlotCode = targetSlotCode;

        IEnumerable<WearableBitEntry> bits = combinedWearable.RetrieveBits(slot.Itemstack);

        return bits;
    }

    protected virtual Dictionary<string, float> getHitChances(ItemStack carrier, ICombinedWearable combinedWearable)
    {
        if (api == null) return [];

        int hashKey = combinedWearable.GetBitsCacheKey(carrier);

        if (hitChancesCache.TryGetValue(hashKey, out Dictionary<string, float>? result))
        {
            return result;
        }

        IEnumerable<WearableBitEntry> bits = combinedWearable.RetrieveBits(carrier);

        result = [];

        foreach (WearableBitEntry bit in bits)
        {
            if (result.TryGetValue(bit.SlotCode, out float chance))
            {
                result[bit.SlotCode] = Math.Max(bit.HitChance, chance);
            }
            else
            {
                result[bit.SlotCode] = bit.HitChance;
            }
        }

        hitChancesCache[hashKey] = result;

        return result;
    }

    protected virtual ProtectionModifiers getProtectionModifiersForSlot(IEnumerable<WearableBitEntry> bits, int attributesHash)
    {
        if (protectionModifiersCache.TryGetValue(attributesHash, out ProtectionModifiers? cachedModifiers))
        {
            return cachedModifiers;
        }

        IEnumerable<string> slots = bits.Select(bit => bit.SlotCode).Distinct();

        List<(ProtectionModifiers modifiers, float weight)> modifiersPerSlot = [];

        foreach (string slot in slots)
        {
            List<ProtectionModifiers> protectionModifiersInSlot = [];
            float hitChance = 0;

            foreach (WearableBitEntry bit in bits.Where(bit => bit.SlotCode == slot))
            {
                if (bit.Stack.Collectible?.GetCollectibleBehavior<CollectibleBehaviorArmorBitStats>(true) is not CollectibleBehaviorArmorBitStats bitModifiersProvider) continue;

                ProtectionModifiers bitModifiers = bitModifiersProvider.GetArmorBitProtectionModifiers(bit.Stack, bit.SlotCode, bit.LayerCode) ?? new();

                int durability = bit.Stack.Collectible.GetRemainingDurability(bit.Stack);
                int maxDurability = bit.Stack.Collectible.GetMaxDurability(bit.Stack);
                bool broken = maxDurability > 0 && durability <= 0;

                if (!broken)
                {
                    protectionModifiersInSlot.Add(bitModifiers);
                }

                if (!broken && bit.HitChance > hitChance)
                {
                    hitChance = bit.HitChance;
                }
            }

            modifiersPerSlot.Add((ProtectionModifiers.Add(protectionModifiersInSlot.ToArray()), hitChance));
        }

        ProtectionModifiers result = ProtectionModifiers.Average(modifiersPerSlot.ToArray());

        protectionModifiersCache[attributesHash] = result;

        return result;
    }

    protected virtual ProtectionModifiers getProtectionModifiers(ItemSlot slot)
    {
        ICombinedWearable? combinedWearable = slot.Itemstack?.Collectible?.GetCollectibleInterface<ICombinedWearable>();

        if (slot.Itemstack == null || api == null || combinedWearable == null)
        {
            return new();
        }

        IEnumerable<WearableBitEntry> bits = combinedWearable.RetrieveBits(slot.Itemstack);

        if (!bits.Any()) return new();

        int attributesHash = combinedWearable.GetBitsCacheKey(slot.Itemstack);

        return getProtectionModifiersForSlot(bits, attributesHash);
    }

    protected virtual string getItemDescrition(ItemSlot inSlot, IWorldAccessor world, bool withDebugInfo)
    {
        ICombinedWearable? combinedWearable = inSlot.Itemstack?.Collectible?.GetCollectibleInterface<ICombinedWearable>();

        if (inSlot.Itemstack == null || combinedWearable == null) return "";

        int cacheKey = combinedWearable.GetBitsCacheKey(inSlot.Itemstack);

        if (itemDesciptionCache.TryGetValue(cacheKey, out string? description))
        {
            return description;
        }

        StringBuilder descriptionBuilder = new();

        ProtectionModifiers protectionModifiers = getProtectionModifiers(inSlot);
        if (protectionModifiers.ProtectionTiers.Count > 0)
        {
            descriptionBuilder.AppendLine();
            protectionModifiers.GetDescription(descriptionBuilder, world.Api);
        }

        description = descriptionBuilder.ToString();
        itemDesciptionCache[cacheKey] = description;
        return description;
    }
}
