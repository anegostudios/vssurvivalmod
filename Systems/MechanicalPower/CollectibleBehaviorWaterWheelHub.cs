using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;

namespace Vintagestory.GameContent.Mechanics
{
    public class CollectibleBehaviorWaterWheelHub(CollectibleObject collObj) : CollectibleBehavior(collObj)
    {
        ICoreAPI api = null!;
        Dictionary<string, string> wheelCodeByAxle = [];
        readonly Dictionary<AssetLocation, BlockWaterWheel> wheelByAxle = [];

        public override void Initialize(JsonObject properties)
        {
            base.Initialize(properties);
            wheelCodeByAxle = properties["wheelByAxle"].AsObject(wheelCodeByAxle);
        }

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            this.api = api;

            string domain = collObj.Code.Domain;
            foreach ((string axleCode, string wheelCode) in wheelCodeByAxle)
            {
                wheelByAxle[AssetLocation.Create(axleCode, domain)] = api.World.GetBlock(AssetLocation.Create(wheelCode, domain)) as BlockWaterWheel
                                                                      ?? throw new InvalidOperationException($"Water wheel hub {collObj.Code} has an unknown water wheel {wheelCode}");
            }
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handHandling, ref EnumHandling handling)
        {
            if (blockSel == null || api.World.BlockAccessor.GetBlock(blockSel.Position) is not BlockAxle axle) return;

            BlockWaterWheel? wheel = wheelByAxle.FirstOrDefault(entry => WildcardUtil.Match(entry.Key, axle.Code)).Value;
            if (wheel == null) return;

            string failureCode = "";
            if (!wheel.TryBuildOnAxle(api.World, ((EntityPlayer)byEntity).Player, slot, axle, blockSel.Position, ref failureCode))
            {
                (api as ICoreClientAPI)?.TriggerIngameError(this, failureCode, Lang.Get($"placefailure-{failureCode}"));
            }

            handHandling = EnumHandHandling.PreventDefault;
            handling = EnumHandling.PreventDefault;
        }
    }
}
