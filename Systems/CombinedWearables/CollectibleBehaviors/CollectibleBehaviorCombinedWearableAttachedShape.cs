using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;


namespace Vintagestory.GameContent;

public class CollectibleBehaviorCombinedWearableAttachedShape : CollectibleBehavior, ICustomAttachableGear
{
    public CollectibleBehaviorCombinedWearableAttachedShape(CollectibleObject collObj) : base(collObj)
    {
    }



    protected readonly struct AttachedBitShapeCacheEntry(Shape baseShape, Shape[]? overlays, string stepParentLogEntry)
    {
        public readonly Shape Base = baseShape;
        public readonly Shape[]? Overlays = overlays;
        public readonly string StepParentLogEntry = stepParentLogEntry;
    }



    protected ICoreAPI? api { get; set; }

    protected Dictionary<int, (string[] deleteElements, string[] keepElements)> willDeleteElementsCache { get; set; } = [];

    protected Dictionary<int, AttachedBitShapeCacheEntry[]> attachedShapesCache { get; set; } = [];

    protected Dictionary<int, Dictionary<string, CompositeTexture>> collectedTexturesCache { get; set; } = [];



    public virtual Shape AddGearToShape(Shape entityShape, ItemSlot gearSlot, string slotCode, string shapePathForLogging, ref bool shapeIsCloned, ref string[]? willDeleteElements, IDictionary<string, CompositeTexture>? collectedTextures)
    {
        ICombinedWearable? combined = gearSlot.Itemstack?.Collectible?.GetCollectibleInterface<ICombinedWearable>();

        if (gearSlot.Empty || api is not ICoreClientAPI clientApi || combined == null) return entityShape;

        willDeleteElements ??= [];

        prepareBitsToAttach(combined, gearSlot.Itemstack, clientApi.EntityTextureAtlas, ref willDeleteElements, out AttachedBitShapeCacheEntry[] attachedShapes, out Dictionary<string, CompositeTexture> bitsCollectedTextures);

        collectedTextures ??= new Dictionary<string, CompositeTexture>();
        foreach ((string code, CompositeTexture? texture) in bitsCollectedTextures)
        {
            collectedTextures[code] = texture;
        }

        attachBits(entityShape, attachedShapes, shapePathForLogging);

        return entityShape;
    }

    public override void OnLoaded(ICoreAPI api)
    {
        this.api = api;
    }


    protected virtual int getLostDurabiltiy(ItemStack carrier)
    {
        int carierMaxDurability = carrier.Collectible.GetMaxDurability(carrier);
        int carrierCurrentDurability = carrier.Collectible.GetRemainingDurability(carrier);
        int durabilityLost = carierMaxDurability - carrierCurrentDurability;

        return durabilityLost;
    }

    protected virtual void prepareBitsToAttach(ICombinedWearable combined, ItemStack carrier, ITextureAtlasAPI targetAtlas, ref string[] willDeleteElements, out AttachedBitShapeCacheEntry[] attachedShapes, out Dictionary<string, CompositeTexture> collectedTextures)
    {
        int cacheKey = combined.GetBitsCacheKey(carrier);

        if (willDeleteElementsCache.TryGetValue(cacheKey, out (string[] deleteElements, string[] keepElements) cachedValue)
            && attachedShapesCache.TryGetValue(cacheKey, out AttachedBitShapeCacheEntry[]? cachedShapes)
            && collectedTexturesCache.TryGetValue(cacheKey, out Dictionary<string, CompositeTexture>? cachedCollectedTextures))
        {
            willDeleteElements = willDeleteElements
                .Concat(cachedValue.deleteElements)
                .Except(cachedValue.keepElements)
                .ToArray();

            collectedTextures = cachedCollectedTextures;
            attachedShapes = cachedShapes;
            return;
        }

        IEnumerable<WearableBitEntry> bits = combined.RetrieveBits(carrier);

        collectWillDeleteElements(cacheKey, ref willDeleteElements, bits, carrier);
        collectAttachedShapes(cacheKey, bits, carrier, targetAtlas, out attachedShapes, out collectedTextures);
    }

    protected virtual void collectWillDeleteElements(int cacheKey, ref string[] willDeleteElements, IEnumerable<WearableBitEntry> bits, ItemStack carrier)
    {
        IEnumerable<string> aggregatedDeleteElements = [];
        IEnumerable<string> aggregatedKeepElements = [];
        foreach (WearableBitEntry entry in bits)
        {
            IWearableBitAttachedShape? bitAttachedShape = entry.Stack.Collectible.GetCollectibleInterface<IWearableBitAttachedShape>();
            if (bitAttachedShape == null) continue;

            bitAttachedShape.CollectElementsToDelete(entry, out string[] deleteElements, out string[] keepElements);

            aggregatedDeleteElements = aggregatedDeleteElements.Concat(deleteElements);
            aggregatedKeepElements = aggregatedKeepElements.Concat(keepElements);
        }

        willDeleteElements = willDeleteElements
            .Concat(aggregatedDeleteElements)
            .Except(aggregatedKeepElements)
            .ToArray();

        willDeleteElementsCache[cacheKey] = (aggregatedDeleteElements.ToArray(), aggregatedKeepElements.ToArray());
    }

    protected virtual void collectAttachedShapes(int cacheKey, IEnumerable<WearableBitEntry> bits, ItemStack carrier, ITextureAtlasAPI targetAtlas, out AttachedBitShapeCacheEntry[] attachedShapes, out Dictionary<string, CompositeTexture> collectedTextures)
    {
        float carrierDamageEffect = 0;
        if (carrier.ItemAttributes?["visibleDamageEffect"].AsBool() == true)
        {
            carrierDamageEffect = Math.Max(0, 1 - (1 - (float)getLostDurabiltiy(carrier) / carrier.Collectible.GetMaxDurability(carrier)) * 1.1f);
        }

        collectedTextures = [];

        List<AttachedBitShapeCacheEntry> bitsShapes = [];

        foreach (WearableBitEntry bit in bits)
        {
            IWearableBitAttachedShape? bitAttachedShape = bit.Stack.Collectible.GetCollectibleInterface<IWearableBitAttachedShape>();
            if (bitAttachedShape == null) continue;

            float damageEffect = bitAttachedShape.GetDamageEffect(bit, carrierDamageEffect);
            string prefixCode = bitAttachedShape.GetPrefixCode(bit);

            if (!bitAttachedShape.CollectShapesToAttach(bit, prefixCode, damageEffect, null, out Shape? gearShape, out Shape[]? overlayShapes, out Dictionary<string, AssetLocation>? attachedShapeTextureLocations))
            {
                continue;
            }

            bitAttachedShape.CollectAndInsertTextures(targetAtlas, bit, attachedShapeTextureLocations, out Dictionary<string, CompositeTexture> bitCollectedTextures);

            foreach ((string code, CompositeTexture texture) in bitCollectedTextures)
            {
                collectedTextures[prefixCode + code] = texture;
            }

            string childLocationForLogging = $"'attached shape for {bit.Stack.Class} {bit.Stack.Collectible.Code}'";

            AttachedBitShapeCacheEntry bitShapes = new(gearShape, overlayShapes, childLocationForLogging);

            bitsShapes.Add(bitShapes);
        }

        attachedShapes = bitsShapes.ToArray();

        attachedShapesCache[cacheKey] = attachedShapes;
        collectedTexturesCache[cacheKey] = collectedTextures;
    }

    protected virtual void attachBits(Shape entityShape, AttachedBitShapeCacheEntry[] attachedShapes, string parentLongEntry)
    {
        if (api == null) return;

        foreach (AttachedBitShapeCacheEntry bitShapes in attachedShapes)
        {
            string shapePathForLogging = $"{parentLongEntry} (when attaching: {collObj.Code})";

            entityShape.StepParentShape(
                bitShapes.Base,
                bitShapes.StepParentLogEntry,
                shapePathForLogging,
                api.Logger,
                (_, _) => { }
            );

            if (bitShapes.Overlays == null) continue;

            foreach (Shape overlayShape in bitShapes.Overlays)
            {
                entityShape.StepParentShape(
                    overlayShape,
                    bitShapes.StepParentLogEntry + "-overlay",
                    shapePathForLogging,
                    api.Logger,
                    (_, _) => { }
                );
            }
        }
    }
}
