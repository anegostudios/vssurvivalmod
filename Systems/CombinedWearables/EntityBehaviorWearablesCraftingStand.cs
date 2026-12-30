using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent;

public class EntityBehaviorWearablesCraftingStand : EntityBehaviorContainer, ICustomInteractionHelpPositioning, ILayeredContainer
{
    public EntityBehaviorWearablesCraftingStand(Entity entity) : base(entity) { }

    public WearableBitSlotConfig[]? WearableSlots { get; set; }

    public string[]? Layers { get; set; }

    public override InventoryBase? Inventory => inventory;

    public override string InventoryClassName => "wearablesInv";

    public virtual bool TransparentCenter => false;

    public virtual Dictionary<string, HashSet<EnumModifierKey>> ActionsModifiers { get; set; } = [];

    public virtual HashSet<string> ActionsRequiringTools { get; set; } = [
        "Combine",
        "CycleVariant",
        "Detach",
        "Repair"
    ];


    string[] ILayeredContainer.GetLayerCodes() => Layers ?? throw new InvalidOperationException("Trying to access 'EntityBehaviorStackableAccessories' layers before it is loaded");

    string[] ILayeredContainer.GetSlotCodes() => WearableSlots?.Select(config => config.Code).ToArray() ?? throw new InvalidOperationException("Trying to access 'EntityBehaviorStackableAccessories' slots configs before it is loaded");

    IInventory ILayeredContainer.Inventory => inventory ?? throw new InvalidOperationException("Trying to access 'EntityBehaviorStackableAccessories' inventory before it is loaded");

    WearableBitSlotConfig[] ILayeredContainer.GetSlotConfigs() => WearableSlots ?? throw new InvalidOperationException("Trying to access 'EntityBehaviorStackableAccessories' slots configs before it is loaded");



    protected int stackDepth { get; set; } = 0;

    protected InventoryGeneric? inventory { get; set; }

    protected AssetLocation? combinedItemType { get; set; }

    protected Dictionary<AssetLocation, string[]> combinedItemTypesForSlots { get; set; } = [];

    protected Dictionary<string, float> durabilityColors { get; set; } = [];

    protected TagSet skipToolsInInteractionHelpInSurvival { get; set; }

    protected ItemSlot[]? itemsThatCanBeAttached { get; set; }

    protected ItemSlot[]? itemsThatCanReapir { get; set; }

    protected Dictionary<int, ItemStack[]> attachableBitsPerSelectionBoxCache { get; set; } = [];

    protected Dictionary<int, ItemStack[]> repairToolsPerSelectionBoxCache { get; set; } = [];

    protected bool breakBitsWithNoDurabiltiyOnDetaching { get; set; } = true;

    protected Dictionary<string, string> previousLayerWildcardMatchesCache { get; set; } = [];



    public override bool TryEarlyLoadCollectibleMappings(IWorldAccessor worldForCollectibleResolve, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, bool resolveImports, EntityProperties entityProperties, JsonObject behaviorConfig)
    {
        loadSlotConfigs(behaviorConfig, out WearableBitSlotConfig[] wearableSlots, out string[] layers, out int stackDepth);

        inventory = new InventoryGeneric(wearableSlots.Length, InventoryClassName + "-EarlyLoad-" + entity.EntityId, entity.Api, (id, inv) => new ItemSlotWearable(inv, wearableSlots[id].ForCategoryCodes));
        loadInv();
        if (!inventory.Empty)
        {
            return base.TryEarlyLoadCollectibleMappings(worldForCollectibleResolve, oldBlockIdMapping, oldItemIdMapping, resolveImports, entityProperties, behaviorConfig);
        }
        return true;
    }

    public override void Initialize(EntityProperties properties, JsonObject attributes)
    {
        Api = entity.World.Api;

        string? combinedItemTypeStr = attributes["combinedItemType"]?.AsString();
        if (combinedItemTypeStr != null)
        {
            combinedItemType = combinedItemTypeStr;
        }
        Dictionary<string, string[]>? combinedItemTypesBySlotsByStr = attributes["combinedItemTypesBySlots"].AsObject<Dictionary<string, string[]>>();
        if (combinedItemTypesBySlotsByStr != null)
        {
            combinedItemTypesForSlots = combinedItemTypesBySlotsByStr.ToDictionary(entry => new AssetLocation(entry.Key), entry => entry.Value);
        }
        durabilityColors = attributes["durabilityColors"].AsObject(durabilityColors);

        loadSlotConfigs(attributes);

        if (WearableSlots == null) throw new InvalidOperationException("Failed to initialize WearableSlots in EntityBehaviorWearablesCraftingStand.Initialize");

        inventory = new InventoryGeneric(WearableSlots.Length, InventoryClassName + "-" + entity.EntityId, entity.Api, (id, inv) => new ItemSlotWearable(inv, WearableSlots[id].ForCategoryCodes));
        loadInv();

        redistibuteItemsOnStackDepthChange();

        entity.WatchedAttributes.RegisterModifiedListener("wearablesInv", onWearablesModified);
        Dictionary<string, string[]> modifiers = attributes["modifiers"].AsObject<Dictionary<string, string[]>>() ?? [];
        ActionsRequiringTools = attributes["actionsRequiringTools"].AsObject(ActionsRequiringTools) ?? ActionsRequiringTools;

        ActionsModifiers = modifiers.ToDictionary(entry => entry.Key, entry => entry.Value.Select(value => Enum.Parse<EnumModifierKey>(value, ignoreCase: true)).ToHashSet());

        skipToolsInInteractionHelpInSurvival = attributes["skipToolsInInteractionHelpInSurvival"].AsObject<TagSet>();

        breakBitsWithNoDurabiltiyOnDetaching = attributes["breakBitsWithNoDurabiltiyOnDetaching"].AsBool(breakBitsWithNoDurabiltiyOnDetaching);

        base.Initialize(properties, attributes);
    }

    public override void OnInteract(EntityAgent byEntity, ItemSlot itemslot, Vec3d hitPosition, EnumInteractMode mode, ref EnumHandling handled)
    {
        if (mode == EnumInteractMode.Attack || inventory == null)
        {
            base.OnInteract(byEntity, itemslot, hitPosition, mode, ref handled);
            return;
        }

        List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots = getInteractedSlots(byEntity);
        List<(ItemSlot slot, WearableBitSlotConfig config)> extraSlots = getExtraSlots(interactedSlots);
        interactedSlots.AddRange(extraSlots);

        bool slotsLocked = isSlotLocked(interactedSlots.Select(entry => entry.config.Code).ToArray());
        bool allSlotsForResultingItemAreEmpty = areAllSlotsForResultingItemEmpty(interactedSlots.Select(entry => entry.config.Code).ToArray());
        bool interactedSlotsEmpty = interactedSlots.Count == 0 || !interactedSlots.Any(entry => !entry.slot.Empty);
        getOuterOccupiedSlot(interactedSlots, out ItemSlot? outerOccupiedSlot, out WearableBitSlotConfig? outerOccupiedSlotConfig, this);

        // NONE
        if (itemslot.Empty && interactedSlotsEmpty && !slotsLocked)
        {
            base.OnInteract(byEntity, itemslot, hitPosition, mode, ref handled);
            return;
        }

        handled = EnumHandling.PreventSubsequent;

        // UNLOCK
        bool correctModifier = checkModifiers("Unlock", byEntity, out bool requiresTool);
        IArmorUnlockTool? unlockTool = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IArmorUnlockTool>();
        if (slotsLocked && correctModifier && unlockTool != null && unlockTool.CanUnlock(itemslot, interactedSlots.Select(entry => entry.slot), byEntity, this))
        {
            unlockSlots(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }

        // COMBINE
        correctModifier = checkModifiers("Combine", byEntity, out requiresTool);
        if (correctModifier && !requiresTool && haveBitsToCombine(interactedSlots, byEntity))
        {
            combine(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }
        else
        {
            IArmorCombinationTool? combinationTool = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IArmorCombinationTool>();
            if (correctModifier && combinationTool != null && haveBitsToCombine(interactedSlots, byEntity) && combinationTool.CanCombine(itemslot, inventory.Where(slot => !slot.Empty), byEntity, this))
            {
                combine(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
                return;
            }
        }

        // REPAIR
        correctModifier = checkModifiers("Repair", byEntity, out requiresTool);
        IArmorRepairTool? repairTool = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IArmorRepairTool>();
        if (correctModifier && repairTool != null)
        {
            if (repairTool.CanRepair(itemslot, interactedSlots.Select(entry => entry.slot), byEntity, this))
            {
                repair(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
                return;
            }
            else
            {
                string? cantRepairReason = repairTool.CantRepairErrorMessage(itemslot, interactedSlots.Select(entry => entry.slot), byEntity, this);

                if (cantRepairReason != null && byEntity.Api is ICoreClientAPI clientApi)
                {
                    clientApi.TriggerIngameError(this, "cantrepairerrormessage", cantRepairReason);
                }
            }
        }

        // FLIP SHAPE
        correctModifier = checkModifiers("CycleVariant", byEntity, out requiresTool);
        if (correctModifier && !requiresTool && outerOccupiedSlotConfig != null)
        {
            cycleVariant(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }
        else
        {
            IArmorVariantFlipperTool? flipperTool = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IArmorVariantFlipperTool>();
            if (correctModifier && flipperTool != null && outerOccupiedSlotConfig != null && flipperTool.CanFlipVariant(itemslot, interactedSlots[^1].slot, byEntity, outerOccupiedSlotConfig, this))
            {
                cycleVariant(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
                return;
            }
        }

        // UNCOMBINE
        correctModifier = checkModifiers("Uncombine", byEntity, out requiresTool);
        if (allSlotsForResultingItemAreEmpty && correctModifier && itemslot.Itemstack?.Collectible.GetCollectibleInterface<ICombinedWearable>() != null)
        {
            AssetLocation combinedItemCode = itemslot.Itemstack.Collectible.Code;
            IEnumerable<string> clickedSlots = interactedSlots.Select(entry => entry.config.Code);

            if (combinedItemTypesForSlots.TryGetValue(combinedItemCode, out string[]? allowedSlots) && clickedSlots.Intersect(allowedSlots).Any())
            {
                uncombine(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);

                if (ActionsRequiringTools.Contains("Unlock"))
                {
                    lockSlots(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
                }

                return;
            }
        }


        // DETACH PIECE
        correctModifier = checkModifiers("Detach", byEntity, out requiresTool);
        if (!slotsLocked && correctModifier && !requiresTool)
        {
            detach(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }
        else
        {
            IArmorDisassemblyTool? disassemblyTool = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IArmorDisassemblyTool>();
            if (!slotsLocked && correctModifier && disassemblyTool != null && outerOccupiedSlot != null && outerOccupiedSlotConfig != null && disassemblyTool.CanDisassemble(itemslot, outerOccupiedSlot, byEntity, outerOccupiedSlotConfig, this))
            {
                detach(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
                return;
            }
        }

        // ATTACH PIECE
        correctModifier = checkModifiers("Attach", byEntity, out requiresTool);
        if (!slotsLocked && correctModifier && !itemslot.Empty)
        {
            if (byEntity.ActiveHandItemSlot is ItemSlot activeSlot && activeSlot.Itemstack != null)
            {
                List<string> cantAttachErrors = [];
                int selectionBoxIndex = getSelectionBoxIndex(byEntity);
                int slotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);
                int suitableLayerIndex = getSuitableLayer(activeSlot.Itemstack, slotIndex, this, cantAttachErrors);
                if (cantAttachErrors.Count > 0 && suitableLayerIndex < 0)
                {
                    StringBuilder infotext = new();
                    foreach (string error in cantAttachErrors.Distinct())
                    {
                        infotext.AppendLine(Lang.Get(error));
                    }
                    (byEntity.Api as ICoreClientAPI)?.TriggerIngameError(null, null, infotext.ToString());
                }
            }

            attach(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }

        // COMBINE WHEN LOCKED
        correctModifier = checkModifiers("Combine", byEntity, out requiresTool);
        if (correctModifier && slotsLocked && haveBitsToCombine(interactedSlots, byEntity))
        {
            combine(byEntity, itemslot, hitPosition, mode, false, interactedSlots);
            unlockSlots(byEntity, itemslot, hitPosition, mode, requiresTool, interactedSlots);
            return;
        }

        // PASS THROUGH
        handled = EnumHandling.PassThrough;
        base.OnInteract(byEntity, itemslot, hitPosition, mode, ref handled);
    }

    public override void OnEntityDespawn(EntityDespawnData despawn)
    {
        if (inventory != null)
        {
            for (int slotIndex = 0; slotIndex < inventory.Count; slotIndex++)
            {
                ItemSlot slot = inventory[slotIndex];
                IAttachedInteractions? attachedInteractions = slot.Itemstack?.Collectible.GetCollectibleInterface<IAttachedInteractions>();
                attachedInteractions?.OnEntityDespawn(slot, slotIndex, entity, despawn);
            }
        }

        base.OnEntityDespawn(despawn);
    }



    public override void OnReceivedClientPacket(IServerPlayer player, int packetId, SerializedData packetData, ref EnumHandling handled, ref Entity.CachedAccessPerms perms)
    {
        if (inventory == null) return;

        for (int slotIndex = 0; slotIndex < inventory.Count; slotIndex++)
        {
            ItemSlot? slot = inventory[slotIndex];
            IAttachedInteractions? attachedInteractions = slot.Itemstack?.Collectible.GetCollectibleInterface<IAttachedInteractions>();
            attachedInteractions?.OnReceivedClientPacket(slot, slotIndex, entity, player, packetId, packetData, ref handled, ref perms, storeInv);

            if (handled == EnumHandling.PreventSubsequent)
            {
                break;
            }
        }
    }

    public override void OnEntityDeath(DamageSource damageSourceForDeath)
    {
        if (inventory != null)
        {
            for (int slotIndex = 0; slotIndex < inventory.Count; slotIndex++)
            {
                ItemSlot slot = inventory[slotIndex];
                IAttachedInteractions? attachedInteractions = slot.Itemstack?.Collectible.GetCollectibleInterface<IAttachedInteractions>();
                attachedInteractions?.OnEntityDeath(slot, slotIndex, entity, damageSourceForDeath);
            }
        }

        base.OnEntityDeath(damageSourceForDeath);
    }

    public override bool TryGiveItemStack(ItemStack itemstack, ref EnumHandling handling)
    {
        if (inventory == null) return false;

        int index = 0;
        DummySlot sourceslot = new(itemstack);
        foreach (ItemSlot? slot in inventory)
        {
            ItemSlot? targetSlot = getSlotFromSelectionBoxIndex(index);
            if (targetSlot != null && tryAttach(sourceslot, index, null))
            {
                handling = EnumHandling.PreventDefault;
                return true;
            }

            index++;
        }

        return base.TryGiveItemStack(itemstack, ref handling);
    }

    public override string PropertyName() => "wearablescraftingstand";

    public virtual Vec3d? GetInteractionHelpPosition()
    {
        ICoreClientAPI? capi = entity.Api as ICoreClientAPI;

        if (capi?.World.Player.CurrentEntitySelection == null) return null;

        int selebox = capi.World.Player.CurrentEntitySelection.SelectionBoxIndex - 1;

        if (selebox < 0) return null;

        return entity.GetBehavior<EntityBehaviorSelectionBoxes>()?.GetCenterPosOfBox(selebox)?.Add(0, 0.2, 0);
    }

    public override WorldInteraction[]? GetInteractionHelp(IClientWorldAccessor world, EntitySelection es, IClientPlayer player, ref EnumHandling handled)
    {
        WorldInteraction[]? baseInteractions = base.GetInteractionHelp(world, es, player, ref handled);

        WorldInteraction[] armorInteractions = getArmorPiecesInteractions(world, es, player);

        if (baseInteractions != null && baseInteractions.Length > 0)
        {
            armorInteractions = armorInteractions.Concat(baseInteractions).ToArray();
        }

        return armorInteractions;
    }

    public override void GetInfoText(StringBuilder infotext)
    {
        base.GetInfoText(infotext);

        if ((Api as ICoreClientAPI)?.World?.Player?.Entity is not EntityPlayer player) return;

        List<(ItemSlot slot, WearableBitSlotConfig config)> slots = getInteractedSlots(player);

        if (slots.Count <= 0) return;

        List<string> cantAttachErrors = [];

        string? suitableLayer = null;
        if (Layers != null && player.ActiveHandItemSlot is ItemSlot activeSlot && activeSlot.Itemstack != null)
        {
            int selectionBoxIndex = getSelectionBoxIndex(player);
            int slotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);
            int suitableLayerIndex = getSuitableLayer(activeSlot.Itemstack, slotIndex, this, cantAttachErrors);
            if (suitableLayerIndex >= 0 && Layers.Length > suitableLayerIndex)
            {
                suitableLayer = Layers?[suitableLayerIndex];
            }
        }

        printOccupiedLayers(slots, suitableLayer, infotext);

        printStats(slots, infotext, player);

        if (Api is ICoreClientAPI capi && capi.Settings.Bool["extendedDebugInfo"] && cantAttachErrors.Count > 0 && suitableLayer == null)
        {
            infotext.AppendLineOnce();
            infotext.AppendLine();
            infotext.AppendLine("<font color=\"#bbbbbb\">" + Lang.Get("armorcraftingstand-error-cant-attach-bit-header") + "</font>");
            foreach (string error in cantAttachErrors.Distinct())
            {
                infotext.AppendLine("<font color=\"#bbbbbb\">  " + Lang.Get(error) + "</font>");
            }
            infotext.AppendLine();
        }
    }

    public virtual bool GetFirstSlotBy(string slotCode, string layerCode, [NotNullWhen(true)] out ItemSlot? slot, [NotNullWhen(true)] out WearableBitSlotConfig? config)
    {
        slot = null;
        config = null;

        if (WearableSlots == null || inventory == null) return false;

        for (int slotIndex = 0; slotIndex < WearableSlots.Length; slotIndex++)
        {
            WearableBitSlotConfig slotConfig = WearableSlots[slotIndex];

            if (slotConfig.Code == slotCode && slotConfig.Layer == layerCode)
            {
                config = slotConfig;
                slot = inventory[slotIndex];
                return true;
            }
        }

        return false;
    }

    public virtual bool CanAttach(ItemSlot itemslot, int selectionBoxIndex, EntityAgent? byEntity, out List<int>? extraOccupiedSelectionBoxes)
    {
        extraOccupiedSelectionBoxes = null;

        if (itemslot.Itemstack == null) return false;

        if (WearableSlots == null || inventory == null || Layers == null) return false;

        IAttachableToEntity? iatta = IAttachableToEntity.FromCollectible(itemslot.Itemstack.Collectible);
        if (iatta == null || !iatta.IsAttachable(entity, itemslot.Itemstack)) return false;

        int selectionBoxSlotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);

        if (selectionBoxSlotIndex < 0) return false;

        extraOccupiedSelectionBoxes = [];

        ItemSlot? targetSlot = getSuitableSlot(itemslot, selectionBoxSlotIndex, out int slotIndex, this, extraOccupiedSlots: extraOccupiedSelectionBoxes);

        bool locked = isSlotLocked(extraOccupiedSelectionBoxes.Select(index => WearableSlots[index].Code).ToArray());

        extraOccupiedSelectionBoxes = extraOccupiedSelectionBoxes.Select(getSelectionBoxIndexFromSlotIndex).ToList();

        return targetSlot != null && !locked;
    }



    protected virtual void loadSlotConfigs(JsonObject attributes)
    {
        loadSlotConfigs(attributes, out WearableBitSlotConfig[] wearableSlots, out string[] layers, out int stackDepth);

        WearableSlots = wearableSlots;
        Layers = layers;
        this.stackDepth = stackDepth;
    }

    protected virtual void loadSlotConfigs(JsonObject attributes, out WearableBitSlotConfig[] wearableSlots, out string[] layers, out int stackDepth)
    {
        wearableSlots = attributes["wearableSlots"].AsObject<WearableBitSlotConfig[]>() ?? [];
        layers = attributes["layers"].AsObject<string[]>() ?? [];
        int defaultBitCoverage = attributes["defaultBitCoverage"]?.AsInt(1) ?? 1;
        Dictionary<string, int> bitCoverageBySlotCode = attributes["bitCoverageBySlotCode"]?.AsObject<Dictionary<string, int>>([]) ?? [];
        stackDepth = layers.Length;

        List<WearableBitSlotConfig> configs = [];
        for (int i = 0; i < wearableSlots.Length; i++)
        {
            for (int j = 0; j < stackDepth; j++)
            {
                configs.Add((WearableBitSlotConfig)wearableSlots[i].Clone());
            }
        }
        wearableSlots = configs.ToArray();

        for (int i = 0; i < wearableSlots.Length; i++)
        {
            if (!bitCoverageBySlotCode.TryGetValue(wearableSlots[i].Code, out int coverage))
            {
                coverage = defaultBitCoverage;
            }

            wearableSlots[i].Coverage = coverage;
            wearableSlots[i].Layer = layers[i % stackDepth];
        }
    }

    protected virtual void redistibuteItemsOnStackDepthChange()
    {
        if (inventory == null || WearableSlots == null) return;

        int previousStackDepth = entity.WatchedAttributes.GetAsInt("previousStackDepth", stackDepth);

        if (previousStackDepth == stackDepth) return;

        entity.WatchedAttributes.SetInt("previousStackDepth", stackDepth);

        int totalNumberOfSlots = WearableSlots.Length;
        int previousTotal = totalNumberOfSlots * previousStackDepth / stackDepth;
        Dictionary<int, ItemStack> contentsByNewSlotIndex = [];
        for (int slotIndex = 0; slotIndex < inventory.Count; slotIndex++)
        {
            ItemSlot slot = inventory[slotIndex];
            if (slot.Empty) continue;

            int oldLayer = slotIndex % previousStackDepth;
            int oldSlot = slotIndex / previousStackDepth;

            if (oldLayer >= stackDepth)
            {
                Api.World.SpawnItemEntity(slot.TakeOutWhole(), entity.Pos.AsBlockPos);
                continue;
            }

            int newIndex = oldSlot * stackDepth + oldLayer;

            contentsByNewSlotIndex.Add(newIndex, slot.TakeOutWhole());
            slot.MarkDirty();
        }

        foreach ((int slotIndex, ItemStack stack) in contentsByNewSlotIndex)
        {
            inventory[slotIndex].Itemstack = stack;
            inventory[slotIndex].MarkDirty();
        }
    }

    protected virtual ItemStack? combineBits(bool consumecombineditems, string slotCode, EntityAgent byEntity)
    {
        if (WearableSlots == null || inventory == null || Layers == null) return null;

        AssetLocation? resultItemCode = combinedItemType;
        string[]? slotsToProcess = null;
        foreach ((AssetLocation itemCode, string[] slots) in combinedItemTypesForSlots)
        {
            if (!slots.Contains(slotCode)) continue;

            resultItemCode = itemCode;
            slotsToProcess = slots;
        }

        if (resultItemCode == null) return null;

        List<int> slotIndexes = [];
        for (int slotIndex = 0; slotIndex < WearableSlots.Length; slotIndex++)
        {
            string pieceSlotCode = WearableSlots[slotIndex].Code;
            if (slotsToProcess == null || slotsToProcess.Contains(pieceSlotCode))
            {
                slotIndexes.Add(slotIndex);
            }
        }

        JsonItemStack jsonStack = new()
        {
            Code = resultItemCode,
            Type = EnumItemClass.Item
        };

        jsonStack.Resolve(Api.World, "EntityBehaviorStackableAccessories.CombinePieces");

        ItemStack? carrier = jsonStack.ResolvedItemstack;

        ICombinedWearable? combined = carrier?.Collectible.GetCollectibleInterface<ICombinedWearable>();

        if (carrier == null || combined == null) return null;

        combined.CombineBits(carrier, this, byEntity, slotIndexes, consumecombineditems);

        return carrier;
    }

    protected virtual int getSelectionBoxIndex(EntityAgent byEntity)
    {
        return (byEntity as EntityPlayer)?.EntitySelection?.SelectionBoxIndex - 1 ?? -1;
    }

    protected virtual bool checkModifiers(string action, EntityAgent byEntity, out bool requiresTool)
    {
        requiresTool = false;

        if (!ActionsModifiers.TryGetValue(action, out HashSet<EnumModifierKey>? modifiers)) return true;

        requiresTool = ActionsRequiringTools.Contains(action);

        if (modifiers.Contains(EnumModifierKey.CTRL) && !byEntity.Controls.CtrlKey) return false;

        if (modifiers.Contains(EnumModifierKey.SHIFT) && !byEntity.Controls.ShiftKey) return false;

        // if (modifiers.Contains(EnumModifierKey.ALT) && !byEntity.Controls. ??? ) return false; // Not supported, because is missing from entity controls

        return true;
    }

    protected virtual List<(ItemSlot slot, WearableBitSlotConfig config)> getInteractedSlots(EntityAgent byEntity)
    {
        if (inventory == null || WearableSlots == null) return [];

        int selectionBoxIndex = getSelectionBoxIndex(byEntity);
        if (selectionBoxIndex < 0) return [];

        int slotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);
        slotIndex = (slotIndex / stackDepth) * stackDepth;

        List<(ItemSlot slot, WearableBitSlotConfig config)> slots = [];
        for (int i = slotIndex; i < slotIndex + stackDepth; i++)
        {
            slots.Add((inventory[i], WearableSlots[i]));
        }

        return slots;
    }

    protected virtual List<(ItemSlot slot, WearableBitSlotConfig config)> getExtraSlots(List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        if (WearableSlots == null || inventory == null) return [];

        IEnumerable<string> layers = interactedSlots.Select(entry => entry.config.Layer).Distinct();
        IEnumerable<ItemSlot> skipInteractedSlots = interactedSlots.Select(entry => entry.slot);

        List<(ItemSlot slot, WearableBitSlotConfig config)> result = [];

        foreach (string layer in layers)
        {
            IEnumerable<string> interactedSlotCodes = interactedSlots
                .Where(entry => entry.config.Layer == layer)
                .Select(entry => entry.config.Code);

            for (int slotIndex = 0; slotIndex < WearableSlots.Length; slotIndex++)
            {
                WearableBitSlotConfig config = WearableSlots[slotIndex];
                ItemSlot slot = inventory[slotIndex];

                if (config.Layer != layer || slot.Empty || !layers.Contains(config.Layer) || skipInteractedSlots.Contains(slot)) continue;

                IEnumerable<string> extraSlots = getBitExtraSlots(slot.Itemstack, config.Code);

                if (extraSlots.Intersect(interactedSlotCodes).Any())
                {
                    result.Add((slot, config));
                }
            }
        }

        return result;
    }

    protected virtual void cycleVariant(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        getOuterOccupiedSlot(interactedSlots, out ItemSlot? outerOccupiedSlot, out WearableBitSlotConfig? config, this);
        if (outerOccupiedSlot == null || config == null) return;

        if (useTool)
        {
            IArmorVariantFlipperTool? tool = toolSlot.Itemstack?.Collectible?.GetCollectibleInterface<IArmorVariantFlipperTool>();
            if (tool == null) return;
            tool.FlipVariant(toolSlot, outerOccupiedSlot, byEntity, config, this);
        }
        else
        {
            CollectibleBehaviorArmorShapeVariantFlipperTool.FlipBitVariant(outerOccupiedSlot, byEntity, config, this);
        }

        onAttachmentToggled(byEntity, toolSlot);
    }

    protected virtual void attach(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        int selectionBoxIndex = getSelectionBoxIndex(byEntity);

        if (selectionBoxIndex < 0) return;

        if (tryAttach(toolSlot, selectionBoxIndex, byEntity))
        {
            onAttachmentToggled(byEntity, toolSlot);
        }
    }

    protected virtual void detach(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        getOuterOccupiedSlot(interactedSlots, out ItemSlot? outerOccupiedSlot, out WearableBitSlotConfig? config, this);

        if (outerOccupiedSlot == null || inventory == null) return;

        int slotIndex = inventory.GetSlotId(outerOccupiedSlot);
        int selectionBoxIndex = getSelectionBoxIndexFromSlotIndex(slotIndex);

        if (selectionBoxIndex < 0) return;

        if (useTool)
        {
            IArmorDisassemblyTool? disassemblyTool = toolSlot.Itemstack?.Collectible.GetCollectibleInterface<IArmorDisassemblyTool>();

            if (disassemblyTool == null || outerOccupiedSlot == null || config == null) return;

            disassemblyTool.OnBeforeDisassembled(toolSlot, outerOccupiedSlot, byEntity, config, this);
        }

        if (tryRemoveAttachment(byEntity, selectionBoxIndex))
        {
            onAttachmentToggled(byEntity, toolSlot);
        }
    }

    protected virtual void combine(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        IArmorCombinationTool? combinationTool = toolSlot.Itemstack?.Collectible.GetCollectibleInterface<IArmorCombinationTool>();

        if ((useTool && combinationTool == null) || inventory == null || WearableSlots == null) return;

        combinationTool?.OnBeforeCombined(toolSlot, inventory.Where(slot => !slot.Empty), byEntity, this);

        int selectionBoxIndex = getSelectionBoxIndex(byEntity);

        if (selectionBoxIndex < 0) return;

        int slotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);

        if (slotIndex < 0) return;

        WearableSlotConfig slotConfig = WearableSlots[slotIndex];
        bool consumecombineditems = combinationTool?.ShouldConsumeArmorbits(toolSlot, inventory, byEntity, this) ?? true;
        ItemStack? combined = combineBits(consumecombineditems, slotConfig.Code, byEntity);

        if (combined == null) return;

        DummySlot slotForCombined = new(combined);

        combinationTool?.OnAfterCombined(toolSlot, slotForCombined, byEntity, this);

        if (slotForCombined.Itemstack == null) return;

        if (!byEntity.TryGiveItemStack(slotForCombined.Itemstack))
        {
            Api.World.SpawnItemEntity(slotForCombined.Itemstack, byEntity.Pos.AsBlockPos);
        }
    }

    protected virtual void uncombine(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        ICombinedWearable? combinedBehavior = toolSlot.Itemstack?.Collectible.GetCollectibleInterface<ICombinedWearable>();
        if (combinedBehavior == null || toolSlot.Itemstack == null) return;

        combinedBehavior.UncombineBits(toolSlot.Itemstack, this, byEntity);

        dropAllInvalidBits(byEntity);

        toolSlot.TakeOutWhole();
        toolSlot.MarkDirty();
    }

    protected virtual void repair(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        IArmorRepairTool? repairTool = toolSlot.Itemstack?.Collectible.GetCollectibleInterface<IArmorRepairTool>();

        if (repairTool == null) return;

        repairTool.Repair(toolSlot, interactedSlots.Select(entry => entry.slot), byEntity, this);
    }

    protected virtual void unlockSlots(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        string[] codesToUnlock = interactedSlots
            .Select(entry => entry.config.Code)
            .SelectMany(getSlotsForResultingItem)
            .Distinct()
            .ToArray();

        unlockSlotCodes(codesToUnlock);
    }

    protected virtual void lockSlots(EntityAgent byEntity, ItemSlot toolSlot, Vec3d hitPosition, EnumInteractMode mode, bool useTool, List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots)
    {
        string[] codesToLock = interactedSlots
            .Select(entry => entry.config.Code)
            .SelectMany(getSlotsForResultingItem)
            .Distinct()
            .ToArray();

        lockSlotCodes(codesToLock);
    }

    protected virtual bool isSlotLocked(params string[] slotCodes)
    {
        return getLockedSlotCodes().Intersect(slotCodes).Any();
    }

    protected virtual bool areAllSlotsForResultingItemEmpty(params string[] slotCodes)
    {
        return slotCodes.SelectMany(getSlotsForResultingItem).Distinct().All(areAllLayersInSlotEmpty);
    }

    protected virtual bool areAllLayersInSlotEmpty(string slotCode)
    {
        if (WearableSlots == null || inventory == null) return false;

        for (int slotIndex = 0; slotIndex < WearableSlots.Length; slotIndex++)
        {
            if (WearableSlots[slotIndex].Code != slotCode) continue;

            if (!inventory[slotIndex].Empty) return false;
        }

        return true;
    }

    protected virtual string[] getSlotsForResultingItem(string slotCode)
    {
        return combinedItemTypesForSlots.Values.FirstOrDefault(entry => entry.Contains(slotCode)) ?? [];
    }

    protected virtual string[] getLockedSlotCodes()
    {
        return entity.WatchedAttributes.GetStringArray("lockedSlots") ?? [];
    }

    protected virtual void lockSlotCodes(string[] slotCodes)
    {
        string[] lockedSlots = getLockedSlotCodes()
            .Append(slotCodes)
            .Distinct()
            .ToArray();

        entity.WatchedAttributes.SetStringArray("lockedSlots", lockedSlots);
        entity.WatchedAttributes.MarkPathDirty("lockedSlots");
    }

    protected virtual void unlockSlotCodes(string[] slotCodes)
    {
        string[] lockedSlots = getLockedSlotCodes()
            .Except(slotCodes)
            .ToArray();

        entity.WatchedAttributes.SetStringArray("lockedSlots", lockedSlots);
        entity.WatchedAttributes.MarkPathDirty("lockedSlots");
    }

    protected virtual void onWearablesModified()
    {
        loadInv();
        entity.MarkShapeModified();
        attachableBitsPerSelectionBoxCache?.Clear();
        repairToolsPerSelectionBoxCache?.Clear();
    }

    protected virtual void onAttachmentToggled(EntityAgent byEntity, ItemSlot toolSlot)
    {
        attachableBitsPerSelectionBoxCache?.Clear();
        repairToolsPerSelectionBoxCache?.Clear();

        SoundAttributes sound = toolSlot.Itemstack?.Block?.Sounds.Place ?? GlobalConstants.DefaultBuildSound;
        Api.World.PlaySoundAt(sound, entity, (byEntity as EntityPlayer)?.Player);
        entity.MarkShapeModified();
        entity.World.BlockAccessor.GetChunkAtBlockPos(entity.Pos.AsBlockPos).MarkModified();
    }

    protected virtual bool tryRemoveAttachment(EntityAgent byEntity, int selectionBoxIndex)
    {
        if (WearableSlots == null || inventory == null || Layers == null) return false;

        int slotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);

        if (slotIndex < 0) return false;

        slotIndex = (slotIndex / stackDepth) * stackDepth;
        ItemSlot slot = inventory[slotIndex + stackDepth - 1];
        if (slot.Empty)
        {
            for (int i = slotIndex + stackDepth - 1; i >= slotIndex; i--)
            {
                if (slot.Empty)
                {
                    slot = inventory[i];
                }
            }
        }

        if (tryDetachAndGiveBit(slot, slotIndex, byEntity))
        {
            dropAllInvalidBits(byEntity);

            CollectibleBehaviorArmorShapeVariantFlipperTool.FlipAllInvalid(this);

            storeInv();
            return true;
        }

        return false;
    }

    protected virtual bool tryDetachAndGiveBit(ItemSlot bitSlot, int slotIndex, EntityAgent toEntity)
    {
        if (bitSlot.Empty) return false;

        IAttachedInteractions? attachedInteractable = bitSlot.Itemstack.Collectible.GetCollectibleInterface<IAttachedInteractions>();
        if (attachedInteractable?.OnTryDetach(bitSlot, slotIndex, entity) == false)
        {
            return false;
        }

        bool wasEmptyAlready = bitSlot.StackSize == 0;

        IAttachedListener? attachedListener = bitSlot.Itemstack.Collectible.GetCollectibleInterface<IAttachedListener>();
        attachedListener?.OnDetached(bitSlot, slotIndex, entity, toEntity);

        CollectibleBehaviorArmorTextureVariantFlipperTool.Unflip(bitSlot);
        CollectibleBehaviorArmorShapeVariantFlipperTool.Unflip(bitSlot);

        if (breakBitsWithNoDurabiltiyOnDetaching)
        {
            int durability = bitSlot.Itemstack.Collectible.GetRemainingDurability(bitSlot.Itemstack);
            int maxDurability = bitSlot.Itemstack.Collectible.GetMaxDurability(bitSlot.Itemstack);

            if (maxDurability > 0 && durability <= 0)
            {
                string stackEntry = bitSlot.Itemstack.ToString();

                bitSlot.Itemstack.Collectible.DamageItem(toEntity.Api.World, toEntity, bitSlot);
                if (Api.Side == EnumAppSide.Server && !wasEmptyAlready)
                {
                    Api.World.Logger.Audit("{0} removed from a {1} at {2}, slot {4}: {3}", toEntity.GetName(), entity.Code.ToShortString(), entity.Pos.AsBlockPos, stackEntry, slotIndex);
                }

                return true;
            }
        }

        ItemStack bitStack = bitSlot.TakeOutWhole();

        if (Api.Side == EnumAppSide.Server && !wasEmptyAlready)
        {
            Api.World.Logger.Audit("{0} removed from a {1} at {2}, slot {4}: {3}", toEntity.GetName(), entity.Code.ToShortString(), entity.Pos.AsBlockPos, bitStack.ToString(), slotIndex);
        }

        bool playerInCreativeMode = toEntity is EntityPlayer player && player.Player?.WorldData.CurrentGameMode == EnumGameMode.Creative;

        if (!playerInCreativeMode && !wasEmptyAlready)
        {
            if (!toEntity.TryGiveItemStack(bitStack))
            {
                toEntity.Api?.World.SpawnItemEntity(bitStack, toEntity.Pos.AsBlockPos);
            }
        }

        bitSlot.Itemstack = null;

        return true;
    }

    protected virtual bool tryAttach(ItemSlot itemslot, int selectionBoxIndex, EntityAgent? byEntity)
    {
        if (itemslot.Itemstack == null) return false;
        if (selectionBoxIndex < 0) return false;
        if (WearableSlots == null || inventory == null || Layers == null) return false;

        IAttachableToEntity? attachableItem = IAttachableToEntity.FromCollectible(itemslot.Itemstack.Collectible);
        if (attachableItem == null || !attachableItem.IsAttachable(entity, itemslot.Itemstack)) return false;

        int selectionBoxSlotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);

        if (selectionBoxSlotIndex < 0) return false;

        List<string> cantAttachErrors = [];
        ItemSlot? targetSlot = getSuitableSlot(itemslot, selectionBoxSlotIndex, out int slotIndex, this, cantAttachErrors);

        if (targetSlot == null)
        {
            if (cantAttachErrors.Count > 0)
            {
                StringBuilder infotext = new();
                foreach (string error in cantAttachErrors.Distinct())
                {
                    infotext.AppendLine(Lang.Get(error));
                    break; // lets display only first layer error
                }
                (byEntity?.Api as ICoreClientAPI)?.TriggerIngameError(null, null, infotext.ToString());
            }

            return false;
        }

        WearableBitSlotConfig slotConfig = WearableSlots[slotIndex];

        string? code = attachableItem.GetCategoryCode(itemslot.Itemstack);

        EntityBehaviorSeatable? seatableEntity = entity.GetBehavior<EntityBehaviorSeatable>();
        if (seatableEntity != null)
        {
            int seatIndex = seatableEntity.SeatConfigs.IndexOf(x => x.SelectionBox == slotConfig.AttachmentPointCode);
            if (seatIndex > -1 && seatableEntity.Seats[seatIndex].Passenger != null)
            {
                if (Api is ICoreClientAPI capi)
                {
                    capi.TriggerIngameError(this, "alreadyoccupied", Lang.Get("mount-interact-alreadyoccupied"));
                }
                return false;
            }
        }

        if (!slotConfig.CanHold(code)) return false;
        if (!targetSlot.Empty) return false;

        if (attachableItem.RequiresBehindSlots > 0)
        {
            if (slotConfig.BehindSlots.Length < attachableItem.RequiresBehindSlots)
            {
                (entity.World.Api as ICoreClientAPI)?.TriggerIngameError(this, "notenoughspace", Lang.Get("mount-interact-requiresbehindslots", attachableItem.RequiresBehindSlots));
                return false;
            }

            int behindSlotIndex = WearableSlots.IndexOf(sc => sc.Code == slotConfig.BehindSlots[0]);
            if (behindSlotIndex >= 0)
            {
                ItemSlot slot = inventory[behindSlotIndex];
                if (!slot.Empty)
                {
                    (entity.World.Api as ICoreClientAPI)?.TriggerIngameError(this, "alreadyoccupied", Lang.Get("mount-interact-alreadyoccupiedbehind", attachableItem.RequiresBehindSlots + 1));
                    return false;
                }
            }
        }

        int inFrontSlotIndex = WearableSlots.IndexOf(config => config.BehindSlots?.Contains(slotConfig.Code) == true);
        if (inFrontSlotIndex >= 0)
        {
            ItemSlot inFrontSlot = inventory[inFrontSlotIndex];
            if (!inFrontSlot.Empty)
            {
                IAttachableToEntity? attachableItemToFrontSlot = IAttachableToEntity.FromCollectible(inFrontSlot.Itemstack.Collectible);
                if (attachableItemToFrontSlot?.RequiresBehindSlots > 0)
                {
                    (entity.World.Api as ICoreClientAPI)?.TriggerIngameError(this, "alreadyoccupied", Lang.Get("mount-interact-alreadyoccupiedinfront", attachableItem.RequiresBehindSlots));
                    return false;
                }
            }
        }

        EntityBehaviorOwnable? ownableEntity = entity.GetBehavior<EntityBehaviorOwnable>();
        if (ownableEntity != null && !ownableEntity.IsOwner(byEntity))
        {
            (entity.World.Api as ICoreClientAPI)?.TriggerIngameError(this, "requiersownership", Lang.Get("mount-interact-requiresownership"));
            return false;
        }

        // Cannot attach something where a player already sits on
        if (seatableEntity?.Seats.FirstOrDefault(seat => seat.Config.AttachmentPointCode == slotConfig.AttachmentPointCode)?.Passenger != null) return false;

        IAttachedInteractions? attachInterctableItem = itemslot.Itemstack.Collectible.GetCollectibleInterface<IAttachedInteractions>();
        if (attachInterctableItem?.OnTryAttach(itemslot, slotIndex, entity) == false) return false;

        IAttachedListener? attachedListenerItem = itemslot.Itemstack?.Collectible.GetCollectibleInterface<IAttachedListener>();

        if (entity.World.Side == EnumAppSide.Server)
        {
            string auditLog = String.Format("{0} attached to a {1} at {2}, slot {4}: {3}", byEntity?.GetName(), entity.Code.ToShortString(), entity.Pos.AsBlockPos, itemslot.Itemstack?.ToString(), slotIndex);

            bool moved = false;
            if (byEntity is EntityPlayer player && player.Player?.WorldData.CurrentGameMode == EnumGameMode.Creative && itemslot.Itemstack != null)
            {
                ItemStack bitStack = itemslot.Itemstack.Clone();
                bitStack.StackSize = 1;
                DummySlot bitSlot = new(bitStack);

                moved = bitSlot.TryPutInto(entity.World, targetSlot) > 0;
            }
            else
            {
                moved = itemslot.TryPutInto(entity.World, targetSlot) > 0;
            }

            if (moved)
            {
                Api.World.Logger.Audit(auditLog);
                attachedListenerItem?.OnAttached(targetSlot, slotIndex, entity, byEntity);

                string slotCode = slotConfig.Code;
                string currentShapeVariantSlotCode = targetSlot.Itemstack?.Attributes?.GetString("shapeVariantType", "") ?? "";
                string currentTextureVariantSlotCode = targetSlot.Itemstack?.Attributes?.GetString("textureVariantType", "") ?? "";

                if (currentShapeVariantSlotCode != slotCode ||
                    currentShapeVariantSlotCode == "" ||
                    currentTextureVariantSlotCode == "" ||
                    slotCode != currentTextureVariantSlotCode)
                {
                    CollectibleBehaviorArmorTextureVariantFlipperTool.Unflip(targetSlot);
                    CollectibleBehaviorArmorShapeVariantFlipperTool.Unflip(targetSlot);
                }

                CollectibleBehaviorArmorShapeVariantFlipperTool.FlipAllInvalid(this, skipSlot: itemslot);

                CollectibleBehaviorArmorShapeVariantFlipperTool.TryFlipBitVariantToDefault(targetSlot, byEntity, slotConfig, this);
                CollectibleBehaviorArmorTextureVariantFlipperTool.TryFlipBitVariantToDefault(targetSlot, byEntity, slotConfig, this);

                storeInv();
            }

            return moved;
        }

        CollectibleBehaviorArmorShapeVariantFlipperTool.FlipAllInvalid(this, skipSlot: itemslot);

        return true;
    }

    protected virtual ItemSlot? getSlotFromSelectionBoxIndex(int boxIndex)
    {
        int index = getSlotIndexFromSelectionBoxIndex(boxIndex);
        if (index == -1) return null;
        return inventory?[index];
    }

    protected virtual int getSlotIndexFromSelectionBoxIndex(int boxIndex)
    {
        if (boxIndex < 0) return -1;

        EntityBehaviorSelectionBoxes? selectionBehavior = entity.GetBehavior<EntityBehaviorSelectionBoxes>();
        ArgumentNullException.ThrowIfNull(selectionBehavior);

        // Allow throwing if the index is out of bounds, since that shouldn't be happening
        string apCode = selectionBehavior.selectionBoxes[boxIndex].AttachPoint.Code;

        return WearableSlots.IndexOf(elem => elem.AttachmentPointCode == apCode);
    }

    protected virtual int getSelectionBoxIndexFromSlotIndex(int slotIndex)
    {
        if (slotIndex < 0 || WearableSlots == null) return -1;

        EntityBehaviorSelectionBoxes? selectionBehavior = entity.GetBehavior<EntityBehaviorSelectionBoxes>();
        ArgumentNullException.ThrowIfNull(selectionBehavior);

        // Allow throwing if the index is out of bounds, since that shouldn't be happening
        WearableBitSlotConfig config = WearableSlots[slotIndex];

        return selectionBehavior.selectionBoxes.IndexOf(elem => elem.AttachPoint.Code == config.AttachmentPointCode);
    }

    protected virtual ItemStack[] getAllBitsThatCanBeAttached(ICoreAPI api, int selectionBoxIndex, EntityAgent? byEntity)
    {
        if (attachableBitsPerSelectionBoxCache.TryGetValue(selectionBoxIndex, out ItemStack[]? attachableBits))
        {
            return attachableBits;
        }

        itemsThatCanBeAttached ??= api.World.Collectibles
            .Select(item => createInteractionStack(item, api.World))
            .Where(itemStack => IAttachableToEntity.FromCollectible(itemStack.Collectible)?.IsAttachable(entity, itemStack) == true)
            .Select(itemStack => new DummySlot(itemStack))
            .ToArray();

        attachableBits = itemsThatCanBeAttached
            .Where(itemSlot => CanAttach(itemSlot, selectionBoxIndex, byEntity, out _))
            .Select(itemSlot => itemSlot.Itemstack)
            .OfType<ItemStack>()
            .ToArray();

        attachableBitsPerSelectionBoxCache[selectionBoxIndex] = attachableBits;

        return attachableBits;
    }

    protected virtual ItemStack[] getAllToolsThatCanRepair(ICoreAPI api, int selectionBoxIndex, EntityAgent? byEntity, IEnumerable<ItemSlot> interactedSlots, bool creativeMode)
    {
        if (repairToolsPerSelectionBoxCache.TryGetValue(selectionBoxIndex, out ItemStack[]? repairTools))
        {
            return repairTools;
        }

        if (byEntity == null) return [];

        itemsThatCanReapir ??= api.World.Collectibles
            .Where(item => item.GetCollectibleInterface<IArmorRepairTool>() != null)
            .Where(item => creativeMode || !item.Tags.Overlaps(skipToolsInInteractionHelpInSurvival))
            .Select(item => createInteractionStack(item, api.World))
            .Select(itemStack => new DummySlot(itemStack))
            .ToArray();

        repairTools = itemsThatCanReapir
            .Where(slot => slot.Itemstack?.Collectible.GetCollectibleInterface<IArmorRepairTool>()?.CanRepair(slot, interactedSlots, byEntity, this) == true)
            .Select(itemSlot => itemSlot.Itemstack)
            .OfType<ItemStack>()
            .ToArray();

        repairToolsPerSelectionBoxCache[selectionBoxIndex] = repairTools;

        return repairTools;
    }

    protected virtual WorldInteraction[] getArmorPiecesInteractions(IClientWorldAccessor world, EntitySelection selection, IClientPlayer player)
    {
        if (inventory == null || player.Entity == null) return [];

        List<WorldInteraction> interactions = [];

        List<(ItemSlot slot, WearableBitSlotConfig config)> slots = getInteractedSlots(player.Entity);
        List<(ItemSlot slot, WearableBitSlotConfig config)> extraSlots = getExtraSlots(slots);

        bool slotsLocked = isSlotLocked(slots.Select(entry => entry.config.Code).ToArray());
        bool allSlotsForResultingItemAreEmpty = areAllSlotsForResultingItemEmpty(slots.Select(entry => entry.config.Code).ToArray());

        ItemSlot? suitableSlot = null;
        ItemSlot? activeSlot = player.Entity.ActiveHandItemSlot;
        int selectionBoxIndex = getSelectionBoxIndex(player.Entity);
        int slselectionBoxIndexSlotIndex = getSlotIndexFromSelectionBoxIndex(selectionBoxIndex);
        if (activeSlot != null && activeSlot.Itemstack != null)
        {
            suitableSlot = getSuitableSlot(activeSlot, slselectionBoxIndexSlotIndex, out _, this);
        }

        bool creativeMode = player.WorldData.CurrentGameMode == EnumGameMode.Creative;
        bool emptyPlayerHand = activeSlot?.Itemstack == null;

        foreach ((string action, HashSet<EnumModifierKey> modifiers) in ActionsModifiers)
        {
            ItemStack[]? tools = null;

            if (slotsLocked)
            {
                switch (action)
                {
                    case "Detach":
                    case "Attach":
                    case "Uncombine":
                        continue;
                }
            }
            else if (action == "Unlock")
            {
                continue;
            }

            if (!allSlotsForResultingItemAreEmpty)
            {
                switch (action)
                {
                    case "Uncombine":
                        continue;
                }
            }

            if (action == "Detach" && !slots.Any(entry => !entry.slot.Empty) && !extraSlots.Any(entry => !entry.slot.Empty))
            {
                continue;
            }

            if (action == "Combine" && slotsLocked)
            {
                WorldInteraction combineNoToolInteraction = new()
                {
                    MouseButton = EnumMouseButton.Right,
                    ActionLangCode = $"armorcraftingstand-action-withouttool-{action.ToLower()}",
                    HotKeyCodes = modifiers.Select(modifier => modifier.ToString().ToLower()).ToArray(),
                    Itemstacks = tools
                };

                interactions.Add(combineNoToolInteraction);
                continue;
            }

            if (action == "Combine" && !haveBitsToCombine(slots, player.Entity))
            {
                continue;
            }

            if (action == "CycleVariant" && !slots.Any(entry => !entry.slot.Empty))
            {
                continue;
            }

            if (action == "Repair" && !slots.Any(entry =>
                !entry.slot.Empty &&
                entry.slot.Itemstack.Collectible.GetMaxDurability(entry.slot.Itemstack) > 0 &&
                entry.slot.Itemstack.Collectible.GetRemainingDurability(entry.slot.Itemstack) < entry.slot.Itemstack.Collectible.GetMaxDurability(entry.slot.Itemstack)))
            {
                continue;
            }

            if (action == "Attach" && (emptyPlayerHand || suitableSlot == null))
            {
                tools = getAllBitsThatCanBeAttached(Api, selectionBoxIndex, player.Entity);
                if (tools.Length == 0)
                {
                    continue;
                }
            }

            if (action == "Repair")
            {
                bool canRepair = activeSlot?.Itemstack?.Collectible.GetCollectibleInterface<IArmorRepairTool>()?.CanRepair(activeSlot, slots.Select(entry => entry.slot), player.Entity, this) == true;

                if (!canRepair)
                {
                    tools = getAllToolsThatCanRepair(Api, selectionBoxIndex, player.Entity, slots.Select(entry => entry.slot), creativeMode);
                    if (tools.Length == 0)
                    {
                        continue;
                    }
                }
            }

            if (action == "Uncombine" && player.Entity.ActiveHandItemSlot?.Itemstack?.Collectible.GetCollectibleInterface<ICustomArmor>() == null)
            {
                continue;
            }

            if (action == "Uncombine")
            {
                AssetLocation? combinedItemCode = player.Entity.ActiveHandItemSlot?.Itemstack?.Collectible.Code;
                IEnumerable<string> clickedSlots = slots.Select(entry => entry.config.Code);

                if (combinedItemCode == null || !combinedItemTypesForSlots.TryGetValue(combinedItemCode, out string[]? allowedSlots) || !clickedSlots.Intersect(allowedSlots).Any())
                {
                    continue;
                }
            }

            string requiresTool = ActionsRequiringTools.Contains(action) ? "withtool" : "withouttool";

            if (ActionsRequiringTools.Contains(action))
            {
                switch (action)
                {
                    case "Combine":
                        tools = world.Items
                            .Where(item => item.GetCollectibleInterface<IArmorCombinationTool>() != null)
                            .Where(item => creativeMode || !item.Tags.Overlaps(skipToolsInInteractionHelpInSurvival))
                            .Select(item => createInteractionStack(item, world))
                            .ToArray();
                        break;
                    case "CycleVariant":
                        tools = world.Items
                            .Where(item => item.GetCollectibleInterface<IArmorVariantFlipperTool>() != null)
                            .Where(item => creativeMode || !item.Tags.Overlaps(skipToolsInInteractionHelpInSurvival))
                            .Select(item => createInteractionStack(item, world))
                            .ToArray();
                        break;
                    case "Detach":
                        tools = world.Items
                            .Where(item => item.GetCollectibleInterface<IArmorDisassemblyTool>() != null)
                            .Where(item => creativeMode || !item.Tags.Overlaps(skipToolsInInteractionHelpInSurvival))
                            .Select(item => createInteractionStack(item, world))
                            .ToArray();
                        break;
                    case "Unlock":
                        tools = world.Items
                            .Where(item => item.GetCollectibleInterface<IArmorUnlockTool>() != null)
                            .Where(item => creativeMode || !item.Tags.Overlaps(skipToolsInInteractionHelpInSurvival))
                            .Select(item => createInteractionStack(item, world))
                            .ToArray();
                        break;
                }
            }

            WorldInteraction interaction = new()
            {
                MouseButton = EnumMouseButton.Right,
                ActionLangCode = $"armorcraftingstand-action-{requiresTool}-{action.ToLower()}",
                HotKeyCodes = modifiers.Select(modifier => modifier.ToString().ToLower()).ToArray(),
                Itemstacks = tools
            };

            interactions.Add(interaction);
        }

        return interactions.ToArray();
    }

    protected static ItemStack createInteractionStack(CollectibleObject collectible, IWorldAccessor world)
    {
        ItemStack result = new(collectible, stacksize: 1);
        result.ResolveBlockOrItem(world);
        return result;
    }

    protected virtual string? getDurabiltiyFractionColor(float fraction)
    {
        float currentThreshold = 0;
        string? currentColor = null;

        foreach ((string? color, float threshold) in durabilityColors)
        {
            if (fraction < threshold && threshold > currentThreshold)
            {
                currentThreshold = fraction;
                currentColor = color;
            }
        }

        return currentColor;
    }

    protected static void getOuterOccupiedSlot(List<(ItemSlot slot, WearableBitSlotConfig config)> slots, out ItemSlot? outerOccupiedSlot, out WearableBitSlotConfig? config, ILayeredContainer container)
    {
        int outerSlotIndex = 0;
        outerOccupiedSlot = null;
        config = null;

        string[] layerCodes = container.GetLayerCodes();

        for (int i = slots.Count - 1; i >= 0; i--)
        {
            if (slots[i].slot.Empty) continue;
            
            int layerIndex = layerCodes.IndexOf(slots[i].config.Layer);

            if (layerIndex < outerSlotIndex) continue;
            outerSlotIndex = layerIndex;

            outerOccupiedSlot = slots[i].slot;
            config = slots[i].config;
        }
    }

    protected virtual void dropAllInvalidBits(EntityAgent byEntity)
    {
        HashSet<ItemSlot> dropSlots = getSlotsWithInvalidBits();
        HashSet<ItemSlot> skippedSlots = [];
        while (dropSlots.Any())
        {
            foreach (ItemSlot pieceSlot in dropSlots)
            {
                if (pieceSlot.Itemstack == null) continue;

                if (tryDetachAndGiveBit(pieceSlot, pieceSlot.Inventory.GetSlotId(pieceSlot), byEntity))
                {
                    pieceSlot.MarkDirty();
                }
                else
                {
                    skippedSlots.Add(pieceSlot);
                }
            }

            dropSlots = getSlotsWithInvalidBits().Except(skippedSlots).ToHashSet();
            skippedSlots.Clear();
        }
    }

    protected virtual HashSet<ItemSlot> getSlotsWithInvalidBits()
    {
        HashSet<ItemSlot> slotsToDrop = [];

        if (Inventory == null) return slotsToDrop;

        bool foundPieceToDrop = true;
        while (foundPieceToDrop)
        {
            foundPieceToDrop = false;

            foreach (ItemSlot slot in Inventory.Where(slot => !slotsToDrop.Contains(slot)))
            {
                ItemStack? piece = slot.Itemstack;
                if (piece == null) continue;

                int slotIndex = Inventory.GetSlotId(slot);

                slot.Itemstack = null;
                int layer = getSuitableLayer(piece, slotIndex, this);
                slot.Itemstack = piece;

                if (layer >= 0) continue;

                slotsToDrop.Add(slot);
                foundPieceToDrop = true;
            }
        }

        return slotsToDrop;
    }

    protected virtual ItemSlot? getSuitableSlot(ItemSlot itemslot, int selectionBoxIndexSlotIndex, out int slotIndex, ILayeredContainer container, List<string>? errors = null, List<int>? extraOccupiedSlots = null)
    {
        slotIndex = selectionBoxIndexSlotIndex;

        if (itemslot.Itemstack == null) return null;

        slotIndex -= selectionBoxIndexSlotIndex % container.GetLayerCodes().Length;

        int layerIndex = getSuitableLayer(itemslot.Itemstack, slotIndex, container, errors, extraOccupiedSlots);

        if (layerIndex < 0) return null;

        slotIndex += layerIndex;

        ItemSlot? suitableSlot = container.Inventory[slotIndex];

        if (suitableSlot == null) return null;

        if (!suitableSlot.CanHold(itemslot))
        {
            return null;
        }

        return suitableSlot;
    }

    protected virtual int getSuitableLayer(ItemStack bit, int slotIndex, ILayeredContainer container, List<string>? errors = null, List<int>? extraOccupiedSlotIndexes = null)
    {
        if (slotIndex < 0) return -1;

        string[] slotCodes = container.GetSlotCodes();
        string[] inventoryLayers = container.GetLayerCodes();
        WearableBitSlotConfig[] configs = container.GetSlotConfigs();
        int stackDepth = inventoryLayers.Length;

        if (slotCodes.Length <= slotIndex) return -1;

        string slotCode = slotCodes[slotIndex];

        JsonObject? attachableToEntityAttributes = bit.ItemAttributes?["attachableToEntity"];
        if (attachableToEntityAttributes == null) return -1;

        CollectibleBehaviorAttachableBit? requirementsProvider = bit.Collectible.GetCollectibleBehavior<CollectibleBehaviorAttachableBit>(true);
        if (requirementsProvider == null) return -1;

        AttachableBitRequirements requirements = requirementsProvider.GetRequirements(slotCode);


        if (requirements.AllowedSlots != null && requirements.AllowedSlots.Count > 0 && !requirements.AllowedSlots.Contains(slotCode))
        {
            errors?.Add(Lang.Get("armorcraftingstand-error-slot-is-not-allowed", Lang.Get($"armor-slot-{slotCode}")));
            return -1;
        }
        if (requirements.SkipSlots != null && requirements.SkipSlots.Count > 0 && requirements.SkipSlots.Contains(slotCode))
        {
            errors?.Add(Lang.Get("armorcraftingstand-error-slot-is-skipped", Lang.Get($"armor-slot-{slotCode}")));
            return -1;
        }

        int[]? layers = null;

        if (requirements.Layers != null)
        {
            layers = requirements.Layers
                .Select(code => inventoryLayers.IndexOf(code))
                .Where(index => index >= 0)
                .ToArray();
        }

        AssetLocation? previousLayerWildcard = null;
        if (requirements.PreviousLayerWildcard != null)
        {
            previousLayerWildcard = requirements.PreviousLayerWildcard;
        }

        string[] extraOccupiedSlots = (requirements.ExtraOccupiedSlots ?? []).Append(slotCode).ToArray();

        HashSet<int> slotsToOccupy = getInventoryIndexesToOccupy(slotCodes, inventoryLayers, extraOccupiedSlots);

        getOccupiedInventoryIndexesExtraSlots(slotCodes, container.Inventory, inventoryLayers, out Dictionary<int, int> extraSlotsMap, out HashSet<int> occupiedSlots);

        Dictionary<int, HashSet<int>> requiredSlotsByLayers = [];
        foreach (string layer in inventoryLayers)
        {
            int layerIndex = inventoryLayers.IndexOf(layer);
            requiredSlotsByLayers[layerIndex] = [];

            if (requirements.RequiredSlots != null && requirements.RequiredSlots.Count > 0)
            {
                for (int inventorySlotIndex = 0; inventorySlotIndex < configs.Length; inventorySlotIndex++)
                {
                    WearableBitSlotConfig config = configs[inventorySlotIndex];
                    if (config.Layer == layer && requirements.RequiredSlots.Contains(config.Code))
                    {
                        requiredSlotsByLayers[layerIndex].Add(inventorySlotIndex);
                    }
                }
            }
        }

        ItemSlot? targetSlot = null;

        int layerStartIndex = (slotIndex / stackDepth) * stackDepth;
        int minimumLayer = 0;
        int maximumLayer = stackDepth - 1;
        if (layers != null && layers.Length > 0)
        {
            minimumLayer = layers.Min();
            maximumLayer = layers.Max();
        }

        int resultingLayer = -1;

        for (int layer = minimumLayer; layer <= maximumLayer; layer++)
        {
            bool allEmpty = true;
            int extraOccupiedSlot = -1;
            foreach (int extraSlotIndex in slotsToOccupy)
            {
                if (occupiedSlots.Contains(extraSlotIndex + layer))
                {
                    extraOccupiedSlot = extraSlotIndex + layer;
                    allEmpty = false;
                    break;
                }
            }

            if (!allEmpty)
            {
                if (slotsToOccupy.Count > 1 && layer == maximumLayer)
                {
                    errors?.Add(Lang.Get("armorcraftingstand-error-slot-already-occupied", Lang.Get($"armor-layer-{inventoryLayers[layer]}"), Lang.Get($"armor-slot-{slotCodes[extraOccupiedSlot]}")));
                }

                continue;
            }

            bool missingRequired = false;
            int missingSlotIndex = -1;
            foreach (int requiredSlotIndex in requiredSlotsByLayers[layer])
            {
                if (!occupiedSlots.Contains(requiredSlotIndex))
                {
                    missingRequired = true;
                    missingSlotIndex = requiredSlotIndex;
                }
            }

            if (missingRequired)
            {
                errors?.Add(Lang.Get("armorcraftingstand-error-missing-bit-in-required-slot", Lang.Get($"armor-layer-{inventoryLayers[layer]}"), Lang.Get($"armor-slot-{slotCodes[missingSlotIndex]}")));

                continue;
            }

            if (requirements.RequiresPreviousLayer && layer > 0)
            {
                bool allOccupied = true;
                foreach (int extraSlotIndex in slotsToOccupy)
                {
                    if (!occupiedSlots.Contains(extraSlotIndex + layer - 1))
                    {
                        allOccupied = false;
                        break;
                    }
                }

                if (!allOccupied)
                {
                    if (previousLayerWildcard != null)
                    {
                        string previousLayerWildcardLang = getPreviousLayerWildcardMatches(previousLayerWildcard);
                        errors?.Add(Lang.Get("armorcraftingstand-error-missing-specific-bit-on-previous-layer", Lang.Get($"armor-layer-{inventoryLayers[layer]}"), previousLayerWildcardLang));
                    }
                    else
                    {
                        errors?.Add(Lang.Get("armorcraftingstand-error-missing-bit-on-previous-layer", Lang.Get($"armor-layer-{inventoryLayers[layer]}")));
                    }

                    continue;
                }
            }

            if (requirements.RequiresAnyLayer && layer > 0)
            {
                bool allOccupied = true;
                foreach (int extraSlotIndex in slotsToOccupy)
                {
                    bool someOccupied = false;
                    for (int previousLayer = 0; previousLayer < layer; previousLayer++)
                    {
                        if (occupiedSlots.Contains(extraSlotIndex + layer - previousLayer))
                        {
                            someOccupied = true;
                            break;
                        }
                    }
                    if (!someOccupied)
                    {
                        allOccupied = false;
                        break;
                    }
                }

                if (!allOccupied)
                {
                    errors?.Add(Lang.Get("armorcraftingstand-error-missing-bit-on-any-layer-below", Lang.Get($"armor-layer-{inventoryLayers[layer]}")));

                    continue;
                }
            }

            if (previousLayerWildcard != null && layer > 0)
            {
                bool allOccupied = true;
                foreach (int extraSlotIndex in slotsToOccupy)
                {
                    int slotIndexToCheck = extraSlotIndex;
                    if (extraSlotsMap.TryGetValue(extraSlotIndex, out int actualSlotIndex))
                    {
                        slotIndexToCheck = actualSlotIndex;
                    }

                    ItemSlot? previousLayerSlot = container.Inventory[slotIndexToCheck + layer - 1];

                    if (previousLayerSlot == null || previousLayerSlot.Empty || previousLayerSlot.Itemstack?.Collectible?.Code == null) continue;

                    if (!WildcardUtil.Match(previousLayerWildcard, previousLayerSlot.Itemstack.Collectible.Code))
                    {
                        allOccupied = false;
                        break;
                    }
                }

                if (!allOccupied)
                {
                    string previousLayerWildcardLang = getPreviousLayerWildcardMatches(previousLayerWildcard);
                    errors?.Add(Lang.Get("armorcraftingstand-error-missing-specific-bit-on-previous-layer", Lang.Get($"armor-layer-{inventoryLayers[layer]}"), previousLayerWildcardLang));

                    continue;
                }
            }

            slotIndex = layerStartIndex + layer;
            targetSlot = container.Inventory[slotIndex];

            resultingLayer = slotIndex % stackDepth;

            break;
        }

        if (resultingLayer < 0 && maximumLayer < stackDepth - 1)
        {
            errors?.Add(Lang.Get("armorcraftingstand-error-cant-attach-to-layer", Lang.Get($"armor-layer-{inventoryLayers[maximumLayer + 1]}")));
        }

        if (extraOccupiedSlotIndexes != null)
        {
            foreach (string extraSlotCode in extraOccupiedSlots)
            {
                int extraSlotIndex = slotCodes.IndexOf(extraSlotCode);

                extraOccupiedSlotIndexes.Add(extraSlotIndex);
            }
        }

        return resultingLayer;
    }

    protected virtual HashSet<int> getOccupiedInventoryIndexes(string[] slotCodes, IInventory inventory, string[] layers)
    {
        int stackDepth = layers.Length;
        HashSet<int> occupiedSlots = [];
        for (int inventoryIndex = 0; inventoryIndex < inventory.Count; inventoryIndex++)
        {
            int slotIndex = (inventoryIndex / stackDepth) * stackDepth;
            int slotLayer = inventoryIndex % stackDepth;
            string slotCode = slotCodes[inventoryIndex];

            ItemStack? bit = inventory[inventoryIndex]?.Itemstack;

            if (bit == null) continue;

            occupiedSlots.Add(inventoryIndex);

            IEnumerable<string> extraOccupiedSlots = getBitExtraSlots(bit, slotCode);

            foreach (string extraOccupiedSlot in extraOccupiedSlots)
            {
                for (int extraSlotIndex = slotLayer; extraSlotIndex < slotCodes.Length; extraSlotIndex += stackDepth)
                {
                    if (slotCodes[extraSlotIndex] == extraOccupiedSlot)
                    {
                        occupiedSlots.Add(extraSlotIndex);
                        break;
                    }
                }
            }
        }

        return occupiedSlots;
    }

    protected virtual void getOccupiedInventoryIndexesExtraSlots(string[] slotCodes, IInventory inventory, string[] layers, out Dictionary<int, int> extraSlotsMap, out HashSet<int> occupiedSlots)
    {
        int stackDepth = layers.Length;
        extraSlotsMap = [];
        occupiedSlots = [];
        for (int inventoryIndex = 0; inventoryIndex < inventory.Count; inventoryIndex++)
        {
            int slotIndex = (inventoryIndex / stackDepth) * stackDepth;
            int slotLayer = inventoryIndex % stackDepth;
            string slotCode = slotCodes[inventoryIndex];

            ItemStack? bit = inventory[inventoryIndex]?.Itemstack;

            if (bit == null) continue;

            occupiedSlots.Add(inventoryIndex);

            IEnumerable<string> extraOccupiedSlots = getBitExtraSlots(bit, slotCode);

            foreach (string extraOccupiedSlot in extraOccupiedSlots)
            {
                for (int extraSlotIndex = slotLayer; extraSlotIndex < slotCodes.Length; extraSlotIndex += stackDepth)
                {
                    if (slotCodes[extraSlotIndex] == extraOccupiedSlot)
                    {
                        extraSlotsMap[extraSlotIndex] = inventoryIndex;
                        occupiedSlots.Add(extraSlotIndex);
                        break;
                    }
                }
            }
        }
    }

    protected virtual HashSet<int> getInventoryIndexesToOccupy(string[] inventorySlots, string[] layers, string[] slotCodes)
    {
        int stackDepth = layers.Length;
        HashSet<int> occupiedSlots = [];

        for (int extraSlotIndex = 0; extraSlotIndex < inventorySlots.Length; extraSlotIndex += stackDepth)
        {
            if (slotCodes.Contains(inventorySlots[extraSlotIndex]))
            {
                occupiedSlots.Add(extraSlotIndex);
            }
        }

        return occupiedSlots;
    }

    protected virtual IEnumerable<string> getBitExtraSlots(ItemStack bit, string slotCode)
    {
        CollectibleBehaviorAttachableBit? provider = bit.Collectible.GetBehavior<CollectibleBehaviorAttachableBit>();

        if (provider == null) return [];

        return provider.GetRequirements(slotCode).ExtraOccupiedSlots ?? [];
    }

    protected virtual void printOccupiedLayers(List<(ItemSlot slot, WearableBitSlotConfig config)> slots, string? suitableLayer, StringBuilder infotext)
    {
        StringBuilder emptyLayers = new();
        StringBuilder occupiedLayers = new();

        bool firstEntry = true;
        bool firstEmptyEntry = true;
        bool hasEmptyLayers = false;
        bool hasOccupiedLayers = false;
        foreach ((ItemSlot slot, WearableBitSlotConfig config) in slots)
        {
            string layer = Lang.Get($"armor-layer-{config.Layer}");

            if (slot.Itemstack != null)
            {
                hasOccupiedLayers = true;

                int maxDurability = slot.Itemstack.Collectible.GetMaxDurability(slot.Itemstack);
                int remainingDurability = slot.Itemstack.Collectible.GetRemainingDurability(slot.Itemstack);

                string durabilityText = "";

                if (maxDurability != 0 && remainingDurability != maxDurability)
                {
                    string? color = getDurabiltiyFractionColor((float)remainingDurability / maxDurability);
                    string durability;
                    if (color == null)
                    {
                        durability = $"{remainingDurability}/{maxDurability}";
                    }
                    else
                    {
                        durability = $"<font color=\"#{color}\">{remainingDurability}/{maxDurability}</font>";
                    }

                    durabilityText = Lang.Get("armorcraftingstand-layerdurability", durability);
                }

                AssetLocation itemCode = slot.Itemstack.Collectible.Code;
                string itemNameText = Lang.GetMatching($"{itemCode.Domain}:armorcraftingstand-onstandname-{itemCode.Path}");

                if (!firstEntry)
                {
                    occupiedLayers.Append(", ");
                }
                firstEntry = false;

                occupiedLayers.Append(Lang.Get("armorcraftingstand-layercontent", layer, itemNameText, durabilityText));
            }
            else
            {
                if (config.Layer != suitableLayer) continue;

                hasEmptyLayers = true;

                if (!firstEmptyEntry)
                {
                    emptyLayers.Append(", ");
                }
                firstEmptyEntry = false;
                emptyLayers.Append(Lang.Get("armorcraftingstand-layernocontent", layer));
            }
        }

        if (hasOccupiedLayers)
        {
            infotext.AppendLine(Lang.Get("armorcraftingstand-selectionboxcontent", occupiedLayers.ToString()));
        }

        if (hasEmptyLayers)
        {
            infotext.AppendLine(Lang.Get("armorcraftingstand-selectionboxemptylayers", emptyLayers.ToString()));
        }
    }

    protected virtual void printStats(List<(ItemSlot slot, WearableBitSlotConfig config)> slots, StringBuilder infotext, EntityAgent player)
    {
        List<ProtectionModifiers> bitsModifiers = [];
        foreach ((ItemSlot slot, WearableBitSlotConfig config) in slots)
        {
            if (slot.Itemstack == null) continue;

            if (slot.Itemstack.Collectible?.GetCollectibleBehavior<CollectibleBehaviorArmorBitStats>(true) is not CollectibleBehaviorArmorBitStats bitProtectionProvider) continue;

            ProtectionModifiers? bitModifiers = bitProtectionProvider.GetArmorBitProtectionModifiers(slot.Itemstack, config.Code, config.Layer);

            if (bitModifiers == null) continue;

            bitsModifiers.Add(bitModifiers);
        }

        string slotCode = slots.Select(entry => entry.config.Code).First();
        ItemStack? combined = combineBits(false, slotCode, player);
        if (combined != null)
        {
            DummySlot combinedSlot = new(combined);
            StatModifiers? stats = combined.Collectible?.GetCollectibleInterface<IWearableStatsSupplier>()?.GetStatModifiers(combinedSlot);
            if (stats != null && stats.ContainsNonZeroStats())
            {
                infotext.AppendLineOnce();
                infotext.AppendLine();
                infotext.AppendLine(Lang.Get("armorcraftingstand-stats-header"));
                stats.GetDescription(infotext, indentation: "  ");
            }
        }

        if (bitsModifiers.Count > 0)
        {
            ProtectionModifiers aggregatedModifiers = ProtectionModifiers.Add(bitsModifiers.ToArray());

            infotext.AppendLine();
            aggregatedModifiers.GetDescription(infotext, player.Api);
        }
    }

    protected virtual bool haveBitsToCombine(List<(ItemSlot slot, WearableBitSlotConfig config)> interactedSlots, EntityAgent byEntity)
    {
        if (WearableSlots == null || inventory == null) return false;

        IEnumerable<string> interactedSlotCodes = interactedSlots.Select(entry => entry.config.Code);
        IEnumerable<string> slotsToCombineFrom = combinedItemTypesForSlots.Values.Where(allowedSlots => allowedSlots.Intersect(interactedSlotCodes).Any()).FirstOrDefault([]);

        if (!slotsToCombineFrom.Any()) return false;

        for (int slotIndex = 0; slotIndex < WearableSlots.Length; slotIndex++)
        {
            string slotCode = WearableSlots[slotIndex].Code;
            ItemSlot slot = inventory[slotIndex]; // number of configs is assumed to be the same as number of slots
            if (slotsToCombineFrom.Contains(slotCode) && !slot.Empty)
            {
                return true;
            }
        }

        return false;
    }

    protected virtual string getPreviousLayerWildcardMatches(string wildcard)
    {
        if (previousLayerWildcardMatchesCache.TryGetValue(wildcard, out string? matchesList)) return matchesList;

        string emptyMatch = Lang.Get($"armorcraftingstand-error-wildcard-{wildcard}".Replace('*', '_').Replace(':', '_'));

        if (Api == null) return emptyMatch;

        List<string> matches = [];
        foreach (CollectibleObject collectibleToMatch in Api.World.Collectibles)
        {
            if (!WildcardUtil.Match(new(wildcard), collectibleToMatch.Code)) continue;

            CollectibleBehaviorArmorBitDescription? nameProvider = collectibleToMatch.GetCollectibleBehavior<CollectibleBehaviorArmorBitDescription>(true);

            if (nameProvider == null) continue;

            matches.Add(Lang.Get(nameProvider.NameAsUnderlayer));
        }

        if (matches.Count == 0)
        {
            previousLayerWildcardMatchesCache[wildcard] = emptyMatch;
            return emptyMatch;
        }

        matchesList = matches.Distinct().Aggregate((a, b) => $"{a}, {b}");

        previousLayerWildcardMatchesCache[wildcard] = matchesList;

        return emptyMatch;
    }


    protected override Shape? addGearToShape(Shape entityShape, ItemSlot gearSlot, string slotCode, string shapePathForLogging, ref bool shapeIsCloned, ref string[]? willDeleteElements, Dictionary<string, StepParentElementTo>? overrideStepParent = null)
    {
        ItemStack? stack = gearSlot.Itemstack;
        IWearableBitAttachedShape? bitGearShape = stack?.Collectible.GetCollectibleInterface<IWearableBitAttachedShape>();
        ITextureAtlasAPI? entityTextureAtlas = (Api as ICoreClientAPI)?.EntityTextureAtlas;

        if (WearableSlots == null ||
            inventory == null ||
            Layers == null ||
            stack == null ||
            entityShape == null ||
            entity == null ||
            bitGearShape == null ||
            entityTextureAtlas == null)
        {
            return entityShape;
        }

        if (!shapeIsCloned)
        {
            // Make a full copy so we don't mess up the original
            Shape newShape = entityShape.Clone();
            entityShape = newShape;
            shapeIsCloned = true;
        }

        int slotIndex = gearSlot.Inventory.IndexOf((slot) => slot == gearSlot);
        overrideStepParent = WearableSlots[slotIndex].StepParentTo;
        slotCode = WearableSlots[slotIndex].Code;
        int layer = slotIndex % stackDepth;
        string layerCode = Layers[layer];

        IDictionary<string, CompositeTexture>? collectedTextures = entity.Properties.Client.Textures;
        WearableBitEntry bit = new()
        {
            Stack = stack,
            SlotCode = slotCode,
            LayerCode = layerCode,
            LayerIndex = layer
        };

        bitGearShape.CollectElementsToDelete(bit, out string[] deleteElements, out string[] keepElements);

        willDeleteElements ??= [];
        willDeleteElements = willDeleteElements.Concat(deleteElements).Except(keepElements).ToArray();

        IWearableBitAttachedShape.AddGearToShape(bitGearShape, Api, entityTextureAtlas, entityShape, bit, shapePathForLogging, collectedTextures);

        return entityShape;
    }
}


public class EntityBehaviorCraftingStandSelectionBoxes : EntityBehaviorSelectionBoxes
{
    public EntityBehaviorCraftingStandSelectionBoxes(Entity entity) : base(entity)
    {
    }


    public Vec4f DefaultHitboxColor { get; set; } = new(0, 0, 0, 0.5f);
    public Vec4f CanAttachHitboxColor { get; set; } = new(0, 0.3f, 0, 0.5f);
    public Vec4f CannotAttachHitboxColor { get; set; } = new(0.3f, 0, 0, 0.5f);
    public float DefaultWireframeThickness { get; set; } = 1.6f;
    public bool WireframeThicknessAffectedBySettings { get; set; } = true;



    public override void OnRenderFrame(float deltaTime, EnumRenderStage stage)
    {
        if (capi.HideGuis) return;

        int hitIndex = getHitIndex();

        if (hitIndex < 0 && capi.World.Player.CurrentEntitySelection?.Entity != entity)
        {
            return;
        }

        EntityPlayer? selectingPlayer = capi.World.Player.Entity;

        if (selectingPlayer == null) return;

        if (debug)
        {
            for (int selectionBoxIndex = 0; selectionBoxIndex < selectionBoxes.Length; selectionBoxIndex++)
            {
                if (hitIndex != selectionBoxIndex)
                {
                    Render(selectingPlayer, selectionBoxIndex, ColorUtil.WhiteArgbVec);
                }
            }

            // Render selected cube last to be on top
            if (hitIndex >= 0)
            {
                Render(selectingPlayer, hitIndex, new Vec4f(1, 0, 0, 1));
            }
        }
        else
        {
            if (hitIndex >= 0)
            {
                EntityBehaviorWearablesCraftingStand? stand = entity.GetBehavior<EntityBehaviorWearablesCraftingStand>();

                if (stand == null || selectingPlayer.ActiveHandItemSlot.Itemstack == null)
                {
                    Render(selectingPlayer, hitIndex, DefaultHitboxColor);
                    return;
                }

                bool canAttach = stand.CanAttach(selectingPlayer.ActiveHandItemSlot, hitIndex, selectingPlayer, out List<int>? extraSelectionBoxes);

                Vec4f color = canAttach ? CanAttachHitboxColor : CannotAttachHitboxColor;

                Render(selectingPlayer, hitIndex, color);

                if (extraSelectionBoxes != null)
                {
                    foreach (int selectionBoxIndex in extraSelectionBoxes)
                    {
                        Render(selectingPlayer, selectionBoxIndex, color);
                    }
                }
            }
        }
    }

    public override void Initialize(EntityProperties properties, JsonObject attributes)
    {
        base.Initialize(properties, attributes);

        DefaultHitboxColor = getVectorAttribute(attributes, "defaultHitboxColor", DefaultHitboxColor);
        CanAttachHitboxColor = getVectorAttribute(attributes, "canAttachHitboxColor", CanAttachHitboxColor);
        CannotAttachHitboxColor = getVectorAttribute(attributes, "cannotAttachHitboxColor", CannotAttachHitboxColor);
        DefaultWireframeThickness = attributes["defaultWireframeThickness"]?.AsFloat(DefaultWireframeThickness) ?? DefaultWireframeThickness;
        WireframeThicknessAffectedBySettings = attributes["wireframeThicknessAffectedBySettings"]?.AsBool(WireframeThicknessAffectedBySettings) ?? WireframeThicknessAffectedBySettings;
    }


    protected static Vec4f getVectorAttribute(JsonObject attributes, string key, Vec4f defaultValue)
    {
        float[]? attributeValue = attributes[key]?.AsArray<float>();

        if (attributeValue == null || attributeValue.Length != 4)
        {
            return defaultValue;
        }

        return new(attributeValue[0], attributeValue[1], attributeValue[2], attributeValue[3]);
    }

    protected override void Render(EntityPlayer selectingPlayer, int selectionBoxIndex, Vec4f color)
    {
        AttachmentPointAndPose selectionBox = selectionBoxes[selectionBoxIndex];
        EntityPos playerPosition = entity.Pos;

        mvmat.Identity();
        mvmat.Set(capi.Render.CameraMatrixOrigin);

        IMountableSeat? mountSeat = entity.GetInterface<IMountable>()?.GetSeatOfMountedEntity(selectingPlayer);
        if (mountSeat != null)
        {
            Vec3d offset = mountSeat.SeatPosition.XYZ - mountSeat.MountSupplier.Position.XYZ;
            mvmat.Translate(-(float)offset.X, -(float)offset.Y, -(float)offset.Z);
        }
        else
        {
            mvmat.Translate(playerPosition.X - selectingPlayer.CameraPos.X, playerPosition.InternalY - selectingPlayer.CameraPos.Y, playerPosition.Z - selectingPlayer.CameraPos.Z);
        }

        applyBoxTransform(mvmat, selectionBox);

        float wireframeThicknessSetting = 1;
        if (WireframeThicknessAffectedBySettings)
        {
            wireframeThicknessSetting = (selectingPlayer.Api as ICoreClientAPI)?.Settings.Float["wireframethickness"] ?? 1;
        }

        BoxWireframe.Render(capi, mvmat, DefaultWireframeThickness * wireframeThicknessSetting, color);
    }
}
