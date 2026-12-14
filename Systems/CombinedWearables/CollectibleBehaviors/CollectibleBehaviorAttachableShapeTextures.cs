using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace Vintagestory.GameContent;

public class CollectibleBehaviorAttachableShapeTexturesFromAttributes : CollectibleBehavior, IAttachableShapeTextures
{
    public CollectibleBehaviorAttachableShapeTexturesFromAttributes(CollectibleObject collObj) : base(collObj)
    {
    }


    protected Dictionary<string, CompositeTexture> textures { get; set; } = [];

    protected Dictionary<string, string> macrosesDefaultValues { get; set; } = [];


    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        macrosesDefaultValues = properties["macroses"].AsObject(macrosesDefaultValues);

        JsonObject texturesJson = properties["textures"];

        if (texturesJson.Token is not JObject texturesObject) return;

        foreach ((string textureCode, JToken? textureToken) in texturesObject)
        {
            if (textureToken == null) continue;

            CompositeTexture? texture = new JsonObject(textureToken).AsObject<CompositeTexture>(null, collObj.Code.Domain);

            if (texture == null) continue;

            textures[textureCode] = texture;
        }
    }

    public virtual void CollectTextures(ItemStack stack, out Dictionary<string, CompositeTexture>? texturesByCode)
    {
        Dictionary<string, string> macrosValues = [];
        foreach ((string macros, string defaultValue) in macrosesDefaultValues)
        {
            string value = stack.Attributes.GetString(macros, defaultValue) ?? defaultValue;
            macrosValues[macros] = value;
        }

        texturesByCode = [];
        foreach ((string textureCode, CompositeTexture texture) in textures)
        {
            CompositeTexture textureCopy = texture.Clone();

            foreach ((string macros, string value) in macrosValues)
            {
                textureCopy.FillPlaceholder($"{{{macros}}}", value);
            }

            texturesByCode[textureCode] = textureCopy;
        }
    }
}
