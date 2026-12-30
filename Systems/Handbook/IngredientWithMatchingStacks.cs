using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public class IngredientWithMatchingStacks
    {
        public CookingRecipeIngredient Ingredint;
        public ItemStack[] Stacks;

        [ThreadStatic]
        static List<ItemStack> stacksTmp;

        public static IngredientWithMatchingStacks[] ResolveNoWildcards(ICoreAPI api, CookingRecipe recipe, string sourceForErrorLogging)
        {
            IngredientWithMatchingStacks[] iwsList = new IngredientWithMatchingStacks[recipe.Ingredients.Length];
            stacksTmp ??= new();
            int i = 0;

            foreach (var ingredient in recipe.Ingredients)
            {
                stacksTmp.Clear();
                IngredientWithMatchingStacks iws = new()
                {
                    Ingredint = ingredient.Clone()
                };

                ingredient.Resolve(api.World, sourceForErrorLogging);
                foreach (var validstack in ingredient.ValidStacks)
                {
                    bool isWildCard = validstack.Code.Path.Contains('*');
                    if (isWildCard) throw new InvalidOperationException("Cannot be called on wildcarded ingredients");

                    stacksTmp.Add(validstack.ResolvedItemstack);
                }

                if (ingredient.MinQuantity <= 0) stacksTmp.Add(null);

                iws.Stacks = stacksTmp.ToArray();
                iwsList[i++] = iws;
            }

            return iwsList;
        }

        public static IngredientWithMatchingStacks[] Resolve(ICoreAPI api, CookingRecipe recipe, ItemStack[] handbookallstacks, string sourceForErrorLogging)
        {
            IngredientWithMatchingStacks[] iwsList = new IngredientWithMatchingStacks[recipe.Ingredients.Length];
            stacksTmp ??= new();
            int i = 0;

            foreach (var ingredient in recipe.Ingredients)
            {
                stacksTmp.Clear();
                IngredientWithMatchingStacks iws = new()
                {
                    Ingredint = ingredient.Clone()
                };

                ingredient.Resolve(api.World, sourceForErrorLogging);
                foreach (var astack in handbookallstacks)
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

                    stacksTmp.Add(stack);
                }

                if (ingredient.MinQuantity <= 0) stacksTmp.Add(null);
                iws.Stacks = stacksTmp.ToArray();

                iwsList[i++] = iws;
            }

            return iwsList;
        }

    }
}
