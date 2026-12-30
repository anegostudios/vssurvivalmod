using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.CommandAbbr;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public class LoadCraftableInfoWorkSpace
    {
        public readonly ItemStack[] containers;
        public readonly ItemStack[] handbookallfuels;
        public readonly ItemStack[] handbookallstacks;
        public readonly ItemStack[] handbookallanvils;
        public readonly ItemStack[] handbookallmolds;
        public readonly object cacheLock = new();
        public CookingRecipe[] pieRecipes;
        public Dictionary<string, IngredientWithMatchingStacks[]> ingredientsByRecipe;
        public ItemStack[] recipeOutputStacks;

        public LoadCraftableInfoWorkSpace(ICoreClientAPI capi)
        {
            containers = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallcookingcontainers");
            handbookallfuels = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallfuels");
            handbookallstacks = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks");
            handbookallanvils = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallanvils");
            handbookallmolds = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallmolds");
        }
    }

    public class GuiDialogSurvivalHandbook : GuiDialogHandbook<LoadCraftableInfoWorkSpace>
    {
        public override string DialogTitle => Lang.Get("Survival Handbook");

        public GuiDialogSurvivalHandbook(ICoreClientAPI capi, OnCreatePagesDelegate<LoadCraftableInfoWorkSpace> createPageHandlerAsync, OnComposePageDelegate composePageHandler)
            : base(capi, new LoadCraftableInfoWorkSpace(capi), createPageHandlerAsync, composePageHandler)
        {
            setupReloadCommand(capi);
            capi.Event.HotkeysChanged += loadEntries;
            currentCatgoryCode = capi.Settings.String["currentSurvivalHandbookCategoryCode"];
        }

        protected virtual void setupReloadCommand(ICoreClientAPI capi)
        {
            capi.ChatCommands
                .GetOrCreate("debug")
                .BeginSub("reloadhandbook")
                    .WithDesc("Reload handbook pages")
                    .HandleWith((args) =>
                    {
                        capi.Assets.Reload(AssetCategory.config);
                        Lang.Load(capi.World.Logger, capi.Assets, capi.Settings.String["language"]);
                        loadEntries();
                        return TextCommandResult.Success("Lang file and handbook entries now reloaded");
                    })
                .EndSub()
            ;
        }

        protected override HashSet<string> initCustomPages()
        {
            List<GuiHandbookTextPage> textpages = capi.Assets.GetMany<GuiHandbookTextPage>(capi.Logger, "config/handbook").OrderBy(pair => pair.Key.ToString()).Select(pair => pair.Value).ToList();
            HashSet<string> categoryCodes = new HashSet<string>();

            foreach (var val in textpages)
            {
                var page = val;
                page.Init(capi);
                allHandbookListItems.Add(page);
            }

            capi.ModLoader.GetModSystem<ModSystemSurvivalHandbook>().TriggerOnInitCustomPages(allHandbookListItems);
            for (int i = 0; i < allHandbookListItems.Count; i++)
            {
                if (allHandbookListItems[i] is not GuiHandbookPage page) continue;
                categoryCodes.Add(page.CategoryCode);
                pageElementByPageCode[page.PageCode] = page;
            }

            return categoryCodes;
        }

        protected override void LoadPages_Async()
        {
            base.LoadPages_Async();
            LoadCraftableInfo_Async();
        }

        protected void LoadCraftableInfo_Async()
        {
            ItemStack[] stacks;
            lock (workspace.cacheLock)
            {
                stacks = workspace.recipeOutputStacks ??= getRecipeOutputItemStacks();
            }

            foreach (var (_, page) in pageElementByPageCode)
            {
                (page as GuiHandbookItemStackPage)?.LoadCraftableInformation(capi, stacks);
            }

            capi.Event.EnqueueMainThreadTask(() =>
            {
                categoryCodes.Add("craftable");
                overviewGui?.Dispose();
                initOverviewGui();

                if (!opened || SingleComposer != detailViewGui) return;

                initDetailGui();
            }, "Handbook.CraftableInfoFinish");
        }

        protected ItemStack[] getRecipeOutputItemStacks()
        {
            List<ItemStack> outputstacks = [];
            IRecipeBase[] recipes = [
                ..capi.World.GridRecipes,
                ..capi.GetKnappingRecipes(),
                ..capi.GetClayformingRecipes(),
                ..capi.GetBarrelRecipes()
            ];

            foreach (var recipe in recipes)
            {
                if (recipe.RecipeOutput?.ResolvedItemStack == null) continue;
                outputstacks.Add(recipe.RecipeOutput.ResolvedItemStack);
            }

            foreach (var recipe in capi.GetCookingRecipes())
            {
                if (recipe.CooksInto?.ResolvedItemStack == null) continue;
                outputstacks.Add(recipe.CooksInto.ResolvedItemStack);
            }

            List<ItemStack> anvilWorkables = [];
            List<ItemStack> crucibleMeltables = [];
            var containers = workspace.containers.Select(container => new KeyValuePair<Size3f,ItemStack>(container.ItemAttributes["maxContentDimensions"].AsObject<Size3f>(), container)).Where(e => e.Key != null).ToArray();
            int maxFuelTemp = workspace.handbookallfuels.Select(fuel => fuel.Collectible.GetCombustibleProperties(capi.World, fuel, null).BurnTemperature).Order().LastOrDefault();
            var dummySmeltingInv = new InventorySmelting("smelting-handbookstartup", capi);

            foreach (var stack in workspace.handbookallstacks)
            {
                if (stack == null) continue;

                outputstacks.Add(DistillationProps.ReadFrom(stack, capi.World)?.DistilledStack.ResolvedItemStack);
                var jProps = JuiceableProperties.ReadFrom(stack, capi.World);
                if (jProps != null)
                {
                    outputstacks.Add(jProps.LiquidStack.ResolvedItemStack);
                    outputstacks.Add(jProps.ReturnStack?.ResolvedItemStack);
                }

                outputstacks.Add(stack.Collectible.GetGrindingProperties(capi.World, stack)?.GroundStack?.ResolvedItemStack);
                outputstacks.Add(stack.Collectible.GetCrushingProperties(capi.World, stack)?.CrushedStack?.ResolvedItemStack);

                var bakedCode = BakingProperties.ReadFrom(stack)?.ResultCode;
                if (bakedCode != null)
                {
                    CollectibleObject bakedObj = capi.World.GetItem(new AssetLocation(bakedCode));
                    bakedObj ??= capi.World.GetBlock(new AssetLocation(bakedCode));
                    outputstacks.Add(new ItemStack(bakedObj));
                }

                var beehiveKilnProps = stack.ItemAttributes?["beehivekiln"].AsObject<Dictionary<string, JsonItemStack>>();
                if (beehiveKilnProps != null)
                {
                    foreach (var beehiveStack in beehiveKilnProps.Values)
                    {
                        if (beehiveStack?.Resolve(capi.World, "beehivekiln-burn") != true) continue;
                        outputstacks.Add(beehiveStack.ResolvedItemStack);
                    }
                }

                JsonItemStack carburizedJStack = stack.ItemAttributes?["carburizableProps"]?["carburizedOutput"]?.AsObject<JsonItemStack>(null, stack.Collectible.Code.Domain);
                if (carburizedJStack?.Resolve(capi.World, "carburizable handbook") == true) outputstacks.Add(carburizedJStack.ResolvedItemStack);

                var transProps = stack.Collectible.GetTransitionableProperties(capi.World, stack, null);
                if (transProps != null)
                {
                    outputstacks.AddRange(transProps.Select(prop => prop.TransitionedStack?.ResolvedItemStack));
                }

                var squeezeBeh = stack.Collectible.GetBehavior<CollectibleBehaviorSqueezable>();
                if (squeezeBeh != null)
                {
                    DummySlot inSlot = new DummySlot(stack);
                    outputstacks.AddRange(squeezeBeh.GetReturnStacks(inSlot)?.Select(jStack => jStack.ResolvedItemStack) ?? []);
                    outputstacks.Add(squeezeBeh.GetLiquidStack(inSlot));
                }

                var groundStoredProcessBeh = stack.Collectible.GetBehavior<CollectibleBehaviorGroundStoredProcessable>();
                if (groundStoredProcessBeh != null)
                {
                    outputstacks.AddRange(groundStoredProcessBeh.ProcessedStacks?.Select(dStack => dStack?.ResolvedItemstack) ?? []);
                    outputstacks.Add(groundStoredProcessBeh.RemainingItem?.ResolvedItemStack);
                }

                var combustibleProps = stack.Collectible.GetCombustibleProperties(capi.World, stack, null);

                if (combustibleProps != null)
                {
                    if (combustibleProps.MeltingPoint <= maxFuelTemp)
                    {
                        if (!combustibleProps.RequiresContainer) outputstacks.Add(combustibleProps.SmeltedStack?.ResolvedItemStack);
                        else
                        {
                            var filteredContainers = containers.Where(e => e.Key.CanContain(stack.Collectible.Dimensions)).Select(e => e.Value).ToArray();
                            ItemStack smeltedStack = stack.Clone();
                            smeltedStack.StackSize = combustibleProps.SmeltedRatio;
                            dummySmeltingInv.Slots[1].Itemstack = smeltedStack;

                            if (filteredContainers.Any(container => container.Collectible.CanSmelt(capi.World, dummySmeltingInv, container, null)))
                            {
                                crucibleMeltables.Add(stack);
                            }
                        }
                    }
                    else if (combustibleProps.MeltingPoint < BlockEntityBloomery.MaxTemp && combustibleProps.MeltingPoint >= BlockEntityBloomery.MinTemp)
                    {
                        outputstacks.Add(combustibleProps.SmeltedStack?.ResolvedItemStack);
                    }
                }

                if (stack.Collectible.GetCollectibleInterface<IAnvilWorkable>() != null) anvilWorkables.Add(stack);
            }

            var anvils = workspace.handbookallanvils.Select(stack => stack.Block).Where(block => block is BlockAnvil).Cast<BlockAnvil>().ToArray();
            foreach (var recipe in capi.GetSmithingRecipes())
            {
                if (recipe.RecipeOutput?.ResolvedItemStack == null) continue;
                foreach (var stack in anvilWorkables)
                {
                    var combustibleProps = stack?.Collectible?.GetCombustibleProperties(capi.World, stack, null);
                    float? workableTemp = stack.Collectible.Attributes?["workableTemperature"]?.AsObject<float?>(null);
                    if (workableTemp == null && combustibleProps == null) continue;
                    workableTemp ??= combustibleProps.MeltingPoint / 2f;

                    if (workableTemp > maxFuelTemp) continue;
                    var workable = stack.Collectible.GetCollectibleInterface<IAnvilWorkable>();
                    if (anvils.Any(anvil => workable?.GetRequiredAnvilTier(stack) > anvil.MetalTier)) continue;
                    outputstacks.Add(recipe.RecipeOutput.ResolvedItemStack);
                    break;
                }
            }

            foreach (var mold in workspace.handbookallmolds)
            {
                foreach (var metal in crucibleMeltables)
                {
                    outputstacks.AddRange(CollectibleBehaviorHandbookTextAndExtraInfo.GetMoldedOutput(capi.World, mold, metal));
                }
            }

            return outputstacks.Where(stack => stack != null).ToArray();
        }

        protected override GuiTab[] genTabs(out int curTab)
        {
            List<GuiTab> tabs = new List<GuiTab>();

            tabs.Add(new HandbookTab()
            {
                DataInt = 0,
                Name = Lang.Get("handbook-category-tutorials"),
                CategoryCode = "tutorial"
            });
            tabs.Add(new HandbookTab()
            {
                PaddingTop = GuiElement.scaled(20),
                DataInt = 0,
                Name = Lang.Get("handbook-category-everything"),
                CategoryCode = null
            });

            curTab = currentCatgoryCode == "tutorial" ? 0 : 1;

            categoryCodes.Remove("tutorial");

            for (int i = 0; i < categoryCodes.Count; i++)
            {
                int index = tabs.Count;

                tabs.Add(new HandbookTab()
                {
                    DataInt = index,
                    Name = Lang.Get("handbook-category-" + categoryCodes[i]),
                    CategoryCode = categoryCodes[i]
                });

                if (currentCatgoryCode == categoryCodes[i])
                {
                    curTab = index;
                }
            }

            return tabs.ToArray();
        }

    }
}
