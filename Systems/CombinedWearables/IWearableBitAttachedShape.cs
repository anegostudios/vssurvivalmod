using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Vintagestory.GameContent;

/// <summary>
/// Attaches wearable bit shape to entity instead of default way of adding gear to entity shape
/// </summary>
public interface IWearableBitAttachedShape
{
    void CollectElementsToDelete(WearableBitEntry bit, out string[] delteElements, out string[] keepElements);

    void CollectAndInsertTextures(ITextureAtlasAPI targetAtlas, WearableBitEntry bit, Dictionary<string, AssetLocation> attachedShapeTextureLocations, out Dictionary<string, CompositeTexture> collectedTextures);

    bool CollectShapesToAttach(
        WearableBitEntry bit,
        string prefixCode,
        float damageEffect,
        Entity? forEntity,
        [NotNullWhen(true)] out Shape? gearShape,
        [NotNullWhen(true)] out Shape[]? overlayShapes,
        [NotNullWhen(true)] out Dictionary<string, AssetLocation>? attachedShapeTextures);

    float GetDamageEffect(WearableBitEntry bit, float carrierDamageEffect = 0);

    string GetPrefixCode(WearableBitEntry bit, Entity? forEntity = null);


    /// <summary>
    /// Shortcut that uses IWearableBitAttachedShape methods to attach shape. Can be used when intermediate steps' results are not needed.
    /// </summary>
    static void AddGearToShape(IWearableBitAttachedShape attachable, ICoreAPI api, ITextureAtlasAPI targetAtlas, Shape entityShape, WearableBitEntry bit, string shapePathForLogging, IDictionary<string, CompositeTexture> collectedTextures, string additionalPrefix = "", float carrierDamageEffect = 0)
    {
        float damageEffect = attachable.GetDamageEffect(bit, carrierDamageEffect);
        string prefixCode = additionalPrefix + attachable.GetPrefixCode(bit);

        if (!attachable.CollectShapesToAttach(bit, prefixCode, damageEffect, null, out Shape? gearShape, out Shape[]? overlayShapes, out Dictionary<string, AssetLocation>? attachedShapeTextureLocations))
        {
            return;
        }

        attachable.CollectAndInsertTextures(targetAtlas, bit, attachedShapeTextureLocations, out Dictionary<string, CompositeTexture> allCollectedTextures);

        foreach ((string code, CompositeTexture texture) in allCollectedTextures)
        {
            collectedTextures[prefixCode + code] = texture;
        }

        string childLogEntry = $"'shape for {bit.Stack.Class} {bit.Stack.Collectible.Code}'";

        shapePathForLogging = $"{shapePathForLogging} (when attaching: {bit.Stack.Collectible.Code})";

        entityShape.StepParentShape(
            gearShape,
            childLogEntry,
            shapePathForLogging,
            api.Logger,
            (_, _) => { }
        );

        string childOverlayLogEntry = $"'overlay shape for {bit.Stack.Class} {bit.Stack.Collectible.Code}'";

        foreach (Shape overlayShape in overlayShapes)
        {
            entityShape.StepParentShape(
                overlayShape,
                childOverlayLogEntry,
                shapePathForLogging,
                api.Logger,
                (_, _) => { }
            );
        }
    }
}
