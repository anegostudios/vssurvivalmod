using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;


namespace Vintagestory.GameContent;

public class CollectibleBehaviorCombinedItemName : CollectibleBehavior
{
    public CollectibleBehaviorCombinedItemName(CollectibleObject collObj) : base(collObj)
    {
    }



    protected Dictionary<int, string> itemNameCache { get; set; } = [];



    public override void GetHeldItemName(StringBuilder sb, ItemStack itemStack)
    {
        ICombinedWearable? combinedWearable = itemStack.Collectible.GetCollectibleInterface<ICombinedWearable>();

        if (combinedWearable == null) return;

        int cacheKey = combinedWearable.GetBitsCacheKey(itemStack);

        if (itemNameCache.TryGetValue(cacheKey, out string? name))
        {
            sb.Clear();
            sb.Append(Lang.Get(name));
            return;
        }

        IEnumerable<WearableBitEntry> bits = combinedWearable.RetrieveBits(itemStack);

        if (!bits.Any())
        {
            return;
        }

        int outerLayer = bits.Select(entry => entry.LayerIndex).Max();

        Dictionary<string, int> suggestedNames = [];
        string? resultingName = null;
        int maxNumberOfPiecesPerName = 0;

        foreach (WearableBitEntry bit in bits.Where(entry => entry.LayerIndex == outerLayer))
        {
            CollectibleBehaviorArmorBitItemName? nameProvider = bit.Stack.Collectible.GetCollectibleBehavior<CollectibleBehaviorArmorBitItemName>(true);

            string? suggestedName = nameProvider?.GetBitItemName(bit.Stack, bit.SlotCode, bit.LayerCode);

            if (suggestedName == null) continue;

            if (suggestedNames.ContainsKey(suggestedName))
            {
                suggestedNames[suggestedName] += 1;
            }
            else
            {
                suggestedNames[suggestedName] = 1;
            }

            if (maxNumberOfPiecesPerName < suggestedNames[suggestedName])
            {
                maxNumberOfPiecesPerName = suggestedNames[suggestedName];
                resultingName = suggestedName;
            }
        }

        if (resultingName == null) return;

        itemNameCache[cacheKey] = resultingName;

        sb.Clear();
        sb.Append(Lang.Get(resultingName));
    }
}

public class CollectibleBehaviorArmorBitItemName : CollectibleBehavior
{
    public CollectibleBehaviorArmorBitItemName(CollectibleObject collObj) : base(collObj)
    {
    }



    protected string? itemName { get; set; }

    protected JsonObject? itemNameBySlotCode { get; set; }

    protected JsonObject? itemNameByLayerCode { get; set; }

    protected JsonObject? itemNameBySlotCodeByLayerCode { get; set; }



    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        itemName = properties["itemName"]?.AsString();
        itemNameBySlotCode = properties["itemNameBySlotCode"];
        itemNameByLayerCode = properties["itemNameByLayerCode"];
        itemNameBySlotCodeByLayerCode = properties["itemNameBySlotCodeByLayerCode"];
    }

    public virtual string? GetBitItemName(ItemStack stack, string slotCode, string layerCode)
    {
        string? nameBySlot = itemNameBySlotCode?.FirstByWildcardKey(slotCode)?.AsString();
        string? nameByLayer = itemNameByLayerCode?.FirstByWildcardKey(layerCode)?.AsString();
        string? nameByLayerBySlot = itemNameBySlotCodeByLayerCode?.FirstByWildcardKey(slotCode)?.FirstByWildcardKey(layerCode)?.AsString();

        return nameByLayerBySlot ?? nameByLayer ?? nameBySlot ?? itemName;
    }
}
