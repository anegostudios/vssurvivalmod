using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent;

public class CollectibleBehaviorTypedTexture : CollectibleBehavior, IContainedMeshSource
{
    protected ICoreClientAPI capi;
    protected string[] materialTypes;
    protected string[] defaults;
    protected string[] translationEntries;
    public CompositeShape CompositeShape;
    public Dictionary<string, string> TextureMapping;

    public CollectibleBehaviorTypedTexture(CollectibleObject collObj) : base(collObj)
    {
    }

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);

        capi = api as ICoreClientAPI;

        materialTypes = collObj.Attributes?["materialTypes"].AsArray<string>();
        if (materialTypes == null || materialTypes.Length == 0)
        {
            throw new InvalidOperationException("materialTypes must be set and non-empty");
        }

        defaults = collObj.Attributes?["defaults"].AsArray<string>();
        if (defaults == null || defaults.Length != materialTypes.Length)
        {
            throw new InvalidOperationException("defaults must be set and the same length as materialTypes");
        }

        translationEntries = collObj.Attributes?["translationEntries"].AsArray<string>();

        if (translationEntries == null || translationEntries.Length != defaults.Length)
        {
            throw new InvalidOperationException("translationEntries must be set and the same length as materialTypes");
        }

        TextureMapping = collObj.Attributes?["textureMapping"].AsObject<Dictionary<string, string>>();
        var defaultcshape = collObj.ItemClass == EnumItemClass.Item ? (collObj as Item).Shape : (collObj as Block).Shape;
        CompositeShape = collObj.Attributes?["shape"].AsObject<CompositeShape>(defaultcshape);
    }

    protected string getDictKey(ItemStack stack)
    {
        var dictKey = "";
        if (materialTypes != null)
        {
            for (int i = 0; i < materialTypes.Length; i++)
            {
                dictKey += "-" + materialTypes[i] + "" + stack.Attributes.GetString(materialTypes[i]);
            }
        }

        return dictKey;
    }

    public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
    {
        var meshes = ObjectCacheUtil.GetOrCreate<Dictionary<string, MultiTextureMeshRef>>(capi, "typedtextureMeshRefs" + collObj.Code, () => []);
        var dictKey = getDictKey(itemstack);

        if (!meshes.TryGetValue(dictKey, out renderinfo.ModelRef))
        {
            var meshdata = GenMesh(renderinfo.InSlot, capi.ItemTextureAtlas, null);
            renderinfo.ModelRef = meshes[dictKey] = capi.Render.UploadMultiTextureMesh(meshdata);
        }
    }

    public Dictionary<string, string> GetMaterials(ItemStack itemstack)
    {
        Dictionary<string, string> materials = new Dictionary<string, string>();
        for (int i = 0; i < materialTypes.Length; i++)
        {
            materials[materialTypes[i]] = itemstack.Attributes.GetString(materialTypes[i], defaults[i]);
        }

        return materials;
    }

    public override void GetHeldItemName(StringBuilder sb, ItemStack itemStack)
    {
        string materialKey = string.Empty;
        List<object> materialNames = [];

        for (int i = 0; i < materialTypes.Length; i++)
        {
            if (translationEntries[i] == null) continue;

            materialKey = $"{materialKey}-{materialTypes[i]}";

            string material = itemStack.Attributes.GetString(materialTypes[i], defaults[i]);
            materialNames.Add(Lang.Get(translationEntries[i].Replace("{" + materialTypes[i] + "}", material)));
        }

        string name = Lang.GetMatchingIfExists($"{collObj.Code.Domain}:{itemStack.Class.ToString().ToLowerInvariant()}-{collObj.Code.Path}{materialKey}", materialNames.ToArray());
        if (name == null) return;

        sb.Clear();
        sb.Append(name);
    }


    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        if (inSlot.Itemstack == null) return;
        for (int i = 0; i < materialTypes.Length; i++)
        {
            if (translationEntries[i] == null) continue;

            string material = inSlot.Itemstack.Attributes.GetString(materialTypes[i], defaults[i]);

            string materialLangEntry = translationEntries[i].Replace("{" + materialTypes[i] + "}", material);
            dsc.AppendLine(Lang.Get("materialtype-" + materialTypes[i], Lang.Get(materialLangEntry)));
        }
    }

    public MeshData GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos atBlockPos)
    {
        var shape = capi.TesselatorManager.GetCachedShape(CompositeShape.Base);
        Dictionary<string, string> materials = GetMaterials(slot.Itemstack);

        var typedTextureSource = new TypedTextureSource(capi, capi.BlockTextureAtlas, collObj.Code.Domain, TextureMapping, materials);
        capi.Tesselator.TesselateShape(new TesselationMetaData()
        {
            TexSource = typedTextureSource,
            TypeForLogging = "CollectibleBehaviorTypedTextureMesh",
            SelectiveElements = CompositeShape.SelectiveElements,
            IgnoreElements = CompositeShape.IgnoreElements
        }, shape, out var meshdata);

        return meshdata;
    }

    public string GetMeshCacheKey(ItemSlot slot)
    {
        return slot.Itemstack.Collectible.Code.ToShortString() + "-" + getDictKey(slot.Itemstack);
    }
}
