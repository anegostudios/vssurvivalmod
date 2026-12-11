using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent
{
    public class BlockCookedContainerBase : BlockContainer, IBlockMealContainer, IContainedInteractable, IContainedCustomName, IHandBookPageCodeProvider
    {
        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            ObjectCacheUtil.GetOrCreate<ItemStack[]>(api, "mealcontainers", () =>
            {
                return [.. api.World.Collectibles.Where(obj => obj.Attributes?.IsTrue("mealContainer") == true)
                                                 .SelectMany(obj => obj.GetHandBookStacks(api as ICoreClientAPI) ?? [])];
            });
        }

        public void SetContents(string? recipeCode, float servings, ItemStack containerStack, ItemStack[] stacks)
        {
            base.SetContents(containerStack, stacks);

            containerStack.Attributes.SetFloat("quantityServings", servings);
            if (recipeCode != null) containerStack.Attributes.SetString("recipeCode", recipeCode);
        }


        public void SetContents(string? recipeCode, ItemStack containerStack, ItemStack?[] stacks, float quantityServings = 1)
        {
            base.SetContents(containerStack, stacks);

            if (recipeCode == null)
            {
                containerStack.Attributes.RemoveAttribute("recipeCode");
            }
            else
            {
                containerStack.Attributes.SetString("recipeCode", recipeCode);
            }

            containerStack.Attributes.SetFloat("quantityServings", quantityServings);
        }



        public float GetQuantityServings(IWorldAccessor world, ItemStack byItemStack)
        {
            return (float)byItemStack.Attributes.GetDecimal("quantityServings");
        }

        public void SetQuantityServings(IWorldAccessor world, ItemStack byItemStack, float value)
        {
            if (value <= 0f)
            {
                SetRecipeCode(world, byItemStack, null);
                return;
            }
            byItemStack.Attributes.SetFloat("quantityServings", value);
        }


        public CookingRecipe? GetCookingRecipe(IWorldAccessor world, ItemStack? containerStack)
        {
            return api.GetCookingRecipe(GetRecipeCode(world, containerStack));
        }

        public string? GetRecipeCode(IWorldAccessor world, ItemStack? containerStack)
        {
            return containerStack?.Attributes.GetString("recipeCode");
        }

        /// <summary>
        /// When code is null, will delete the attribtues recipeCode, quantityServings and contents
        /// </summary>
        /// <param name="world"></param>
        /// <param name="containerStack"></param>
        /// <param name="code"></param>
        public void SetRecipeCode(IWorldAccessor world, ItemStack containerStack, string? code)
        {
            if (code == null)
            {
                containerStack.Attributes.RemoveAttribute("recipeCode");
                containerStack.Attributes.RemoveAttribute("quantityServings");
                containerStack.Attributes.RemoveAttribute("contents");
                return;
            }
            containerStack.Attributes.SetString("recipeCode", code);
        }

        internal float GetServings(IWorldAccessor world, ItemStack? byItemStack)
        {
            return (float)(byItemStack?.Attributes.GetDecimal("quantityServings") ?? 0);
        }

        internal void SetServings(IWorldAccessor world, ItemStack byItemStack, float value)
        {
            byItemStack.Attributes.SetFloat("quantityServings", value);
        }

        internal void SetServingsMaybeEmpty(IWorldAccessor world, ItemSlot potslot, float value)
        {
            SetQuantityServings(world, potslot.Itemstack!, value);
            if (value <= 0f)
            {
                string? emptyCode = Attributes["emptiedBlockCode"].AsString();
                if (emptyCode != null)
                {
                    Block? emptyPotBlock = world.GetBlock(new AssetLocation(emptyCode));
                    if (emptyPotBlock != null) potslot.Itemstack = new ItemStack(emptyPotBlock);
                }
            }
        }

        public CookingRecipe? GetMealRecipe(IWorldAccessor world, ItemStack? containerStack)
        {
            string? recipecode = GetRecipeCode(world, containerStack);
            return api.GetCookingRecipe(recipecode);
        }


        public void ServeIntoBowl(Block selectedBlock, BlockPos pos, ItemSlot potslot, IWorldAccessor world)
        {
            if (world.Side == EnumAppSide.Client) return;

            string? code = selectedBlock.Attributes["mealBlockCode"].AsString();
            Block? mealblock = api.World.GetBlock(new AssetLocation(code));
            ArgumentNullException.ThrowIfNull(mealblock);

            world.BlockAccessor.SetBlock(mealblock.BlockId, pos);

            if (api.World.BlockAccessor.GetBlockEntity(pos) is not IBlockEntityMealContainer bemeal) return;

            if (tryMergeServingsIntoBE(bemeal, potslot)) return;

            bemeal.RecipeCode = GetRecipeCode(world, potslot.Itemstack);

            ItemStack[] myStacks = GetNonEmptyContents(api.World, potslot.Itemstack);
            for (int i = 0; i < myStacks.Length; i++)
            {
                bemeal.inventory[i].Itemstack = myStacks[i].Clone();
            }

            float quantityServings = GetServings(world, potslot.Itemstack);
            float servingsToTransfer = Math.Min(quantityServings, selectedBlock.Attributes["servingCapacity"].AsFloat(1));

            bemeal.QuantityServings = servingsToTransfer;

            SetServingsMaybeEmpty(world, potslot, quantityServings - servingsToTransfer);

            potslot.MarkDirty();
            bemeal.MarkDirty(true);
        }


        public override int GetMergableQuantity(ItemStack sinkStack, ItemStack sourceStack, EnumMergePriority priority)
        {
            if (priority != EnumMergePriority.AutoMerge &&
                (sourceStack?.Block is IBlockMealContainer || (sourceStack?.Collectible?.Attributes?.IsTrue("mealContainer") ?? false)) &&
                GetServings(api.World, sinkStack) > 0)
                return Math.Max(1, Math.Min(MaxStackSize - sinkStack.StackSize, sourceStack.StackSize));

            return base.GetMergableQuantity(sinkStack, sourceStack, priority);
        }

        public override void TryMergeStacks(ItemStackMergeOperation op)
        {
            if (op.SourceSlot.Itemstack!.Block is IBlockMealContainer || op.SourceSlot.Itemstack.Collectible.Attributes?.IsTrue("mealContainer") == true)
            {
                if (op.CurrentPriority != EnumMergePriority.DirectMerge)
                {
                    if (Math.Min(MaxStackSize - op.SinkSlot.Itemstack!.StackSize, op.SourceSlot.Itemstack.StackSize) > 0)
                        base.TryMergeStacks(op);
                    return;
                }

                ItemStack? bufferStack = null;
                if (op.SourceSlot.Itemstack.StackSize > 1)
                {
                    bufferStack = op.SourceSlot.TakeOut(op.SourceSlot.Itemstack.StackSize - 1);
                }

                if (ServeIntoStack(op.SourceSlot, op.SinkSlot, op.World))
                {
                    // only do TryGive on server since it will sync to the client which otherwise causes duplicated ghost stacks
                    if (api is ICoreServerAPI && op.ActingPlayer?.Entity.TryGiveItemStack(bufferStack) == false)
                    {
                        op.World.SpawnItemEntity(bufferStack, op.ActingPlayer.Entity.Pos.AsBlockPos);
                    }
                }
                else
                {
                    DummySlot bufferSlot = new(bufferStack);
                    bufferSlot.TryPutInto(op.World, op.SourceSlot);
                    if (Math.Min(MaxStackSize - op.SinkSlot.Itemstack!.StackSize, op.SourceSlot.Itemstack.StackSize) > 0)
                        base.TryMergeStacks(op);
                }

                return;
            }

            base.TryMergeStacks(op);
        }


        private bool tryMergeServingsIntoBE(IBlockEntityMealContainer bemeal, ItemSlot potslot)
        {
            ItemStack[] myStacks = GetNonEmptyContents(api.World, potslot.Itemstack);

            string? hisRecipeCode = bemeal.RecipeCode;
            ItemStack[] hisStacks = bemeal.GetNonEmptyContentStacks();
            float hisServings = bemeal.QuantityServings;

            string? ownRecipeCode = GetRecipeCode(api.World, potslot.Itemstack);
            float servingCapacity = (bemeal as BlockEntity)?.Block.Attributes["servingCapacity"].AsFloat(1) ?? 1;

            // Empty
            if (hisStacks == null || hisServings == 0) return false;
            // Different ingredient quantity
            if (myStacks.Length != hisStacks.Length) return true;
            // Different recipe
            if (ownRecipeCode != hisRecipeCode) return true;
            // No more empty space
            float remainingPlaceableServings = servingCapacity - hisServings;
            if (remainingPlaceableServings <= 0) return true;
            // Different ingredients
            for (int i = 0; i < myStacks.Length; i++)
            {
                if (!myStacks[i].Equals(api.World, hisStacks[i], GlobalConstants.IgnoredStackAttributes))
                {
                    return true;
                }
            }


            // Ok merge transition states
            for (int i = 0; i < hisStacks.Length; i++)
            {
                ItemStackMergeOperation op = new ItemStackMergeOperation(api.World, EnumMouseButton.Left, 0, EnumMergePriority.ConfirmedMerge, myStacks[i].StackSize);
                op.SourceSlot = new DummySlot(myStacks[i]);
                op.SinkSlot = new DummySlot(hisStacks[i]);
                hisStacks[i].Collectible.TryMergeStacks(op);
            }

            // Now increase serving siize
            float quantityServings = GetServings(api.World, potslot.Itemstack);
            float movedservings = Math.Min(remainingPlaceableServings, quantityServings);
            bemeal.QuantityServings = hisServings + movedservings;

            SetServingsMaybeEmpty(api.World, potslot, quantityServings - movedservings);

            potslot.MarkDirty();
            bemeal.MarkDirty(true);

            return true;
        }



        public bool ServeIntoStack(ItemSlot bowlSlot, ItemSlot potslot, IWorldAccessor world)
        {
            float quantityServings = GetServings(world, potslot.Itemstack);
            string? ownRecipeCode = GetRecipeCode(world, potslot.Itemstack);
            float servingCapacity = bowlSlot.Itemstack?.Block.Attributes["servingCapacity"].AsFloat(1) ?? 1;

            // Merge existing servings
            if (bowlSlot.Itemstack?.Block is IBlockMealContainer mealcont)
            {
                ItemStack[] myStacks = GetNonEmptyContents(api.World, potslot.Itemstack);

                string? hisRecipeCode = mealcont.GetRecipeCode(world, bowlSlot.Itemstack);
                ItemStack[] hisStacks = mealcont.GetNonEmptyContents(world, bowlSlot.Itemstack);
                float hisServings = mealcont.GetQuantityServings(world, bowlSlot.Itemstack);

                if (hisStacks != null && hisServings > 0)
                {
                    if (myStacks.Length != hisStacks.Length) return false;

                    if (ownRecipeCode != hisRecipeCode) return false;

                    float remainingPlaceableServings = servingCapacity - hisServings;
                    if (remainingPlaceableServings <= 0) return false;

                    for (int i = 0; i < myStacks.Length; i++)
                    {
                        if (!myStacks[i].Equals(world, hisStacks[i], GlobalConstants.IgnoredStackAttributes))
                        {
                            return false;
                        }
                    }

                    if (world.Side == EnumAppSide.Client) return true;

                    // Ok merge transition states
                    for (int i = 0; i < hisStacks.Length; i++)
                    {
                        ItemStackMergeOperation op = new ItemStackMergeOperation(world, EnumMouseButton.Left, 0, EnumMergePriority.ConfirmedMerge, myStacks[i].StackSize);
                        op.SourceSlot = new DummySlot(myStacks[i]);
                        op.SinkSlot = new DummySlot(hisStacks[i]);
                        hisStacks[i].Collectible.TryMergeStacks(op);
                    }

                    // Now increase serving size
                    float movedservings = Math.Min(remainingPlaceableServings, quantityServings);
                    mealcont.SetQuantityServings(world, bowlSlot.Itemstack, hisServings + movedservings);

                    SetServingsMaybeEmpty(world, potslot, quantityServings - movedservings);

                    potslot.Itemstack?.Attributes.RemoveAttribute("sealed");
                    potslot.MarkDirty();
                    bowlSlot.MarkDirty();

                    return true;
                }
            }

            if (bowlSlot.Itemstack?.Block is BlockLiquidContainerTopOpened)
            {
                var content = GetContents(world, bowlSlot.Itemstack);
                if (content?.Length > 0)
                {
                    return false;
                }
            }

            if (world.Side == EnumAppSide.Client) return true;
            ItemStack[] stacks = GetContents(api.World, potslot.Itemstack);
            string? code = bowlSlot.Itemstack?.Block.Attributes["mealBlockCode"].AsString();
            if (code == null) return false;
            Block? mealblock = api.World.GetBlock(new AssetLocation(code));

            float servingsToTransfer = Math.Min(quantityServings, servingCapacity);

            ItemStack stack = new ItemStack(mealblock);
            (mealblock as IBlockMealContainer)?.SetContents(ownRecipeCode, stack, stacks, servingsToTransfer);

            SetServingsMaybeEmpty(world, potslot, quantityServings - servingsToTransfer);
            potslot.Itemstack?.Attributes.RemoveAttribute("sealed");
            potslot.MarkDirty();

            bowlSlot.Itemstack = stack;
            bowlSlot.MarkDirty();
            return true;
        }

        public string GetContainedName(ItemSlot inSlot, int quantity)
        {
            return GetHeldItemName(inSlot.Itemstack);
        }

        public string GetContainedInfo(ItemSlot inSlot)
        {
            var world = api.World;

            CookingRecipe? recipe = GetMealRecipe(world, inSlot.Itemstack);
            float servings = inSlot.Itemstack?.Attributes.GetFloat("quantityServings") ?? 0;

            ItemStack[] stacks = GetNonEmptyContents(world, inSlot.Itemstack);

            if (stacks.Length == 0)
            {
                return Lang.Get("contained-empty-container", inSlot.GetStackName());
            }

            if (inSlot.Itemstack?.Block is not Block contBlock) return Lang.Get("unknown");

            var emptyCode = contBlock.Attributes?["emptiedBlockCode"].AsString();
            string emptyName = new ItemStack(emptyCode == null ? contBlock : api.World.GetBlock(emptyCode)).GetName();
            bool rotten = MealMeshCache.ContentsRotten(stacks);

            if (servings > 0 || rotten)
            {
                string message = "contained-food-servings";
                string outputName = recipe?.GetOutputName(world, stacks) ?? stacks[0].GetName();

                if (recipe?.CooksInto != null)
                {
                    message = "contained-nonfood-portions";
                    int index = outputName.IndexOf('\n');
                    if (index > 0) outputName = outputName.Substring(0, index);
                }
                else if (rotten)
                {
                    message = "contained-food-singleservingmax"; // This lets me show the "Rotten Food" name without the "1 serving of" text
                    outputName = Lang.Get("Rotten Food");
                    servings = 1;
                }

                return Lang.Get(message, Math.Round(servings, 1), outputName, emptyName, PerishableInfoCompactContainer(api, inSlot));
            }

            return Lang.Get("contained-foodstacks-insideof", Lang.Get("meal-ingredientlist-" + stacks.Length, [.. stacks.Select(stack => Lang.Get("{0}x {1}", stack.StackSize, stack.GetName()))]), emptyName) + PerishableInfoCompactContainer(api, inSlot);
        }



        public virtual bool OnContainedInteractStart(BlockEntity be, ItemSlot slot, IPlayer byPlayer, BlockSelection blockSel)
        {
            var targetSlot = byPlayer.InventoryManager.ActiveHotbarSlot;
            if (targetSlot.Empty) return false;

            if ((targetSlot.Itemstack.Collectible.Attributes?.IsTrue("mealContainer") == true || targetSlot.Itemstack.Block is IBlockMealContainer) && GetServings(api.World, slot.Itemstack) > 0)
            {
                bool served = false;
                if (targetSlot.StackSize > 1)
                {
                    targetSlot = new DummySlot(targetSlot.TakeOut(1));
                    byPlayer.InventoryManager.ActiveHotbarSlot.MarkDirty();
                    served = ServeIntoStack(targetSlot, slot, api.World);
                    if (!byPlayer.InventoryManager.TryGiveItemstack(targetSlot.Itemstack, true))
                    {
                        api.World.SpawnItemEntity(targetSlot.Itemstack, byPlayer.Entity.Pos.XYZ);
                    }
                }
                else
                {
                    // Try to put meals into other crocks instead of taking them out.
                    // Makes interacting with shelves nicer since you can put a semi-full
                    // crock in front of a full one.
                    if (targetSlot.Itemstack.Block is BlockCrock)
                    {
                        served = ServeIntoStack(slot, targetSlot, api.World);
                    }
                    else
                    {
                        served = ServeIntoStack(targetSlot, slot, api.World);
                    }
                }

                slot.MarkDirty();
                be.MarkDirty(true);
                return be is BlockEntityGroundStorage ? true : served;
            }



            return false;
        }

        public virtual WorldInteraction[] GetContainedInteractionHelp(BlockEntity be, ItemSlot slot, IPlayer byPlayer, BlockSelection blockSel)
        {
            bool notProtected = true;

            if (be.Api.World.Claims != null && be.Api.World is IClientWorldAccessor clientWorld && clientWorld.Player?.WorldData.CurrentGameMode == EnumGameMode.Survival)
            {
                EnumWorldAccessResponse resp = clientWorld.Claims.TestAccess(clientWorld.Player, blockSel.Position, EnumBlockAccessFlags.Use);
                if (resp != EnumWorldAccessResponse.Granted) notProtected = false;
            }

            if (notProtected) return
            [
                new() {
                    ActionLangCode = "blockhelp-cookedcontainer-takefood",
                    HotKeyCode = null,
                    MouseButton = EnumMouseButton.Right,
                    Itemstacks = ObjectCacheUtil.TryGet<ItemStack[]>(api, "mealcontainers")
                }
            ];

            return [];
        }

        public virtual string HandbookPageCodeForStack(IWorldAccessor world, ItemStack stack)
        {
            if (GetRecipeCode(world, stack) is string code) return "handbook-mealrecipe-" + code;
            return GuiHandbookItemStackPage.PageCodeForStack(stack);
        }

        protected override ItemSlot GetContentInDummySlot(ItemSlot inslot, ItemStack itemstack)
        {
            DummyInventory dummyInv = new DummyInventory(api);
            ItemSlot dummySlot = new DummySlot(itemstack, dummyInv);
            dummySlot.MarkedDirty += () => { inslot.Inventory?.DidModifyItemSlot(inslot); return true; };

            dummyInv.OnAcquireTransitionSpeed += (transType, stack, mulByConfig) =>
            {
                float mul = inslot.Inventory?.InvokeTransitionSpeedDelegates(transType, stack, mulByConfig) ?? 1;
                if (transType != EnumTransitionType.Perish) mul = 0;
                return mul * GetContainingTransitionModifierContained(api.World, inslot, transType);
            };

            return dummySlot;
        }

        public static ItemStack[] TooltipMealStacks(ICoreAPI api)
        {
            // We want to create different random meals for all cooking pot and crock variants,
            // We pick out just one random recipe to use for all meals for performance reasons
            return ObjectCacheUtil.GetOrCreate(api, "tooltipMealStacks", () =>
            {
                CookingRecipe[] recipes = api.GetCookingRecipes().Where(recipe => recipe.CooksInto == null).ToArray();
                var selRecipe = recipes[api.World.Rand.Next(recipes.Length)];
                var possibleStacks = api.World.Collectibles.Select(obj => new ItemStack(obj));
                List<ItemStack> mealContainers = [];
                foreach (var block in api.World.Blocks)
                {
                    if (block is not BlockCookedContainerBase) continue;
                    if (block.Attributes?["isDirtyPot"].AsBool() == true) continue;
                    mealContainers.Add(new ItemStack(block));
                }

                Dictionary<CookingRecipeIngredient, HashSet<ItemStack?>> valStacksByIng = [];

                foreach (var ingredient in selRecipe.Ingredients!)
                {
                    HashSet<ItemStack?> ingredientStacks = [];

                    ingredient.Resolve(api.World, "tooltip recipe randomizer");
                    foreach (var astack in possibleStacks)
                    {
                        if (ingredient.GetMatchingStack(astack) is not CookingRecipeStack vstack) continue;

                        ItemStack stack = astack.Clone();
                        stack.StackSize = vstack.StackSize;

                        if (BlockLiquidContainerBase.GetContainableProps(stack) is WaterTightContainableProps props)
                        {
                            stack.StackSize *= (int)(props.ItemsPerLitre * ingredient.PortionSizeLitres);
                        }

                        ingredientStacks.Add(stack);
                    }

                    var validStacks = ingredient.ValidStacks.Select(vStack => vStack.ResolvedItemstack).Where(stack => stack != null);

                    foreach (var vstack in validStacks)
                    {
                        if (vstack == null) continue;
                        ItemStack stack = vstack.Clone();

                        if (BlockLiquidContainerBase.GetContainableProps(stack) is WaterTightContainableProps props)
                        {
                            stack.StackSize *= (int)(props.ItemsPerLitre * ingredient.PortionSizeLitres);
                        }

                        ingredientStacks.Add(stack);
                    }

                    if (ingredient.MinQuantity <= 0) ingredientStacks.Add(null);

                    valStacksByIng.Add(ingredient.Clone(), ingredientStacks);
                }

                List<ItemStack> tooltipStacks = [];
                foreach (var mealStack in mealContainers)
                {
                    (mealStack.Block as BlockCookedContainerBase)?.SetContents(selRecipe.Code, mealStack, selRecipe.GenerateRandomMeal(api, ref valStacksByIng, null));
                    tooltipStacks.Add(mealStack);
                }

                valStacksByIng = null;
                return tooltipStacks.ToArray();
            });
        }
    }

}
