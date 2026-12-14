using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace Vintagestory.GameContent;

public class AttachableBitRequirements
{
    public bool NoRequirements { get; set; }

    public HashSet<string>? Layers { get; set; }

    public HashSet<string>? AllowedSlots { get; set; }
    public HashSet<string>? SkipSlots { get; set; }

    public bool RequiresPreviousLayer { get; set; }
    public bool RequiresAnyLayer { get; set; }

    public HashSet<string>? ExtraOccupiedSlots { get; set; }
    public HashSet<string>? RequiredSlots { get; set; }

    public string? PreviousLayerWildcard { get; set; }


    public AttachableBitRequirements()
    {
        NoRequirements = true;
    }

    public AttachableBitRequirements(JsonObject attributes, string slotCode)
    {
        Layers = attributes["layers"]?.AsArray<string>()?.OfType<string>().ToHashSet();

        AllowedSlots = attributes["allowedSlots"]?.AsArray<string>()?.OfType<string>().ToHashSet();
        SkipSlots = attributes["skipSlots"]?.AsArray<string>()?.OfType<string>().ToHashSet();

        bool requiresPreviousLayer = attributes["requiresPreviousLayer"]?.AsBool(defaultValue: true) ?? true;
        bool requiresAnyLayer = attributes["requiresAnyLayer"]?.AsBool(defaultValue: false) ?? false;
        RequiresPreviousLayer = attributes["requiresPreviousLayerBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsBool(defaultValue: requiresPreviousLayer) ?? requiresPreviousLayer;
        RequiresAnyLayer = attributes["requiresAnyLayerBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsBool(defaultValue: requiresAnyLayer) ?? requiresAnyLayer;

        ExtraOccupiedSlots = attributes["extraOccupiedSlotsBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToHashSet(); ;
        RequiredSlots = attributes["requiredSlotsBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsArray<string>()?.OfType<string>().ToHashSet();

        PreviousLayerWildcard = attributes["previousLayerRequirement"]?.AsString();
        string? previousLayerWildcardBySlotStr = attributes["previousLayerRequirementBySlotCode"]?.FirstByWildcardKey(slotCode)?.AsString();
        if (previousLayerWildcardBySlotStr != null)
        {
            PreviousLayerWildcard = previousLayerWildcardBySlotStr;
        }

        NoRequirements =
            Layers == null &&
            AllowedSlots == null &&
            SkipSlots == null &&
            RequiresPreviousLayer == false &&
            RequiresAnyLayer == false &&
            ExtraOccupiedSlots == null &&
            RequiredSlots == null &&
            PreviousLayerWildcard == null;
    }
}


public class CollectibleBehaviorAttachableBit : CollectibleBehavior
{
    public CollectibleBehaviorAttachableBit(CollectibleObject collObj) : base(collObj)
    {
    }


    public Dictionary<string, AttachableBitRequirements> RequirementsBySlot { get; set; } = [];

    public JsonObject? Attributes { get; set; }


    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        Attributes = properties;
    }


    public virtual AttachableBitRequirements GetRequirements(string slotCode)
    {
        if (RequirementsBySlot.TryGetValue(slotCode, out AttachableBitRequirements? requirements))
        {
            return requirements;
        }

        if (Attributes == null)
        {
            return new();
        }

        requirements = new(Attributes, slotCode);

        RequirementsBySlot[slotCode] = requirements;

        return requirements;
    }
}
