using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent.Mechanics
{
    public class BlockInlineClutch : BlockTransmission
    {
        CompositeShape engagedShape = null!;
        // Indexed by engaged, then which halves have a shaft to couple to.
        readonly CompositeShape[] shaftShapes = new CompositeShape[2 * 4];

        public string[] HalfElements { get; private set; } = null!;

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            engagedShape = Shape.Clone();
            engagedShape.Base = AssetLocation.Create(Attributes["engagedShape"].AsString(), Code.Domain);

            HalfElements = Attributes["halfElements"].AsObject<string[]>() ?? throw new InvalidOperationException($"Inline clutch {Code} has no halfElements");
            for (int i = 0; i < shaftShapes.Length; i++)
            {
                CompositeShape shape = (i < 4 ? Shape : engagedShape).Clone();
                List<string> elements = [];
                if ((i & 1) != 0) elements.Add(HalfElements[0]);
                if ((i & 2) != 0) elements.Add(HalfElements[1]);
                shape.SelectiveElements = [.. elements];
                shaftShapes[i] = shape;
            }
        }

        public CompositeShape GetShaftShape(bool engaged, bool withFirstHalf, bool withSecondHalf)
        {
            return shaftShapes[(engaged ? 4 : 0) + (withSecondHalf ? 2 : 0) + (withFirstHalf ? 1 : 0)];
        }

        public MeshData GetFrameMesh(ICoreClientAPI capi, ITesselatorAPI tesselator, ItemStack? stack, bool engaged)
        {
            Dictionary<string, MeshData> meshes = ObjectCacheUtil.GetOrCreate(capi, "inlineClutchFrameMeshes", () => new Dictionary<string, MeshData>());
            string key = $"{Code}-{GetMaterialKey(stack)}-{engaged}";
            if (meshes.TryGetValue(key, out MeshData? mesh)) return mesh;

            CompositeShape frameShape = engaged ? engagedShape : Shape;
            string sourceForLogging = $"{Code} frame";
            Shape shape = API.Common.Shape.TryGet(capi, frameShape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json"));
            tesselator.TesselateShape(sourceForLogging, shape, out mesh, GetMaterialTextureSource(capi, shape, sourceForLogging, stack), new Vec3f(frameShape.rotateX, frameShape.rotateY, frameShape.rotateZ), selectiveElements: frameShape.SelectiveElements);
            return meshes[key] = mesh;
        }

        public override void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face)
        {
            GetBEBehavior<BEBehaviorMPTransmission>(pos)?.UpdateClutchHalves();
        }

        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            GetBEBehavior<BEBehaviorMPTransmission>(pos)?.UpdateClutchHalves();
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            BEBehaviorMPTransmission? clutch = GetBEBehavior<BEBehaviorMPTransmission>(blockSel.Position);
            if (clutch == null) return base.OnBlockInteractStart(world, byPlayer, blockSel);

            clutch.SetEngaged(!clutch.engaged);
            world.PlaySoundAt(new AssetLocation("sounds/effect/woodswitch.ogg"), blockSel.Position, 0, byPlayer);
            return true;
        }
    }
}
