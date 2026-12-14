using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public class ItemScythe : ItemShears
    {
        string[] allowedPrefixes;
        string[] disallowedSuffixes;
        SkillItem[] modes;

        public override int MultiBreakQuantity { get { return 5; } }

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            allowedPrefixes = Attributes["codePrefixes"].AsArray<string>();
            disallowedSuffixes = Attributes["disallowedSuffixes"].AsArray<string>();

            var capi = api as ICoreClientAPI;

            modes = new SkillItem[]
            {
                new SkillItem()
                {
                    Code = new AssetLocation("trim grass"),
                    Name = Lang.Get("Trim grass")
                },
                new SkillItem()
                {
                    Code = new AssetLocation("remove grass"),
                    Name = Lang.Get("Remove grass")
                },
            };

            if (capi != null)
            {
                modes[0].WithIcon(capi, capi.Gui.LoadSvgWithPadding(new AssetLocation("textures/icons/scythetrim.svg"), 48, 48, 5, ColorUtil.WhiteArgb));
                modes[0].TexturePremultipliedAlpha = false;
                modes[1].WithIcon(capi, capi.Gui.LoadSvgWithPadding(new AssetLocation("textures/icons/scytheremove.svg"), 48, 48, 5, ColorUtil.WhiteArgb));
                modes[1].TexturePremultipliedAlpha = false;
            }
        }


        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return base.GetHeldInteractionHelp(inSlot).Append(new WorldInteraction()
            {
                ActionLangCode = "heldhelp-settoolmode",
                HotKeyCode = "toolmodeselect"
            });
        }

        public override bool CanMultiBreak(Block block)
        {
            for (int i = 0; i < allowedPrefixes.Length; i++)
            {
                if (block.Code.PathStartsWith(allowedPrefixes[i]))
                {
                    // Disable scything on thick snow variants (-snow2, -snow3 etc.)
                    if (disallowedSuffixes != null)
                    {
                        for (int j = 0; j < disallowedSuffixes.Length; j++)
                        {
                            if (block.Code.Path.EndsWithOrdinal(disallowedSuffixes[j])) return false;
                        }
                    }

                    return true;
                }
            }

            return false;
        }

        public override void OnHeldAttackStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, ref EnumHandHandling handling)
        {
            base.OnHeldAttackStart(slot, byEntity, blockSel, entitySel, ref handling);
            if (blockSel == null) return;

            IPlayer byPlayer = (byEntity as EntityPlayer)?.Player;
            if (!byEntity.World.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak))
            {
                return;
            }

            var scytheAnim = byEntity.AnimManager.GetAnimationState(slot.Itemstack.Collectible.HeldTpHitAnimation);
            byEntity.Attributes.SetBool("didPassScytheFrame", scytheAnim.CurrentFrame >= 14);
            handling = EnumHandHandling.PreventDefault;
        }

        public override bool OnHeldAttackStep(float secondsPassed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSelection, EntitySelection entitySel)
        {
            performActions(secondsPassed, byEntity, slot, blockSelection);

            // Crappy fix to make harvesting not buggy T_T
            if (api.Side == EnumAppSide.Server) return true;

            return secondsPassed < 2f;
        }

        public override void OnHeldAttackStop(float secondsPassed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSelection, EntitySelection entitySel)
        {
            performActions(secondsPassed, byEntity, slot, blockSelection);
        }


        bool trimMode;

        private void performActions(float secondsPassed, EntityAgent byEntity, ItemSlot slot, BlockSelection blockSelection)
        {
            if (blockSelection == null) return;

            var block = api.World.BlockAccessor.GetBlock(blockSelection.Position);
            IPlayer byPlayer = (byEntity as EntityPlayer)?.Player;

            var canmultibreak = CanMultiBreak(block);
            var scytheAnim = byEntity.AnimManager.GetAnimationState(slot.Itemstack.Collectible.HeldTpHitAnimation);

            if (scytheAnim.CurrentFrame < 14)
            {
                byEntity.Attributes.SetBool("didPassScytheFrame", false);
                return;
            }

            if (byEntity.Attributes.GetBool("didPassScytheFrame")) return;
            byEntity.Attributes.SetBool("didPassScytheFrame", true);

            if (canmultibreak)
            {
                api.World.PlaySoundAt(new AssetLocation("sounds/tool/scythe1"), byEntity, byPlayer, true, 16);

                if (byEntity.World.Side == EnumAppSide.Server && byEntity.World.Claims.TryAccess(byPlayer, blockSelection.Position, EnumBlockAccessFlags.BuildOrBreak))
                {
                    trimMode = slot.Itemstack.Attributes.GetInt("toolMode", 0) == 0;

                    OnBlockBrokenWith(byEntity.World, byEntity, slot, blockSelection);
                }
            }
        }


        protected override void breakMultiBlock(BlockPos pos, IPlayer plr)
        {
            if (trimMode)
            {
                var block = api.World.BlockAccessor.GetBlock(pos);
                var trimmedBlock = api.World.GetBlock(block.CodeWithVariant("tallgrass", "eaten"));
                bool blockIsTallgrass = block.Variant.ContainsKey("tallgrass");
                if (blockIsTallgrass && block == trimmedBlock) return;

                if (blockIsTallgrass && trimmedBlock != null)
                {
                    api.World.BlockAccessor.BreakBlock(pos, plr);
                    api.World.BlockAccessor.MarkBlockDirty(pos);

                    api.World.BlockAccessor.SetBlock(trimmedBlock.BlockId, pos);
                    var be = api.World.BlockAccessor.GetBlockEntity(pos) as BlockEntityTransient;
                    if (be != null) be.ConvertToOverride = block.Code.ToShortString();

                    return;
                }
            }

            base.breakMultiBlock(pos, plr);
        }


        public override SkillItem[] GetToolModes(ItemSlot slot, IClientPlayer forPlayer, BlockSelection blockSel)
        {
            return modes;
        }

        public override void SetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection, int toolMode)
        {
            slot.Itemstack.Attributes.SetInt("toolMode", toolMode);
        }

        public override int GetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection)
        {
            return slot.Itemstack.Attributes.GetInt("toolMode", 0);
        }

        public override bool IsToolModeToggle(ItemSlot slot, IClientPlayer forPlayer, BlockSelection blockSelection)
        {
            return true;
        }


        public override void OnUnloaded(ICoreAPI api)
        {
            for (int i = 0; modes != null && i < modes.Length; i++)
            {
                modes[i]?.Dispose();
            }
        }


    }
}
