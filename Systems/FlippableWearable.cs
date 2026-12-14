using ProtoBuf;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Util;


namespace Vintagestory.GameContent
{
    /// <summary>
    /// Collectible that flips between items on hotkey inside character inventory
    /// </summary>
    public interface IFlippableWearable
    {
        /// <summary>
        /// Flips item code in provided slot to next in chain of items
        /// </summary>
        bool Flip(Entity wearer, ItemSlot wearableSlot);

        /// <summary>
        /// Flips item code in provided slot to default state
        /// </summary>
        bool Unflip(Entity wearer, ItemSlot wearableSlot);

        /// <summary>
        /// Hotkey that will be used to flip wearable item.<br/>
        /// Lang key for hotkey will be combination of 'hotkey-' string and this code.
        /// </summary>
        string HotkeyCode { get; }

        /// <summary>
        /// Default key assigned to hotkey. If multiple items specify different keys, only one will be used, and which one is undefined.
        /// </summary>
        GlKeys DefaultKey { get; }
    }

    /// <summary>
    /// Provides hotkeys to activate <see cref="IFlippableWearable"/> inside character inventory of the played pressed the hotkey
    /// </summary>
    public class ModSystemFlippableWearable : ModSystem
    {
        [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
        private sealed class WearableFlipPacket
        {
            public string Hotkey { get; set; } = "";
        }


        private IClientNetworkChannel? clientChannel;
        private IServerNetworkChannel? serverChannel;
        private ICoreClientAPI? clientApi;


        public override void StartClientSide(ICoreClientAPI api)
        {
            clientChannel = api.Network.RegisterChannel("flippable-wearable-hotkey")
                .RegisterMessageType<WearableFlipPacket>();

            clientApi = api;
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            serverChannel = api.Network.RegisterChannel("flippable-wearable-hotkey")
                .RegisterMessageType<WearableFlipPacket>()
                .SetMessageHandler<WearableFlipPacket>(handleFlipPacket);
        }

        public override void AssetsFinalize(ICoreAPI api)
        {
            if (api.Side == EnumAppSide.Client)
            {
                gatherHotkeys(api).Distinct().Foreach(registerHotkey);
            }
        }

        public bool TryFlipClientSide(KeyCombination keys, string hotketCode)
        {
            if (clientApi != null)
            {
                TryFlip(clientApi, clientApi.World.Player, hotketCode);
            }

            clientChannel?.SendPacket(new WearableFlipPacket() { Hotkey = hotketCode });

            return true;
        }

        public static bool TryFlip(ICoreAPI api, IPlayer wearer, string hotkeyCode)
        {
            IInventory? inventory = wearer.InventoryManager?.GetOwnInventory(GlobalConstants.characterInvClassName);

            if (inventory == null) return false;

            bool flippedAny = false;

            foreach (ItemSlot inventorySlot in inventory)
            {
                if (inventorySlot.Itemstack == null) continue;

                IFlippableWearable? flippable = inventorySlot.Itemstack.Collectible.GetCollectibleInterface<IFlippableWearable>();
                if (flippable != null && flippable.HotkeyCode == hotkeyCode)
                {
                    bool flipped = flippable.Flip(wearer.Entity, inventorySlot);

                    if (flipped)
                    {
                        inventorySlot.MarkDirty();
                        flippedAny = true;
                    }
                    continue;
                }

                ICombinedWearable? combined = inventorySlot.Itemstack.Collectible.GetCollectibleInterface<ICombinedWearable>();
                if (combined != null)
                {
                    bool flippedAnyBits = FlipCombined(combined, inventorySlot, wearer, hotkeyCode);

                    if (flippedAnyBits)
                    {
                        flippedAny = true;
                    }
                }
            }

            return flippedAny;
        }

        public static bool FlipCombined(ICombinedWearable combined, ItemSlot inventorySlot, IPlayer wearer, string hotkeyCode)
        {
            if (inventorySlot.Itemstack == null) return false;

            bool flippedAnyBits = false;
            IEnumerable<WearableBitEntry> bits = combined.RetrieveBits(inventorySlot.Itemstack);
            List<WearableBitEntry> resultingBits = [];
            foreach (WearableBitEntry bit in bits)
            {
                IFlippableWearable? flippable = bit.Stack.Collectible.GetCollectibleInterface<IFlippableWearable>();

                if (flippable == null || flippable.HotkeyCode != hotkeyCode)
                {
                    resultingBits.Add(bit);
                    continue;
                }

                DummySlot dummySlot = new(bit.Stack);

                bool flipped = flippable.Flip(wearer.Entity, dummySlot);

                if (flipped)
                {
                    flippedAnyBits = true;
                    if (dummySlot.Itemstack == null) continue;
                    WearableBitEntry newBit = bit;
                    newBit.Stack = dummySlot.Itemstack;
                    resultingBits.Add(newBit);
                }
                else
                {
                    resultingBits.Add(bit);
                }
            }

            if (flippedAnyBits)
            {
                combined.StoreBits(inventorySlot.Itemstack, resultingBits);
                inventorySlot.MarkDirty();
            }

            return flippedAnyBits;
        }



        private static void handleFlipPacket(IServerPlayer player, WearableFlipPacket packet) => TryFlip(player.Entity.Api, player, packet.Hotkey);

        private void registerHotkey(string hotkeyCode)
        {
            if (clientApi == null) return;

            GlKeys defaultKey = getDefaultKey(hotkeyCode, clientApi);
            clientApi.Input.RegisterHotKey(hotkeyCode, Lang.Get("hotkey-" + hotkeyCode), defaultKey);
            clientApi.Input.SetHotKeyHandler(hotkeyCode, keys => TryFlipClientSide(keys, hotkeyCode));
        }

        private IEnumerable<string> gatherHotkeys(ICoreAPI api)
        {
            return api.World.Collectibles
                .Select(collectible => collectible.GetCollectibleInterface<IFlippableWearable>())
                .OfType<IFlippableWearable>()
                .Select(flippable => flippable.HotkeyCode);
        }

        private GlKeys getDefaultKey(string hotkey, ICoreAPI api)
        {
            return api.World.Collectibles
                .Select(collectible => collectible.GetCollectibleInterface<IFlippableWearable>())
                .OfType<IFlippableWearable>()
                .Where(flippable => flippable.HotkeyCode == hotkey)
                .Select(flippable => flippable.DefaultKey)
                .First();
        }
    }
}
