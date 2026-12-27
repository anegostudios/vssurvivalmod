using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent;

public class CollectibleBehaviorRepairable : CollectibleBehavior
{
    public CollectibleBehaviorRepairable(CollectibleObject collObj) : base(collObj)
    {
    }


    protected class IngredientByTagsEntry
    {
        public TagSet Tags { get; set; }

        public float RepairValue { get; set; } = 1;
    }


    protected API.Datastructures.OrderedDictionary<TagSet, float> ingredientsRepairValuesByTags { get; set; } = [];

    protected API.Datastructures.OrderedDictionary<string, float> ingredientsRepairValuesByWildcards { get; set; } = [];

    protected float defaultIngredientRepairValue { get; set; } = 0;

    protected string recipePathWildcard { get; set; } = "*repair*";

    protected ICoreAPI? api { get; set; }



    public override void OnLoaded(ICoreAPI api)
    {
        this.api = api;
    }

    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        IngredientByTagsEntry[] ingredientsByTags = properties["repairValuesByTags"].AsObject<IngredientByTagsEntry[]>([]);
        foreach (IngredientByTagsEntry ingredientEntry in ingredientsByTags)
        {
            ingredientsRepairValuesByTags[ingredientEntry.Tags] = ingredientEntry.RepairValue;
        }

        ingredientsRepairValuesByWildcards = properties["repairValuesByWildcards"].AsObject(ingredientsRepairValuesByWildcards);
        defaultIngredientRepairValue = properties["defaultRepairValue"].AsFloat(defaultIngredientRepairValue);
        recipePathWildcard = properties["recipePathWildcard"].AsString(recipePathWildcard);
    }

    public override void OnCreatedByCrafting(ItemSlot[] inSlots, ItemSlot outputSlot, IRecipeBase byRecipe, ref EnumHandling bhHandling)
    {
        if (outputSlot is DummySlot) return; // Prevent derp in the handbook

        if (!IsRepairRecipe(byRecipe) || outputSlot.Itemstack == null || api == null) return;

        int recipeRepairValue = GetRecipeRepairValue(byRecipe, api);

        int currentDurability = outputSlot.Itemstack.Collectible.GetRemainingDurability(outputSlot.Itemstack);
        int maxDurability = collObj.GetMaxDurability(outputSlot.Itemstack);

        if (currentDurability == maxDurability || maxDurability == 0) return;

        int durabiltiyAfterRepaired = Math.Min(maxDurability, currentDurability + recipeRepairValue);

        outputSlot.Itemstack.Collectible.SetDurability(outputSlot.Itemstack, durabiltiyAfterRepaired);

        bhHandling = EnumHandling.PreventSubsequent;
    }

    public override bool ConsumeCraftingIngredients(ItemSlot[] inSlots, ItemSlot outputSlot, IRecipeBase recipe, ref EnumHandling bhHandling)
    {
        if (outputSlot is DummySlot) return false; // Prevent derp in the handbook

        if (!IsRepairRecipe(recipe) || outputSlot.Itemstack == null) return false;

        bool containsCollectibleBehaviorWearable = collObj.GetCollectibleBehavior<CollectibleBehaviorWearable>(true) != null;

        if (!containsCollectibleBehaviorWearable) return false;

        bhHandling = EnumHandling.PreventSubsequent; // to prevent "Wearable" behavior from processing recipe

        return false;
    }

    protected virtual int GetRecipeRepairValue(IRecipeBase recipe, ICoreAPI api)
    {
        float repairValue = 0;

        foreach (IRecipeIngredient ingredient in recipe.RecipeIngredients)
        {
            int durabilityCost = 1;
            if (ingredient is CraftingRecipeIngredient craftingIngredient && craftingIngredient.IsTool)
            {
                durabilityCost = craftingIngredient.ToolDurabilityCost;
            }

            ItemStack? ingredientStack = ingredient.ResolvedItemStack;
            if (ingredientStack == null)
            {
                ingredient.ReturnedStack?.Resolve(api.World, "CollectibleBehaviorRepairable");
                ingredientStack = ingredient.ReturnedStack?.ResolvedItemStack;

                if (ingredientStack == null) return 0;
            }

            repairValue += GetIngredientRepairValue(ingredientStack) * ingredient.Quantity * durabilityCost;
        }

        return (int)Math.Ceiling(repairValue);
    }

    protected virtual float GetIngredientRepairValue(ItemStack stack)
    {
        if (stack.Collectible.Id == collObj.Id)
        {
            return 0;
        }

        float ingredientRepairValueMultiplier = stack.Collectible.Attributes?["repairValueMultiplier"].AsFloat(1) ?? 1;

        IArmorGridRepairTool? reapirTool = stack.Collectible.GetCollectibleInterface<IArmorGridRepairTool>();
        if (reapirTool != null)
        {
            bool useRepairToolEfficiency = stack.Collectible.Attributes?["useRepairToolEfficiencyInGridRepair"].AsBool(true) ?? true;
            if (useRepairToolEfficiency)
            {
                ingredientRepairValueMultiplier *= reapirTool.RepairEfficiency;
            }
        }

        foreach ((TagSet ingredientTags, float repairValue) in ingredientsRepairValuesByTags)
        {
            if (!stack.Collectible.Tags.Overlaps(ingredientTags)) continue;

            return ingredientRepairValueMultiplier * repairValue;
        }

        foreach ((string ingredientWildcard, float repairValue) in ingredientsRepairValuesByWildcards)
        {
            if (!WildcardUtil.Match(new(ingredientWildcard), stack.Collectible.Code)) continue;

            return ingredientRepairValueMultiplier * repairValue;
        }

        return defaultIngredientRepairValue * ingredientRepairValueMultiplier;
    }

    protected virtual bool IsRepairRecipe(IRecipeBase recipe)
    {
        if (recipe.Name == null) return false;

        return WildcardUtil.Match(new(recipePathWildcard), recipe.Name);
    }
}
