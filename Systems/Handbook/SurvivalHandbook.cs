using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public interface IHandbookListGrouping
    {
        string[] GetListGroupingForHandbook(ItemStack stack, string[]? listGroupCodesFromAttributes);
    }

    public delegate void InitCustomPagesDelegate(List<IFlatListItem> pages);

    public class ModSystemSurvivalHandbook : ModSystem
    {
        ICoreClientAPI capi;
        GuiDialogHandbook dialog;

        public event InitCustomPagesDelegate OnInitCustomPages;

        internal void TriggerOnInitCustomPages(List<IFlatListItem> pages)
        {
            OnInitCustomPages?.Invoke(pages);
        }

        public override bool ShouldLoad(EnumAppSide side)
        {
            return side == EnumAppSide.Client;
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            this.capi = api;

            api.Input.RegisterHotKeyFirst("selectionhandbook", Lang.Get("Show Handbook for current selection"), GlKeys.H, HotkeyType.HelpAndOverlays, false, false, true);
            api.Input.SetHotKeyHandler("selectionhandbook", OnSurvivalHandbookHotkey);
            api.Input.RegisterHotKeyFirst("handbook", Lang.Get("Show Survival handbook"), GlKeys.H, HotkeyType.HelpAndOverlays);
            api.Input.SetHotKeyHandler("handbook", OnSurvivalHandbookHotkey);

            api.Event.LevelFinalize += Event_LevelFinalize;
            api.RegisterLinkProtocol("handbook", onHandBookLinkClicked);
            api.RegisterLinkProtocol("handbooksearch", onHandBookSearchLinkClicked);
            api.RegisterLinkProtocol("handbookfilter", onHandBookFilterLinkClicked);
        }

        private void onHandBookSearchLinkClicked(LinkTextComponent comp)
        {
            string text = comp.Href.Substring("handbooksearch://".Length);
            if (!dialog.IsOpened()) dialog.TryOpen();

            dialog.Search(text);
        }

        private void onHandBookFilterLinkClicked(LinkTextComponent comp)
        {
            string text = comp.Href.Substring("handbookfilter://".Length);
            if (!dialog.IsOpened()) dialog.TryOpen();

            dialog.RegexFilter(text);
        }

        private void onHandBookLinkClicked(LinkTextComponent comp)
        {
            string target = comp.Href.Substring("handbook://".Length);

            // Seems to fix links like thos not working: block-labeledchest-east-{{ \"type\": \\\"normal-labeled\\\" }}
            target = target.Replace("\\", "");

            if (target.StartsWithOrdinal("tab-"))
            {
                if (!dialog.IsOpened()) dialog.TryOpen();
                dialog.SelectTab(target.Substring(4));
                return;
            }

            if (!dialog.IsOpened()) dialog.TryOpen();

            dialog.OpenDetailPageFor(target);
        }

        private void Event_LevelFinalize()
        {
            ObjectCacheUtil.GetOrCreate(capi, "handbookallstacks", SetupBehaviorAndGetItemStacks().ToArray);

            dialog = new GuiDialogSurvivalHandbook(capi, onCreatePagesAsync, onComposePage);
            capi.Logger.VerboseDebug("Done initialising handbook");
        }

        private List<IFlatListItem> onCreatePagesAsync()
        {
            bool doGroupings = capi.Settings.Bool["handbookGroupings"];

            // This stuff ought to happen via interface, not hardcoded loads

            var listItems = new List<IFlatListItem>();
            foreach (var recipe in capi.GetCookingRecipes())
            {
                if (capi.IsShuttingDown) break;

                if (recipe.CooksInto == null)
                {
                    GuiHandbookMealRecipePage elem = new GuiHandbookMealRecipePage(capi, recipe)
                    {
                        Visible = true
                    };

                    CreateCachedMealRecipeStacks(recipe);

                    listItems.Add(elem);
                }
            }

            CookingRecipe[] pieRecipes = ObjectCacheUtil.GetOrCreate(capi, "handbookpierecipes", () =>
            {
                return BlockPie.GetHandbookRecipes(capi, ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks")).ToArray();
            });
            foreach (var recipe in pieRecipes)
            {
                if (capi.IsShuttingDown) break;

                GuiHandbookMealRecipePage elem = new GuiHandbookMealRecipePage(capi, recipe, 6, true)
                {
                    Visible = true
                };

                CreateCachedMealRecipeStacks(recipe);

                listItems.Add(elem);
            }

            Dictionary<string, INestedListItemWithChildren> nestedListItemsByCode = [];
            foreach (ItemStack stack in ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks"))
            {
                if (capi.IsShuttingDown) break;

                GuiHandbookItemStackPage elem = new GuiHandbookItemStackPage(capi, stack)
                {
                    Visible = true
                };

                string[]? listGroupCodes = stack.ItemAttributes?["handbook"]?["listGroupCode"]?.AsArray<string>();
                listGroupCodes = !doGroupings ? null : stack.Collectible.GetCollectibleInterface<IHandbookListGrouping>()?.GetListGroupingForHandbook(stack, listGroupCodes) ?? listGroupCodes;
                if (listGroupCodes != null)
                {
                    INestedListItemWithChildren[] nestedListItems = new INestedListItemWithChildren[listGroupCodes.Length];
                    for (int i = 0; i < listGroupCodes.Length; i++)
                    {
                        if (!nestedListItemsByCode.TryGetValue(listGroupCodes[i], out var nestedListItem))
                        {
                            nestedListItemsByCode[listGroupCodes[i]] = nestedListItem = new GuiHandbookNestedListItem(listGroupCodes[i]);
                            if (i == 0) listItems.Add(nestedListItem);
                            else nestedListItems[i - 1].Children.Add(nestedListItem);
                        }

                        nestedListItems[i] = nestedListItem;
                        if (i == listGroupCodes.Length - 1) nestedListItem.Children.Add(elem);
                    }
                }
                else listItems.Add(elem);
            }

            return listItems;
        }

        private void onComposePage(GuiHandbookPage page, GuiComposer detailViewGui, ElementBounds textBounds, ActionConsumable<string> openDetailPageFor)
        {
            page.ComposePage(detailViewGui, textBounds, ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks"), openDetailPageFor);
        }

        protected List<ItemStack> SetupBehaviorAndGetItemStacks()
        {
            List<ItemStack> allstacks = [];
            List<ItemStack> allCookingContainers = [];
            List<ItemStack> allFuels = [];
            List<ItemStack> allMolds = [];
            List<ItemStack> allAnvils = [];

            foreach (CollectibleObject obj in capi.World.Collectibles)
            {
                if (!obj.HasBehavior<CollectibleBehaviorHandbookTextAndExtraInfo>())
                {
                    var bh = new CollectibleBehaviorHandbookTextAndExtraInfo(obj);
                    bh.OnLoaded(capi);
                    obj.CollectibleBehaviors = obj.CollectibleBehaviors.Append(bh);
                }

                List<ItemStack> stacks = obj.GetHandBookStacks(capi);
                if (stacks == null) continue;

                foreach (ItemStack stack in stacks)
                {
                    allstacks.Add(stack);
                    if (stack.ItemAttributes?.KeyExists("cookingContainerSlots") == true) allCookingContainers.Add(stack);

                    var combustibleProps = stack.Collectible?.GetCombustibleProperties(capi.World, stack, null);
                    if (combustibleProps != null && (combustibleProps.BurnDuration > 0 || combustibleProps.BurnTemperature > 0)) allFuels.Add(stack);

                    if (stack.Collectible is BlockToolMold or BlockIngotMold) allMolds.Add(stack);
                    if (stack.Collectible is BlockAnvil) allAnvils.Add(stack);
                }
            }

            ObjectCacheUtil.GetOrCreate(capi, "handbookallcookingcontainers", allCookingContainers.ToArray);
            ObjectCacheUtil.GetOrCreate(capi, "handbookallfuels", allFuels.ToArray);
            ObjectCacheUtil.GetOrCreate(capi, "handbookallmolds", allMolds.ToArray);
            ObjectCacheUtil.GetOrCreate(capi, "handbookallanvils", allAnvils.ToArray);
            return allstacks;
        }

        protected void CreateCachedMealRecipeStacks(CookingRecipe recipe)
        {
            ObjectCacheUtil.GetOrCreate(capi, "valstacksbying-" + recipe.Code, () =>
            {
                Dictionary<CookingRecipeIngredient, HashSet<ItemStack>> valStacksByIng = [];

                foreach (var ingredient in recipe.Ingredients)
                {
                    HashSet<ItemStack> ingredientStacks = [];

                    ingredient.Resolve(capi.World, "handbook meal recipes");
                    foreach (var astack in ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks"))
                    {
                        if (ingredient.GetMatchingStack(astack) is not CookingRecipeStack vstack) continue;

                        ItemStack stack = astack.Clone();
                        stack.StackSize = vstack.StackSize;

                        if (BlockLiquidContainerBase.GetContainableProps(stack) is WaterTightContainableProps props)
                        {
                            // Use ceil to make sure recipe matching works. Truncation breaks it.
                            // e.g. 1 * 104 * 0.2 = 20.8 -> 21
                            // Only 20 means CookingRecipe.Matches will fail because it truncates the ratio
                            stack.StackSize = (int)Math.Ceiling(stack.StackSize * props.ItemsPerLitre * ingredient.PortionSizeLitres);
                        }

                        ingredientStacks.Add(stack);
                    }

                    if (ingredient.MinQuantity <= 0) ingredientStacks.Add(null);

                    valStacksByIng.Add(ingredient.Clone(), ingredientStacks);
                }

                return valStacksByIng;
            });
        }


        private bool OnSurvivalHandbookHotkey(KeyCombination key)
        {
            if (dialog.IsOpened())
            {
                dialog.TryClose();
            }
            else
            {
                dialog.TryOpen();
                // dunno why
                dialog.ignoreNextKeyPress = true;

                ItemStack stack = capi.World.Player.InventoryManager.CurrentHoveredSlot?.Itemstack;

                if (key?.Shift == true)
                {
                    BlockPos pos = capi.World.Player.CurrentBlockSelection?.Position;
                    if (pos != null) stack = capi.World.BlockAccessor.GetBlock(pos).OnPickBlock(capi.World, pos);
                }

                if (stack != null)
                {
                    string pageCode = stack.Collectible.GetCollectibleInterface<IHandBookPageCodeProvider>()?.HandbookPageCodeForStack(capi.World, stack) ??
                                      GuiHandbookItemStackPage.PageCodeForStack(stack);

                    if (!dialog.OpenDetailPageFor(pageCode))
                    {
                        dialog.OpenDetailPageFor(GuiHandbookItemStackPage.PageCodeForStack(new ItemStack(stack.Collectible)));
                    }
                }
            }

            return true;
        }


        public override void Dispose()
        {
            base.Dispose();
            dialog?.Dispose();
            capi?.Input.HotKeys.Remove("handbook");
            capi?.Input.HotKeys.Remove("selectionhandbook");
        }
    }
}
