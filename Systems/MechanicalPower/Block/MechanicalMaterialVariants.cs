using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.ServerMods;

namespace Vintagestory.GameContent.Mechanics
{
    public class MechanicalMaterialVariants
    {
        public RegistryObjectVariantGroup[] VariantGroups { get; set; } = [];

        // Textures that change with the material, each naming one variant group as a placeholder such as {metal}.
        public Dictionary<string, CompositeTexture> Textures { get; set; } = [];

        // We allow defining the creative inventory stacks here so that it can be easily filled in without needing tons of JSON
        public CreativeTabAndStackList[] CreativeInventoryStacks { get; set; } = [];
    }
}
