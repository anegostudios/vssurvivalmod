using System;
using System.Numerics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;


namespace Vintagestory.GameContent;


public class CollectibleBehaviorPlaceableEntity : CollectibleBehavior
{
    public CollectibleBehaviorPlaceableEntity(CollectibleObject collObj) : base(collObj)
    {
    }


    public float PlacedEntityYawOffsetDeg { get; set; } = 0;

    public AssetLocation? PlacedEntityCode { get; set; } = null;

    public bool PlaceAtBlockCenter { get; set; } = false;

    public bool FaceCardinalDirections { get; set; } = false;

    public bool FreePlaceOnShift { get; set; } = false;

    public SoundAttributes? PlaceSound { get; set; }


    public override void Initialize(JsonObject properties)
    {
        base.Initialize(properties);

        PlacedEntityYawOffsetDeg = properties["placedEntityYawOffset"]?.AsFloat() ?? 0;
        PlaceAtBlockCenter = properties["placeAtBlockCenter"]?.AsBool(PlaceAtBlockCenter) ?? PlaceAtBlockCenter;
        FaceCardinalDirections = properties["faceCardinalDirections"]?.AsBool(FaceCardinalDirections) ?? FaceCardinalDirections;
        FreePlaceOnShift = properties["freePlaceOnShift"]?.AsBool(FreePlaceOnShift) ?? FreePlaceOnShift;
        string? placedEntityCode = properties["placedEntityCode"]?.AsString();
        if (placedEntityCode != null)
        {
            PlacedEntityCode = new(placedEntityCode);
        }
        else
        {
            PlacedEntityCode = collObj.Code;
        }

        PlaceSound = properties["placeSound"].AsObject<SoundAttributes?>(null, collObj.Code.Domain, false);
    }

    public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection? blockSel, EntitySelection? entitySel, bool firstEvent, ref EnumHandHandling handHandling, ref EnumHandling handling)
    {
        if (blockSel == null || PlacedEntityCode == null) return;

        IPlayer? player = byEntity.World.PlayerByUid((byEntity as EntityPlayer)?.PlayerUID);

        GetPlacedEntityOrientation(byEntity, blockSel, out Vec3d placedPosition, out float placedYaw);

        BlockPos positionToPlaceAt = new((int)placedPosition.X, (int)placedPosition.Y, (int)placedPosition.Z);

        if (player != null && !byEntity.World.Claims.TryAccess(player, positionToPlaceAt, EnumBlockAccessFlags.BuildOrBreak))
        {
            slot.MarkDirty();
            return;
        }

        if (player == null || player.WorldData.CurrentGameMode != EnumGameMode.Creative)
        {
            slot.TakeOut(1);
            slot.MarkDirty();
        }

        if (!TryPlaceEntity(PlacedEntityCode, byEntity, placedPosition, placedYaw)) return;
        
        if (player != null && PlaceSound != null)
        {
            byEntity.World.PlaySoundAt(PlaceSound.Value, placedPosition.X, placedPosition.Y, placedPosition.Z, byEntity.Pos.Dimension, player);
        }
        else if (PlaceSound != null)
        {
            byEntity.World.PlaySoundAt(PlaceSound.Value, placedPosition.X, placedPosition.Y, placedPosition.Z, byEntity.Pos.Dimension);
        }

        handHandling = EnumHandHandling.PreventDefaultAction;
        handling = EnumHandling.PreventDefault;
    }

    public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot, ref EnumHandling handling)
    {
        handling = EnumHandling.Handled;

        if (FreePlaceOnShift && (PlaceAtBlockCenter || FaceCardinalDirections))
        {
            return
            [
                new()
                {
                    ActionLangCode = "heldhelp-place",
                    MouseButton = EnumMouseButton.Right
                },
                new()
                {
                    ActionLangCode = "heldhelp-freeplace",
                    MouseButton = EnumMouseButton.Right,
                    HotKeyCode = "shift"
                }
            ];
        }

        return
        [
            new()
            {
                ActionLangCode = "heldhelp-place",
                MouseButton = EnumMouseButton.Right
            }
        ];
    }

    public virtual bool TryPlaceEntity(AssetLocation entityCode, EntityAgent byEntity, Vec3d placedPosition, float placedYaw)
    {
        EntityProperties? type = byEntity.World.GetEntityType(PlacedEntityCode);
        Entity? entity = byEntity.World.ClassRegistry.CreateEntity(type);

        if (entity == null) return false;

        entity.Pos.X = placedPosition.X;
        entity.Pos.Y = placedPosition.Y;
        entity.Pos.Z = placedPosition.Z;
        entity.Pos.Yaw = placedYaw;

        if (byEntity is EntityPlayer player && player.PlayerUID != null)
        {
            entity.WatchedAttributes.SetString("ownerUid", player.PlayerUID);
        }

        byEntity.World.SpawnEntity(entity);

        return true;
    }

    public virtual void GetPlacedEntityOrientation(EntityAgent byEntity, BlockSelection blockSel, out Vec3d placedPosition, out float placedYaw)
    {
        double x = blockSel.FullPosition.X;
        double y = blockSel.Position.Y + (blockSel.DidOffset ? 0 : blockSel.Face.Normali.Y);
        double z = blockSel.FullPosition.Z;

        placedPosition = new Vec3d(x, y, z);

        placedYaw = byEntity.Pos.Yaw + GameMath.DEG2RAD * PlacedEntityYawOffsetDeg;

        bool freePlace = FreePlaceOnShift && byEntity.Controls.ShiftKey;

        if (!freePlace && PlaceAtBlockCenter)
        {
            placedPosition.X = Math.Floor(placedPosition.X) + 0.5;
            placedPosition.Z = Math.Floor(placedPosition.Z) + 0.5;
        }

        if (!freePlace && FaceCardinalDirections)
        {
            float quarterRotations = MathF.Floor((placedYaw + GameMath.PIHALF / 2) / GameMath.PIHALF);
            placedYaw = quarterRotations * GameMath.PIHALF;
        }
    }
}
