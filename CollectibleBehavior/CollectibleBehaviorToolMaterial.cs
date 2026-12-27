using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.ServerMods;
using Vintagestory.API.Common.Entities;

namespace Vintagestory.GameContent;

public class CollectibleBehaviorToolMaterial(CollectibleObject collObj) : CollectibleBehavior(collObj), IContainedMeshSource, IAttachableToEntity, IHandBookPageCodeProvider
{
    private readonly Dictionary<string, MultiTextureMeshRef> materialMeshes = [];
    private readonly Dictionary<string, (int GroupIndex, CompositeTexture Texture)> materialTextures = [];
    private ICoreAPI api = null!;
    private Item item = null!;
    private IAttachableToEntity? attachment;
    private string[] materialGroups = null!;

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);
        this.api = api;
        item = collObj as Item ?? throw new InvalidOperationException($"{collObj.Code} is not an item, so it cannot use the ToolMaterial behavior.");

        attachment = IAttachableToEntity.FromAttributes(collObj);

        var variants = collObj.Attributes?["materialVariants"];
        var groups = variants?["variantGroups"].AsObject<RegistryObjectVariantGroup[]>(null, collObj.Code.Domain);
        if (groups == null || groups.Length == 0) throw new InvalidOperationException($"{collObj.Code} uses the ToolMaterial behavior without material variant groups.");
        materialGroups = groups.Select(group => group.Code).ToArray();

        var textures = variants!["textures"].AsObject<Dictionary<string, CompositeTexture>>([], collObj.Code.Domain);
        foreach ((string textureCode, CompositeTexture texture) in textures)
        {
            if (!item.Textures.ContainsKey(textureCode)) throw new InvalidOperationException($"{collObj.Code} gives a material texture for undefined texture {textureCode}.");

            int[] matchingGroups = Enumerable.Range(0, materialGroups.Length).Where(index => texture.Base.Path.Contains($"{{{materialGroups[index]}}}")).ToArray();
            if (matchingGroups.Length != 1) throw new InvalidOperationException($"{collObj.Code} material texture {textureCode} must use exactly one material placeholder.");
            materialTextures[textureCode] = (matchingGroups[0], texture);
        }
    }

    public override void OnUnloaded(ICoreAPI api)
    {
        foreach (MultiTextureMeshRef mesh in materialMeshes.Values) mesh.Dispose();
        materialMeshes.Clear();
        base.OnUnloaded(api);
    }

    public override void OnCreatedByCrafting(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe, ref EnumHandling bhHandling)
    {
        var materials = (byRecipe.RecipeOutput as CraftingRecipeIngredient)?.RecipeAttributes?["toolMaterial"];
        if (materials == null || !materials.Exists) return;

        ITreeAttribute attributes = outputSlot.Itemstack!.Attributes;
        foreach (string group in materialGroups)
        {
            string? value = materials[group].AsString();
            if (value != null) attributes.SetString(group, value);
        }

        var trimPaid = materials["trimPaid"];
        if (trimPaid.Exists) attributes.SetBool("trimPaid", trimPaid.AsBool());
    }

    public string HandbookPageCodeForStack(IWorldAccessor world, ItemStack stack)
    {
        return GuiHandbookItemStackPage.PageCodeForStack(new ItemStack(stack.Collectible));
    }

    public override bool ConsumeCraftingIngredients(ItemSlot[] slots, ItemSlot outputSlot, IRecipeBase matchingRecipe, ref EnumHandling handling)
    {
        if (matchingRecipe is not GridRecipe recipe) return false;

        int refundQuantity = recipe.Attributes?["trimRefund"].AsInt() ?? 0;
        if (refundQuantity <= 0) return false;

        ItemStack? weapon = slots.Select(slot => slot.Itemstack).FirstOrDefault(stack => stack?.Collectible == collObj);
        if (weapon == null || !weapon.Attributes.GetBool("trimPaid")) return false;

        string? oldTrim = weapon.Attributes.GetString("trim");
        if (string.IsNullOrEmpty(oldTrim)) return false;

        string metal = oldTrim[(oldTrim.LastIndexOf('/') + 1)..];

        Item? refundItem = api.World.GetItem(new AssetLocation("metalbit-" + metal));
        if (refundItem == null) return false;

        ItemStack refundStack = new(refundItem, refundQuantity);

        IPlayer player = ((InventoryBasePlayer)slots[0].Inventory).Player;

        handling = EnumHandling.PreventSubsequent;

        if (recipe.ConsumeInput(player, slots, 3))
        {
            player.InventoryManager.TryGiveItemstack(refundStack, true);
            if (refundStack.StackSize > 0) api.World.SpawnItemEntity(refundStack, player.Entity.Pos.XYZ);
        }

        return true;
    }

    public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
    {
        string? materialKey = getMaterialKey(itemstack, out var material);
        if (materialKey == null) return;

        if (!materialMeshes.TryGetValue(materialKey, out MultiTextureMeshRef? mesh))
        {
            mesh = capi.Render.UploadMultiTextureMesh(genMesh(capi, material ?? [materialKey], capi.ItemTextureAtlas));
            materialMeshes[materialKey] = mesh;
        }
        renderinfo.ModelRef = mesh;
    }

    public MeshData GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos? atBlockPos)
    {
        return genMesh((ICoreClientAPI)api, getMaterialValues(slot.Itemstack), targetAtlas);
    }

    public string GetMeshCacheKey(ItemSlot slot)
    {
        return collObj.Code.ToShortString() + "-" + getMaterialKey(slot.Itemstack, out _);
    }

    public bool IsAttachable(Entity toEntity, ItemStack itemStack) => attachment?.IsAttachable(toEntity, itemStack) == true;

    public string? GetCategoryCode(ItemStack stack) => attachment?.GetCategoryCode(stack);

    public CompositeShape? GetAttachedShape(ItemStack stack, Entity? onentity, string slotCode) => attachment?.GetAttachedShape(stack, onentity, slotCode);

    public string[]? GetDisableElements(ItemStack stack) => attachment?.GetDisableElements(stack);

    public string[]? GetKeepElements(ItemStack stack) => attachment?.GetKeepElements(stack);

    public int RequiresBehindSlots
    {
        get => attachment?.RequiresBehindSlots ?? 0;
        set => attachment?.RequiresBehindSlots = value;
    }

    public string GetTexturePrefixCode(ItemStack stack)
    {
        return attachment?.GetTexturePrefixCode(stack) ?? (collObj.Code.ToShortString() + "-" + getMaterialKey(stack, out _) + "-");
    }

    public void CollectTextures(ItemStack stack, Shape shape, string texturePrefixCode, Dictionary<string, CompositeTexture> intoDict)
    {
        attachment?.CollectTextures(stack, shape, texturePrefixCode, intoDict);

        string?[]? material = getMaterialValues(stack);
        if (material == null) return;

        foreach (var (textureCode, variant) in materialTextures)
        {
            CompositeTexture? texture = resolveTexture(variant, material);
            if (texture != null) intoDict[texturePrefixCode + textureCode] = texture;
        }
    }

    private MeshData genMesh(ICoreClientAPI capi, string?[]? material, ITextureAtlasAPI targetAtlas)
    {
        Shape shape = capi.TesselatorManager.GetCachedShape(item.Shape.Base);
        Dictionary<string, CompositeTexture> textures = [];
        foreach (var entry in shape.Textures) textures[entry.Key] = new CompositeTexture { Base = entry.Value };
        foreach (var entry in item.Textures) textures[entry.Key] = entry.Value;

        FastSmallDictionary<string, int> mapping = new(textures.Count);
        foreach ((string textureCode, CompositeTexture baseTexture) in textures)
        {
            CompositeTexture? texture = material != null && materialTextures.TryGetValue(textureCode, out var variant)
                ? resolveTexture(variant, material)
                : null;

            texture ??= baseTexture.Clone();

            if (!targetAtlas.GetOrInsertTexture(texture, out int textureId, out _))
            {
                throw new InvalidOperationException($"Could not load material texture {texture.Base} for {collObj.Code}.");
            }
            mapping[textureCode] = textureId;
        }

        capi.Tesselator.TesselateItem(item, out MeshData mesh, new DictionaryTextureSource { Atlas = targetAtlas, Mapping = mapping });
        return mesh;
    }

    private CompositeTexture? resolveTexture((int GroupIndex, CompositeTexture Texture) variant, string?[] material)
    {
        string? value = material[variant.GroupIndex];
        if (value == null) return null;

        CompositeTexture texture = variant.Texture.Clone();
        texture.Base.Path = RegistryObject.FillPlaceHolder(texture.Base.Path, materialGroups[variant.GroupIndex], value);
        return texture;
    }

    private string? getMaterialKey(ItemStack? stack, out string?[]? material)
    {
        material = null;
        if (materialGroups.Length == 1)
        {
            string? value = stack?.Attributes.GetString(materialGroups[0]);
            return string.IsNullOrEmpty(value) ? null : value;
        }

        material = getMaterialValues(stack);
        return material == null ? null : string.Join("-", material);
    }

    private string?[]? getMaterialValues(ItemStack? stack)
    {
        if (stack == null) return null;

        string?[]? material = null;
        for (int i = 0; i < materialGroups.Length; i++)
        {
            string? value = stack.Attributes.GetString(materialGroups[i]);
            if (string.IsNullOrEmpty(value)) continue;
            material ??= new string?[materialGroups.Length];
            material[i] = value;
        }
        return material;
    }
}
