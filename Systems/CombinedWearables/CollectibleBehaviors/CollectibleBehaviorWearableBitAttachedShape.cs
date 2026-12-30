using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Util;


namespace Vintagestory.GameContent;


public class CollectibleBehaviorWearableBitAttachedShape : CollectibleBehavior, IWearableBitAttachedShape
{
    public CollectibleBehaviorWearableBitAttachedShape(CollectibleObject collObj) : base(collObj)
    {
    }



    protected ICoreAPI? api;



    public virtual void CollectElementsToDelete(WearableBitEntry bit, out string[] delteElements, out string[] keepElements)
    {
        ItemStack stack = bit.Stack;
        ILayeredAttachableToEntity? attachableInterface = IAttachableToEntity.FromCollectible(stack.Collectible) as ILayeredAttachableToEntity;

        if (attachableInterface == null)
        {
            delteElements = [];
            keepElements = [];
            return;
        }

        string slotCode = bit.SlotCode;
        string layerCode = bit.LayerCode;

        delteElements = [];
        keepElements = [];

        string[]? disableElements = attachableInterface.GetDisableElements(stack);
        if (disableElements != null)
        {
            disableElements = ResolveInventoryCodes(disableElements, layerCode, slotCode);
            delteElements = delteElements.Append(disableElements);
        }

        string[]? keepElementsFromInterface = attachableInterface.GetKeepElements(stack);
        if (keepElementsFromInterface != null)
        {
            keepElementsFromInterface = ResolveInventoryCodes(keepElementsFromInterface, layerCode, slotCode);
            keepElements = keepElements.Append(keepElementsFromInterface);
        }

        string[]? disabledElementsForSlot = stack.ItemAttributes?["attachableToEntity"]?["disableElementsBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToArray();
        string[]? keepElementsForSlot = stack.ItemAttributes?["attachableToEntity"]?["keepElementsBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToArray();
        string[]? disabledElementsForLayer = stack.ItemAttributes?["attachableToEntity"]?["disableElementsByLayerCode"]?.FirstByWildcardKey(layerCode)?.AsArray<string>()?.OfType<string>().ToArray();
        string[]? keepElementsForLayer = stack.ItemAttributes?["attachableToEntity"]?["keepElementsByLayerCode"]?.FirstByWildcardKey(layerCode)?.AsArray<string>()?.OfType<string>().ToArray();
        string[]? disabledElementsForLayerAndSlot = stack.ItemAttributes?["attachableToEntity"]?["disableElementsByLayerAndSlot"]?.FirstByWildcardKey(layerCode)?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToArray();
        string[]? keepElementsForLayerAndSlot = stack.ItemAttributes?["attachableToEntity"]?["keepElementsByLayerAndSlot"]?.FirstByWildcardKey(layerCode)?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToArray();

        if (disabledElementsForSlot != null)
        {
            disabledElementsForSlot = ResolveInventoryCodes(disabledElementsForSlot, layerCode, slotCode);
            delteElements = delteElements.Append(disabledElementsForSlot);
        }
        if (keepElementsForSlot != null)
        {
            keepElementsForSlot = ResolveInventoryCodes(keepElementsForSlot, layerCode, slotCode);
            keepElements = keepElements.Append(keepElementsForSlot);
        }

        if (disabledElementsForLayer != null)
        {
            disabledElementsForLayer = ResolveInventoryCodes(disabledElementsForLayer, layerCode, slotCode);
            delteElements = delteElements.Append(disabledElementsForLayer);
        }
        if (keepElementsForLayer != null)
        {
            keepElementsForLayer = ResolveInventoryCodes(keepElementsForLayer, layerCode, slotCode);
            keepElements = keepElements.Append(keepElementsForLayer);
        }

        if (disabledElementsForLayerAndSlot != null)
        {
            disabledElementsForLayerAndSlot = ResolveInventoryCodes(disabledElementsForLayerAndSlot, layerCode, slotCode);
            delteElements = delteElements.Append(disabledElementsForLayerAndSlot);
        }
        if (keepElementsForLayerAndSlot != null)
        {
            keepElementsForLayerAndSlot = ResolveInventoryCodes(keepElementsForLayerAndSlot, layerCode, slotCode);
            keepElements = keepElements.Append(keepElementsForLayerAndSlot);
        }
    }

    public virtual void CollectAndInsertTextures(ITextureAtlasAPI targetAtlas, WearableBitEntry bit, Dictionary<string, AssetLocation> attachedShapeTextureLocations, out Dictionary<string, CompositeTexture> collectedTextures)
    {
        collectedTextures = [];

        if (api == null) return;

        Dictionary<string, CompositeTexture> attachedShapeTextures = InsertTextures(targetAtlas, attachedShapeTextureLocations, api);
        foreach ((string code, CompositeTexture texture) in attachedShapeTextures)
        {
            collectedTextures[code] = texture;
        }

        Dictionary<string, CompositeTexture> textures = CollectTextures(bit);
        textures = InsertTextures(targetAtlas, textures, api);
        foreach ((string code, CompositeTexture texture) in textures)
        {
            collectedTextures[code] = texture;
        }
    }

    public virtual float GetDamageEffect(WearableBitEntry bit, float carrierDamageEffect = 0)
    {
        float bitDamageEffect = 0;
        if (bit.Stack.ItemAttributes?["visibleDamageEffect"].AsBool() == true)
        {
            bitDamageEffect = Math.Max(0, 1 - (float)bit.Stack.Collectible.GetRemainingDurability(bit.Stack) / bit.Stack.Collectible.GetMaxDurability(bit.Stack) * 1.1f);
        }
        float damageEffect = Math.Clamp(carrierDamageEffect + bitDamageEffect, 0, 1);

        return damageEffect;
    }

    public virtual string GetPrefixCode(WearableBitEntry bit, Entity? forEntity = null)
    {
        ILayeredAttachableToEntity? attachableInterface = IAttachableToEntity.FromCollectible(bit.Stack.Collectible) as ILayeredAttachableToEntity;

        if (attachableInterface == null) return "";

        string prefixCode = attachableInterface.GetTexturePrefixCode(bit.Stack) ?? "";
        prefixCode = $"{prefixCode}-{bit.SlotCode}-{bit.LayerCode}{Shape.RemoveElementPrefixDelimeter}";

        return prefixCode;
    }

    public virtual bool CollectShapesToAttach(
        WearableBitEntry bit,
        string prefixCode,
        float damageEffect,
        Entity? forEntity,
        [NotNullWhen(true)] out Shape? gearShape,
        [NotNullWhen(true)] out Shape[]? overlayShapes,
        [NotNullWhen(true)] out Dictionary<string, AssetLocation>? attachedShapeTextures)
    {
        attachedShapeTextures = null;

        collectShape(prefixCode, damageEffect, forEntity, bit, out gearShape, out overlayShapes);

        if (gearShape == null) return false;

        overlayShapes ??= [];
        attachedShapeTextures = [];

        if (gearShape.Textures != null)
        {
            foreach ((string code, AssetLocation texture) in gearShape.Textures)
            {
                attachedShapeTextures[code] = texture;
            }
        }

        foreach (Shape overlayShape in overlayShapes)
        {
            if (overlayShape.Textures != null)
            {
                foreach ((string code, AssetLocation texture) in overlayShape.Textures)
                {
                    attachedShapeTextures[code] = texture;
                }
            }
        }

        return true;
    }

    public override void OnLoaded(ICoreAPI api)
    {
        this.api = api;
    }


    protected virtual void collectShape(string prefixCode, float damageEffect, Entity? forEntity, WearableBitEntry bit, out Shape? gearShape, out Shape[]? overlayShapes)
    {
        gearShape = null;
        overlayShapes = null;

        ItemStack stack = bit.Stack;
        ILayeredAttachableToEntity? attachableInterface = IAttachableToEntity.FromCollectible(stack.Collectible) as ILayeredAttachableToEntity;

        if (attachableInterface == null || api == null) return;

        IWearableShapeSupplier? wearableShapeSupplier = stack.Collectible.GetCollectibleInterface<IWearableShapeSupplier>();
        if (wearableShapeSupplier != null)
        {
            gearShape = wearableShapeSupplier.GetShape(stack, forEntity, prefixCode);
        }

        if (gearShape != null) return;

        CompositeShape? compGearShape = attachableInterface.GetAttachedShape(stack, forEntity, bit.SlotCode, bit.LayerCode);

        if (compGearShape == null) return;

        AssetLocation shapePath = compGearShape.Base.CopyWithPathPrefixAndAppendixOnce("shapes/", ".json");

        gearShape = Shape.TryGet(api, shapePath);
        if (gearShape == null)
        {
            api.World.Logger.Warning($"Entity attachable shape {compGearShape.Base} defined in {stack.Class} {stack.Collectible.Code} not found or errored, was supposed to be at {shapePath}. Shape will be invisible.");
            return;
        }

        gearShape.RemoveElements(compGearShape.IgnoreElements);
        gearShape.SubclassForStepParenting(prefixCode, damageEffect);
        gearShape.ResolveReferences(api.World.Logger, shapePath);

        List<Shape> collectedOverlayShapes = [];
        if (compGearShape?.Overlays != null)
        {
            foreach (CompositeShape overlay in compGearShape.Overlays)
            {
                Shape overlayShape = Shape.TryGet(api, overlay.Base.CopyWithPathPrefixAndAppendixOnce("shapes/", ".json"));
                if (overlayShape == null)
                {
                    api.World.Logger.Warning("Entity attachable shape {0} overlay {4} defined in {1} {2} not found or errored, was supposed to be at {3}. Shape will be invisible.", compGearShape.Base, stack.Class, stack.Collectible.Code, shapePath, overlay.Base);
                    continue;
                }

                overlayShape.RemoveElements(overlay.IgnoreElements);
                overlayShape.SubclassForStepParenting(prefixCode, damageEffect);
                overlayShape.ResolveReferences(api.World.Logger, overlay.Base);

                collectedOverlayShapes.Add(overlayShape);
            }
        }

        overlayShapes = collectedOverlayShapes.ToArray();
    }

    protected virtual Dictionary<string, CompositeTexture> CollectTextures(WearableBitEntry bit, Entity? forEntity = null)
    {
        Dictionary<string, CompositeTexture> texturesToCollect = [];

        ILayeredAttachableToEntity? attachable = IAttachableToEntity.FromCollectible(bit.Stack.Collectible) as ILayeredAttachableToEntity;
        if (attachable != null)
        {
            IDictionary<string, CompositeTexture>? attachedTextures = attachable.GetAttachedTextures(bit.Stack, forEntity, bit.SlotCode, bit.LayerCode);
            if (attachedTextures != null)
            {
                foreach ((string textureCode, CompositeTexture? compositeTexutre) in attachedTextures)
                {
                    texturesToCollect[textureCode] = compositeTexutre;
                }
            }
        }

        IAttachableShapeTextures? attachableTexturesProvider = bit.Stack.Collectible.GetCollectibleInterface<IAttachableShapeTextures>();
        if (attachableTexturesProvider != null)
        {
            attachableTexturesProvider.CollectTextures(bit.Stack, out Dictionary<string, CompositeTexture>? attachableTextures);
            if (attachableTextures != null)
            {
                foreach ((string textureCode, CompositeTexture texture) in attachableTextures)
                {
                    texturesToCollect[textureCode] = texture;
                }
            }
        }

        return texturesToCollect;
    }

    protected virtual Dictionary<string, CompositeTexture> InsertTextures(ITextureAtlasAPI targetAtlas, Dictionary<string, CompositeTexture> texturesToCollect, ICoreAPI api)
    {
        Dictionary<string, CompositeTexture> collectedTextures = [];

        foreach ((string code, CompositeTexture texture) in texturesToCollect)
        {
            CompositeTexture textureCopy = texture.Clone();
            collectedTextures[code] = textureCopy;
            targetAtlas.GetOrInsertTexture(textureCopy, out int textureSubid, out _);
            textureCopy.Baked.TextureSubId = textureSubid;
        }

        return collectedTextures;
    }

    protected virtual Dictionary<string, CompositeTexture> InsertTextures(ITextureAtlasAPI targetAtlas, Dictionary<string, AssetLocation> texturesToCollect, ICoreAPI api)
    {
        Dictionary<string, CompositeTexture> collectedTextures = [];

        foreach ((string code, AssetLocation texture) in texturesToCollect)
        {
            CompositeTexture newTexture = new(texture);
            collectedTextures[code] = newTexture;
            newTexture.Bake(api.Assets);
            targetAtlas.GetOrInsertTexture(newTexture.Baked.TextureFilenames[0], out int textureSubid, out _);
            newTexture.Baked.TextureSubId = textureSubid;
        }

        return collectedTextures;
    }

    protected virtual string ResolveInventoryCodes(string value, string layer, string slot)
    {
        if (value.Contains("{slotcode}"))
        {
            value = value.Replace("{slotcode}", slot);
        }

        if (value.Contains("{layercode}"))
        {
            value = value.Replace("{layercode}", layer);
        }

        return value;
    }

    protected virtual string[] ResolveInventoryCodes(string[] values, string layer, string slot) => values.Select(value => ResolveInventoryCodes(value, layer, slot)).ToArray();

    protected virtual void onTextureWhileStepParenting(string code, AssetLocation path)
    {
        // do nothing
    }
}
