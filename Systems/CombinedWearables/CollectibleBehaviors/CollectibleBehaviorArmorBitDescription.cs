using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;


namespace Vintagestory.GameContent;

public class CollectibleBehaviorArmorBitDescription : CollectibleBehavior
{
    public CollectibleBehaviorArmorBitDescription(CollectibleObject collObj) : base(collObj)
    {
    }


    public string NameAsUnderlayer { get; set; } = "";

    public static ArmorSystemData CollectedArmorSystemData { get; set; } = new();

    public static bool Loaded { get; set; } = false;

    public class ArmorSystemData
    {
        public HashSet<string> ExistingSlotCodes { get; set; } = [];
        public HashSet<string> ExistingLayerCodes { get; set; } = [];

        public void CombineFrom(ArmorSystemData data)
        {
            foreach (string code in data.ExistingLayerCodes)
            {
                ExistingLayerCodes.Add(code);
            }

            foreach (string code in data.ExistingSlotCodes)
            {
                ExistingSlotCodes.Add(code);
            }
        }
    }

    protected string layersList { get; set; } = "";

    protected string underlayersList { get; set; } = "";

    protected bool collectedLists { get; set; } = false;



    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);

        LoadArmorSystemData(api);
    }

    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        NameAsUnderlayer = properties["nameasunderlayer"]?.AsString(NameAsUnderlayer) ?? NameAsUnderlayer;
    }

    public override void OnUnloaded(ICoreAPI api)
    {
        base.OnUnloaded(api);

        Loaded = false;
    }


    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        collectLists(inSlot, world);

        if (layersList != "")
        {
            dsc.AppendLine(Lang.Get("armorbit-allowedlayers", layersList));
        }

        if (underlayersList != "")
        {
            dsc.AppendLine(Lang.Get("armorbit-allowedunderlayers", underlayersList));
        }
    }


    public static void LoadArmorSystemData(ICoreAPI api)
    {
        if (Loaded) return;
        Loaded = true;

        Dictionary<AssetLocation, ArmorSystemData> armorSystemDataFiles = api.Assets.GetMany<ArmorSystemData>(api.Logger, "config/armorbitdescriptiondata");

        CollectedArmorSystemData = new();

        foreach ((_, ArmorSystemData data) in armorSystemDataFiles)
        {
            CollectedArmorSystemData.CombineFrom(data);
        }
    }


    protected virtual void collectLists(ItemSlot inSlot, IWorldAccessor world)
    {
        if (collectedLists)
        {
            return;
        }

        IEnumerable<string> layers = getSupportedLayers(world.Api, inSlot);
        IEnumerable<string> underlayersWildcards = getSupportedUnderlayers(world.Api, inSlot);
        IEnumerable<string> underlayerNames = underlayersWildcards.SelectMany(wildcard => collectUnderlayerNames(world.Api, wildcard)).Distinct();

        if (layers.Any())
        {
            layersList = layers.Select(layer => Lang.Get($"armor-layer-{layer}")).Aggregate((a, b) => $"{a}, {b}");
        }

        if (underlayerNames.Any())
        {
            underlayersList = underlayerNames.Select(name => Lang.Get(name)).Aggregate((a, b) => $"{a}, {b}");
        }

        collectedLists = true;
    }


    protected virtual IEnumerable<string> collectUnderlayerNames(ICoreAPI api, string wildcard)
    {
        return api.World.Collectibles
            .Where(collectible => WildcardUtil.Match(wildcard, collectible.Code.ToString()))
            .Select(collectible => collectible.GetCollectibleBehavior<CollectibleBehaviorArmorBitDescription>(true))
            .Select(behavior => behavior?.NameAsUnderlayer)
            .OfType<string>();
    }


    protected virtual IEnumerable<string> getSupportedUnderlayers(ICoreAPI api, ItemSlot inSlot)
    {
        JsonObject? attachableToEntityAttributes = inSlot.Itemstack?.ItemAttributes?["attachableToEntity"];

        if (attachableToEntityAttributes == null) return [];

        IEnumerable<string> supportedSlots = getSupportedSlots(api, inSlot);

        HashSet<string> requiredUnderlayersWildcards = [];

        string? previousLayerWildcardStr = attachableToEntityAttributes["previousLayerRequirement"]?.AsString();
        JsonObject? previousLayerRequirementBySlotCode = attachableToEntityAttributes["previousLayerRequirementBySlotCode"];

        foreach (string slotCode in supportedSlots)
        {
            string? previousLayerWildcardBySlotStr = previousLayerRequirementBySlotCode?.FirstByWildcardKey(slotCode)?.AsString();

            previousLayerWildcardBySlotStr ??= previousLayerWildcardStr;

            if (previousLayerWildcardBySlotStr != null)
            {
                requiredUnderlayersWildcards.Add(previousLayerWildcardBySlotStr);
            }
        }

        return requiredUnderlayersWildcards;
    }

    protected virtual IEnumerable<string> getSupportedSlots(ICoreAPI api, ItemSlot inSlot)
    {
        JsonObject? attachableToEntityAttributes = inSlot.Itemstack?.ItemAttributes?["attachableToEntity"];

        if (attachableToEntityAttributes == null) return [];

        string[] allowedSlots = attachableToEntityAttributes["allowedSlots"]?.AsArray<string>()?.OfType<string>().ToArray() ?? [];
        string[] skipSlots = attachableToEntityAttributes["skipSlots"]?.AsArray<string>()?.OfType<string>().ToArray() ?? [];

        IEnumerable<string> supportedSlots = CollectedArmorSystemData.ExistingSlotCodes.Except(skipSlots);
        if (allowedSlots.Length > 0)
        {
            supportedSlots = allowedSlots.Intersect(allowedSlots);
        }

        return supportedSlots;
    }

    protected virtual IEnumerable<string> getSupportedLayers(ICoreAPI api, ItemSlot inSlot)
    {
        JsonObject? attachableToEntityAttributes = inSlot.Itemstack?.ItemAttributes?["attachableToEntity"];

        if (attachableToEntityAttributes == null) return [];

        string[] allowedLayerCodes = attachableToEntityAttributes["layers"]?.AsArray<string>()?.OfType<string>().ToArray() ?? [];

        IEnumerable<string> supportedLayers = CollectedArmorSystemData.ExistingLayerCodes;
        if (allowedLayerCodes.Length > 0)
        {
            supportedLayers = supportedLayers.Intersect(allowedLayerCodes);
        }

        return supportedLayers;
    }
}
