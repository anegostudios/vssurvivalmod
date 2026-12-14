using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;


namespace Vintagestory.GameContent;

/// <summary>
/// Collectible behavior that flips between items on hotkey inside character inventory.
/// </summary>
public class CollectibleBehaviorFlippableArmorBit : CollectibleBehavior, IFlippableWearable
{
    public CollectibleBehaviorFlippableArmorBit(CollectibleObject collObj) : base(collObj)
    {
    }



    /// <summary>
    /// Code of a collectible that this collectible will be replaced with.<br/>
    /// If this collectible is item, this code should also refer to an item. Same for blocks.
    /// </summary>
    public AssetLocation? FlipToItemCode { get; set; }

    /// <summary>
    /// Code of a collectible that this collectible will be replaced with when returning to default state.
    /// For example when combined wearable is uncombined back into bits.<br/>
    /// If this collectible is item, this code should also refer to an item. Same for blocks.
    /// </summary>
    public AssetLocation? UnflipToItemCode { get; set; }

    /// <summary>
    /// Sound played when collectible is flipped.
    /// </summary>
    public SoundAttributes? FlipSound { get; set; }

    /// <summary>
    /// Wearer animation that is played when collectible is flipped.
    /// </summary>
    public string? FlipAnimation { get; set; }

    /// <summary>
    /// Hotkey that will be used to flip wearable item.<br/>
    /// Lang key for hotkey will be combination of 'hotkey-' string and this code.
    /// </summary>
    public string HotkeyCode { get; set; } = "flip-armor-bit";

    /// <summary>
    /// Default key assigned to hotkey. If multiple items specify different keys, only one will be used, and which one is undefined.
    /// </summary>
    public GlKeys DefaultKey { get; set; } = GlKeys.U;



    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        FlipToItemCode = properties["flipToItemCode"].AsString();
        UnflipToItemCode = properties["unflipToItemCode"].AsString();
        FlipSound = properties["flipSound"].AsObject<SoundAttributes?>(null, collObj.Code.Domain, true);
        FlipAnimation = properties["flipAnimation"].AsString();
        HotkeyCode = properties["hotkey"].AsString(HotkeyCode);
        DefaultKey = properties["defaultKey"].AsObject(DefaultKey);
    }

    public virtual bool Flip(Entity wearer, ItemSlot armorBitSlot)
    {
        if (FlipToItemCode == null || armorBitSlot.Itemstack == null) return false;

        if (wearer.Api is ICoreServerAPI serverApi)
        {
            if (FlipSound.HasValue)
            {
                serverApi.World.PlaySoundAt(FlipSound.Value, wearer);
            }
        }

        if (FlipAnimation != null)
        {
            wearer.StartAnimation(FlipAnimation);
        }

        return ChangeItemCode(wearer, armorBitSlot, FlipToItemCode);
    }

    public virtual bool Unflip(Entity wearer, ItemSlot armorBitSlot)
    {
        if (UnflipToItemCode == null || armorBitSlot.Itemstack == null) return false;

        return ChangeItemCode(wearer, armorBitSlot, UnflipToItemCode);
    }

    public virtual bool ChangeItemCode(Entity wearer, ItemSlot armorBitSlot, AssetLocation toCode)
    {
        if (armorBitSlot.Itemstack == null) return false;

        ItemStack oldStack = armorBitSlot.TakeOut(1);

        JsonItemStack newJsonStack = JsonItemStack.FromItemStack(wearer.Api.World, oldStack);

        newJsonStack.Code = toCode.Clone();

        newJsonStack.Resolve(wearer.Api.World, "CollectibleBehaviorFlippableArmorBit.ChangeItemCode");

        DummySlot dummySlot = new(newJsonStack.ResolvedItemStack);

        int transfered = dummySlot.TryPutInto(wearer.Api.World, armorBitSlot);

        if (transfered <= 0)
        {
            if (!wearer.TryGiveItemStack(dummySlot.Itemstack))
            {
                wearer.World.SpawnItemEntity(dummySlot.Itemstack, wearer.Pos.AsBlockPos);
            }
        }

        return true;
    }
}
