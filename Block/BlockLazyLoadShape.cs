using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

#nullable disable

namespace Vintagestory.GameContent;

class BlockLoreMural : BlockLazyLoadShape
{
    string loreCode;
    List<int> chapterIds;

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);
        loreCode = Attributes["loreCode"].AsString();
        chapterIds = Attributes["chapterIds"].AsArray<int>().ToList();
    }

    public override void OnBeingLookedAt(IPlayer byPlayer, BlockSelection blockSel, bool firstTick)
    {
        if (firstTick && api.Side == EnumAppSide.Server && !string.IsNullOrEmpty(loreCode))
        {
            var jour = api.ModLoader.GetModSystem<ModJournal>();
            var discovery = new LoreDiscovery() { Code = loreCode, ChapterIds = chapterIds };
            jour.TryDiscoverLore(discovery, byPlayer as IServerPlayer);
        }
    }
}

class BlockLazyLoadShape : Block
{
    ICoreClientAPI capi;
    CompositeShape runtimeLoadShape;
    MeshData runtimeMesh;

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);
        capi = api as ICoreClientAPI;

        runtimeLoadShape = new CompositeShape()
        {
            Base = AssetLocation.Create(Attributes["lazyLoadShape"].ToString(), Code.Domain).WithLocationPrefixOnce("shapes/").WithPathAppendixOnce(".json"),
            rotateX = Shape.rotateX,
            rotateY = Shape.rotateY,
            rotateZ = Shape.rotateZ
        };
    }

    public override void OnJsonTesselation(ref MeshData sourceMesh, ref int[] lightRgbsByCorner, BlockPos pos, Block[] chunkExtBlocks, int extIndex3d)
    {
        if (runtimeMesh == null)
        {
            Shape shape = capi.Assets.TryGet(runtimeLoadShape.Base).ToObject<Shape>();
            capi.Tesselator.TesselateShape("lazyloadshapeblock", shape, out runtimeMesh, new ShapeTextureSource(capi, shape, runtimeLoadShape.Base), runtimeLoadShape.RotateXYZCopy);
        }

        sourceMesh = runtimeMesh;
    }
}
