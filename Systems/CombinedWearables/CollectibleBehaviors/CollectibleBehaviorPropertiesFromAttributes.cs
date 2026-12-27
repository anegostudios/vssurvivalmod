using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent;

public class CustomTextureSource : ITexPositionSource
{
    public CustomTextureSource(ICoreClientAPI clientApi, ITextureAtlasAPI atlas, Dictionary<string, CompositeTexture> textures, ITexPositionSource? fallbackSource = null)
    {
        api = clientApi;
        this.atlas = atlas;
        this.textures = insertTextures(atlas, textures, clientApi);
    }



    protected ICoreClientAPI api { get; set; }

    protected ITextureAtlasAPI atlas { get; set; }

    public Dictionary<string, CompositeTexture> textures { get; set; }

    public Dictionary<string, TextureAtlasPosition> positions { get; set; } = [];

    public Size2i AtlasSize => atlas.Size;



    protected ITexPositionSource? fallbackSource { get; set; }



    public TextureAtlasPosition? this[string textureCode]
    {
        get
        {
            if (positions.TryGetValue(textureCode, out TextureAtlasPosition? position))
            {
                return position;
            }

            return fallbackSource?[textureCode];
        }
    }


    protected virtual Dictionary<string, CompositeTexture> insertTextures(ITextureAtlasAPI targetAtlas, Dictionary<string, CompositeTexture> texturesToCollect, ICoreAPI api)
    {
        Dictionary<string, CompositeTexture> collectedTextures = [];

        foreach ((string code, CompositeTexture texture) in texturesToCollect)
        {
            CompositeTexture textureCopy = texture.Clone();
            collectedTextures[code] = textureCopy;
            targetAtlas.GetOrInsertTexture(textureCopy, out int textureSubid, out TextureAtlasPosition? position);
            textureCopy.Baked.TextureSubId = textureSubid;

            positions[code] = position;
        }

        return collectedTextures;
    }
}



public class CollectibleBehaviorPropertiesFromAttributes : CollectibleBehavior, IAttachableShapeTextures, IContainedMeshSource
{
    public CollectibleBehaviorPropertiesFromAttributes(CollectibleObject collObj) : base(collObj)
    {
    }



    protected Dictionary<string, CompositeTexture> textures { get; set; } = [];

    protected Dictionary<string, string> macrosDefaultValues { get; set; } = [];

    protected CompositeShape? collectibleShape { get; set; } = null;

    protected ICoreClientAPI? clientApi { get; set; }

    protected HashSet<EnumItemRenderTarget> targets { get; set; } = [EnumItemRenderTarget.Gui, EnumItemRenderTarget.HandTp, EnumItemRenderTarget.HandTpOff, EnumItemRenderTarget.Ground];

    protected bool replaceAttachedShape { get; set; } = false;

    protected List<string> descriptionEntries { get; set; } = [];



    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        macrosDefaultValues = properties["macros"].AsObject(macrosDefaultValues);
        targets = properties["targets"].AsObject(targets);
        collectibleShape = properties["shape"].AsObject(collectibleShape);
        descriptionEntries = properties["description"].AsObject(descriptionEntries);

        JsonObject texturesJson = properties["textures"];
        if (texturesJson.Token is JObject texturesObject)
        {
            foreach ((string textureCode, JToken? textureToken) in texturesObject)
            {
                if (textureToken == null) continue;

                CompositeTexture? texture = new JsonObject(textureToken).AsObject<CompositeTexture>(null, collObj.Code.Domain);

                if (texture == null) continue;

                textures[textureCode] = texture;
            }
        }
    }

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);

        clientApi = api as ICoreClientAPI;
    }

    public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
    {
        if (!targets.Contains(target)) return;

        fillMacrosValues(itemstack, out Dictionary<string, string> macrosValues);

        Dictionary<string, MultiTextureMeshRef> meshes = ObjectCacheUtil.GetOrCreate<Dictionary<string, MultiTextureMeshRef>>(capi, "propertiesFromAttributesMeshRefs" + collObj.Code, () => []);
        string cacheKey = generateCacheKey(itemstack, macrosValues);

        if (!meshes.TryGetValue(cacheKey, out renderinfo.ModelRef))
        {
            MeshData? meshdata = GenMesh(renderinfo.InSlot, capi.ItemTextureAtlas, null);
            renderinfo.ModelRef = capi.Render.UploadMultiTextureMesh(meshdata);
            meshes[cacheKey] = renderinfo.ModelRef;
        }
    }

    public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
    {
        if (inSlot.Itemstack == null || descriptionEntries.Count == 0) return;

        fillMacrosValues(inSlot.Itemstack, out Dictionary<string, string> macrosValues);

        dsc.AppendLineOnce();

        foreach (string descriptionEntry in descriptionEntries)
        {
            if (descriptionEntry == "" || descriptionEntry == "\n")
            {
                dsc.AppendLine();
                continue;
            }

            string descriptionLangEntry = replaceMacros(descriptionEntry, macrosValues);
            dsc.Append(Lang.Get(descriptionLangEntry));
        }

        dsc.AppendLineOnce();
    }

    public virtual void CollectTextures(ItemStack stack, out Dictionary<string, CompositeTexture>? texturesByCode)
    {
        if (macrosDefaultValues.Count == 0)
        {
            texturesByCode = null;
            return;
        }

        fillMacrosValues(stack, out Dictionary<string, string> macrosValues);

        texturesByCode = fillTextures(macrosValues);
    }

    public virtual string GetMeshCacheKey(ItemSlot slot)
    {
        if (slot.Itemstack == null) return "";

        fillMacrosValues(slot.Itemstack, out Dictionary<string, string> macrosValues);

        return generateCacheKey(slot.Itemstack, macrosValues);
    }

    public virtual MeshData? GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos? atBlockPos)
    {
        if (clientApi == null || slot.Itemstack == null) return null;

        fillMacrosValues(slot.Itemstack, out Dictionary<string, string> macrosValues);

        ITextureAtlasAPI atlas = collObj is Item ? clientApi.ItemTextureAtlas : clientApi.BlockTextureAtlas;

        CollectTextures(slot.Itemstack, out Dictionary<string, CompositeTexture>? textures);

        CompositeShape? composite = fillShape(macrosValues);

        if (composite == null) return null;

        textures ??= [];

        CustomTextureSource textureSource = new(clientApi, atlas, textures, createFallbackTextureSource(composite, clientApi));

        TesselationMetaData metaData = new()
        {
            TexSource = textureSource,
            TypeForLogging = "CollectibleBehaviorTypedTextureMesh",
            SelectiveElements = composite.SelectiveElements,
            IgnoreElements = composite.IgnoreElements
        };

        clientApi.Tesselator.TesselateShape("PropertiesFromAttributes", collObj.Code, composite, out MeshData? meshdata, textureSource);

        return meshdata;
    }



    protected virtual void fillMacrosValues(ItemStack stack, out Dictionary<string, string> macrosValues)
    {
        macrosValues = [];
        foreach ((string macro, string defaultValue) in macrosDefaultValues)
        {
            string value = stack.Attributes.GetString(macro, defaultValue) ?? defaultValue;
            macrosValues[macro] = value;
        }
    }

    protected virtual string generateCacheKey(ItemStack stack, Dictionary<string, string> macrosValues)
    {
        StringBuilder cacheKey = new();
        cacheKey.Append("macros");
        foreach ((string macros, string value) in macrosValues)
        {
            cacheKey.Append("-");
            cacheKey.Append(value);
            cacheKey.Append("@");
            cacheKey.Append(macros);
        }
        return cacheKey.ToString();
    }

    protected virtual Dictionary<string, CompositeTexture>? fillTextures(Dictionary<string, string> macrosValues)
    {
        if (macrosDefaultValues.Count == 0)
        {
            return null;
        }

        Dictionary<string, CompositeTexture> texturesByCode = [];

        if (collObj is Item item && item.Textures != null)
        {
            foreach ((string code, CompositeTexture texture) in item.Textures)
            {
                texturesByCode[code] = texture.Clone();
            }
        }
        else if (collObj is Block block && block.Textures != null)
        {
            foreach ((string code, CompositeTexture texture) in block.Textures)
            {
                texturesByCode[code] = texture.Clone();
            }
        }

        foreach ((string textureCode, CompositeTexture texture) in textures)
        {
            CompositeTexture textureCopy = texture.Clone();

            foreach ((string macros, string value) in macrosValues)
            {
                textureCopy.FillPlaceholder($"{{{macros}}}", value);
            }

            texturesByCode[textureCode] = textureCopy;
        }

        return texturesByCode;
    }

    protected virtual CompositeShape? fillShape(Dictionary<string, string> macrosValues)
    {
        if (collectibleShape == null || collectibleShape.Base == null)
        {
            return (collObj as Item)?.Shape ?? (collObj as Block)?.Shape;
        }

        CompositeShape copy = collectibleShape.Clone();
        copy.Base = replaceMacros(copy.Base, macrosValues);

        if (copy.Overlays != null)
        {
            foreach (CompositeShape overlay in copy.Overlays)
            {
                overlay.Base = replaceMacros(overlay.Base, macrosValues);
            }
        }

        if (copy.Alternates != null)
        {
            foreach (CompositeShape alternate in copy.Alternates)
            {
                alternate.Base = replaceMacros(alternate.Base, macrosValues);
            }
        }

        return copy;
    }

    protected virtual AssetLocation replaceMacros(AssetLocation path, Dictionary<string, string> macrosValues)
    {
        AssetLocation copy = path.Clone();
        copy.Path = replaceMacros(copy.Path, macrosValues);
        return copy;
    }

    protected virtual string replaceMacros(string path, Dictionary<string, string> macrosValues)
    {
        foreach ((string macro, string value) in macrosValues)
        {
            path = path.Replace($"{{{macro}}}", value);
        }
        return path;
    }

    protected virtual ITexPositionSource? createFallbackTextureSource(CompositeShape compositeShape, ICoreClientAPI api)
    {
        AssetLocation shapePath = compositeShape.Base.CopyWithPathPrefixAndAppendixOnce("shapes/", ".json");

        Shape? shape = Shape.TryGet(api, shapePath);

        if (shape == null) return null;

        return new ShapeTextureSource(api, shape, shapePath);
    }
}
