using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Common.Collectible.Block;

#nullable disable

namespace Vintagestory.GameContent;

public class BlockEntityBeeHiveKiln : BlockEntity, IRotatable
{
    public BlockFacing Orientation;
    private MultiblockStructure structure;
    private MultiblockStructure highlightedStructure;

    private BlockPos CenterPos;

    private bool receivesHeat;
    private float receivesHeatSmooth; // 0..1
    private bool stopParticleSpawn;
    public double TotalHoursLastUpdate;
    public double TotalHoursHeatReceived;
    public bool StructureComplete;
    private int tickCounter;
    private bool wasNotProcessing;

    private BlockPos[] particlePositions;
    private BEBehaviorDoor beBehaviorDoor;

    /// <summary>
    /// After this time the kiln gets heat damage from usage.
    ///
    /// Set to 0 to disable breakage.
    /// </summary>
    public static int KilnBreakAfterHours = 168;
    /// <summary>
    /// The time it takes to burn an item after it has been heated to at least ItemBurnTemperature
    /// </summary>
    public static int ItemBurnTimeHours = 9;
    /// <summary>
    /// Temperature (°C) needed to start the burning process convert from raw to burned
    /// </summary>
    public static int ItemBurnTemperature = 950;
    /// <summary>
    /// The max temperature (°C) the kiln and items will reach
    /// </summary>
    public static int ItemMaxTemperature = 1200;
    /// <summary>
    /// The temmperature gain per item per hour.
    /// It takes 2 hours to get from 0 to 1000 °C
    /// </summary>
    public static int ItemTemperatureGainPerHour = 500;

    private static AdvancedParticleProperties[] fireParticleProps;
    private static AdvancedParticleProperties smokeParticles = new AdvancedParticleProperties()
    {
        HsvaColor =
            new NatFloat[] { NatFloat.createUniform(0, 0), NatFloat.createUniform(0, 0), NatFloat.createUniform(40, 30), NatFloat.createUniform(220, 50) },
        OpacityEvolve = EvolvingNatFloat.create(EnumTransformFunction.QUADRATIC, -16),
        GravityEffect = NatFloat.createUniform(0, 0),
        Velocity = new NatFloat[] { NatFloat.createUniform(0f, 0.05f), NatFloat.createUniform(0.2f, 0.3f), NatFloat.createUniform(0f, 0.05f) },
        Size = NatFloat.createUniform(0.3f, 0.05f),
        Quantity = NatFloat.createUniform(0.25f, 0),
        SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, 1.5f),
        LifeLength = NatFloat.createUniform(4.5f, 0),
        ParticleModel = EnumParticleModel.Quad,
        SelfPropelled = true,
    };

    public override void Initialize(ICoreAPI api)
    {
        base.Initialize(api);
        structure = Block.Attributes["multiblockStructure"].AsObject<MultiblockStructure>();
        if (Orientation != null)
        {
            Init();
        }
    }

    public override void OnPlacementBySchematic(ICoreServerAPI api, IBlockAccessor blockAccessor, BlockPos pos, Dictionary<int, Dictionary<int, int>> replaceBlocks, int centerrockblockid,
        Block layerBlock, bool resolveImports)
    {
        base.OnPlacementBySchematic(api, blockAccessor, pos, replaceBlocks, centerrockblockid, layerBlock, resolveImports);
        // needed when a spawned in by wgen or we
        if (Orientation != null && CenterPos == null)
        {
            Init();
        }
    }

    public void Init()
    {
        int rotYDeg = Orientation.Code switch
        {
            "east" => 270,
            "west" => 90,
            "south" => 180,
            _ => 0
        };

        structure.InitForUse(rotYDeg);

        CenterPos = Pos.AddCopy(Orientation.Normali * 2);

        particlePositions = new BlockPos[10];
        var downCenter = CenterPos.Down();
        particlePositions[0] = downCenter;
        particlePositions[1] = downCenter.AddCopy(Orientation.Opposite);
        particlePositions[2] = downCenter.AddCopy(Orientation);

        particlePositions[3] = downCenter.AddCopy(Orientation.GetCW());
        particlePositions[4] = downCenter.AddCopy(Orientation.GetCW()).Add(Orientation.Opposite);
        particlePositions[5] = downCenter.AddCopy(Orientation.GetCW()).Add(Orientation);

        particlePositions[6] = downCenter.AddCopy(Orientation.GetCCW());
        particlePositions[7] = downCenter.AddCopy(Orientation.GetCCW()).Add(Orientation.Opposite);
        particlePositions[8] = downCenter.AddCopy(Orientation.GetCCW()).Add(Orientation);
        particlePositions[9] = downCenter.UpCopy(3);

        beBehaviorDoor = GetBehavior<BEBehaviorDoor>();

        if (Api is ICoreClientAPI capi)
        {
            fireParticleProps ??= Entity.FireParticleProps.DeepClone();
            capi.Event.RegisterAsyncParticleSpawner(OnAsyncParticleTick);
        }
        else
        {
            RegisterGameTickListener(OnServerTick1s, 1000);
        }
    }

    private bool OnAsyncParticleTick(float dt, IAsyncParticleManager manager)
    {
        receivesHeatSmooth = GameMath.Clamp(receivesHeatSmooth + (receivesHeat && !stopParticleSpawn ? dt / 10 : -dt / 3), 0, 1);
        if (receivesHeatSmooth == 0) return !stopParticleSpawn;

        var rnd = Api.World.Rand;
        for (int i = 0; i < fireParticleProps.Length; i++)
        {
            int index = Math.Min(fireParticleProps.Length - 1, rnd.Next(fireParticleProps.Length + 1));

            for (int j = 0; j < particlePositions.Length; j++)
            {
                var particles = fireParticleProps[index];
                var pos = particlePositions[j];

                if (j == 9)
                {
                    particles = smokeParticles;
                    particles.Quantity.avg = 0.2f;
                    particles.basePos.Set(pos.X + 0.5, pos.InternalY + 0.75, pos.Z + 0.5);
                    particles.Velocity[1].avg = (float)(0.3 + 0.3 * rnd.NextDouble()) * 2;
                    particles.PosOffset[1].var = 0.2f;
                    particles.Velocity[0].avg = (float)(rnd.NextDouble() - 0.5) / 4;
                    particles.Velocity[2].avg = (float)(rnd.NextDouble() - 0.5) / 4;
                }
                else
                {
                    particles.Quantity.avg = GameMath.Sqrt(0.5f * (index == 0 ? 0.5f : (index == 1 ? 5 : 0.6f))) / 4f;
                    particles.basePos.Set(pos.X + 0.5, pos.InternalY + 0.5, pos.Z + 0.5);
                    particles.Velocity[1].avg = (float)(0.5 + 0.5 * rnd.NextDouble()) * 2;
                    particles.PosOffset[1].var = 1;
                    particles.Velocity[0].avg = (float)(rnd.NextDouble() - 0.5);
                    particles.Velocity[2].avg = (float)(rnd.NextDouble() - 0.5);
                }

                particles.PosOffset[0].var = 0.49f;
                particles.PosOffset[2].var = 0.49f;

                manager.Spawn(particles);
            }
        }

        return true;
    }

    private void OnServerTick1s(float dt)
    {
        if (receivesHeat)
        {
            Vec3d pos = CenterPos.ToVec3d().Add(0.5, 0, 0.5);
            Entity[] entities = Api.World.GetEntitiesAround(pos, 1.75f, 3, e => e.Alive && e is EntityAgent);

            foreach (var entity in entities)
                entity.ReceiveDamage(new DamageSource()
                {
                    DamageTier = 1,
                    SourcePos = pos,
                    SourceBlock = Block,
                    Type = EnumDamageType.Fire
                }, 4);
        }

        if (++tickCounter % 3 == 0) OnServerTick3s();
    }

    private void OnServerTick3s()
    {
        var currentTotalHours = Api.World.Calendar.TotalHours;
        var minHeatHours = float.MaxValue;
        var fuelPos = new BlockPos(Pos.dimension);
        bool forceStandardSmelt = false;
        for (var j = 0; j < 9; j++)
        {
            fuelPos.Set(particlePositions[j].X, particlePositions[j].Y - 1, particlePositions[j].Z);
            var blockEntity = Api.World.BlockAccessor.GetBlockEntity(fuelPos);
            if (blockEntity == null && Api.World.BlockAccessor.GetChunkAtBlockPos(fuelPos) == null)
            {
                // if one of the fuel spots is not loaded we do not start ticking the kiln and also do not tick the fuel
                return;
            }

            float heatHours = 0;
            if (blockEntity is IExternalTickable xt)
            {
                xt.SetExternallyTicked();
            }
            if (blockEntity is BlockEntityCoalPile becp && becp.IsBurning)
            {
                heatHours = becp.GetLitHoursUntil(currentTotalHours);
                forceStandardSmelt |= ForcesStandardSmelt(Api, becp.inventory[0].Itemstack);
            }
            else if (blockEntity is BlockEntityGroundStorage gs && gs.IsBurning)
            {
                heatHours = gs.GetLitHoursUntil(currentTotalHours);
                forceStandardSmelt |= ForcesStandardSmelt(Api, gs.Inventory[0].Itemstack);
            }
            // Api.Logger.Notification($"hh {j}: {heatHours:F3}");

            minHeatHours = Math.Min(minHeatHours, heatHours);
        }
        var markDirty = false;

        var beforeReceiveHeat = receivesHeat;
        var beforeStructureComplete = StructureComplete;

        if (!receivesHeat)
        {
            TotalHoursLastUpdate = currentTotalHours;
        }

        receivesHeat = minHeatHours > 0;

        StructureComplete = structure.InCompleteBlockCount(Api.World, Pos) == 0;
        if (beforeReceiveHeat != receivesHeat || beforeStructureComplete != StructureComplete)
        {
            markDirty = true;
        }

        /// Apply anti-cheese measure if the player tries to break the
        /// structure itself instead of the door
        if (beforeStructureComplete && !StructureComplete)
        {
            ApplyAccumulatedDamage();
        }

        if (receivesHeat)
        {
            if (!StructureComplete || beBehaviorDoor.Opened)
            {
                wasNotProcessing = true;
                TotalHoursLastUpdate = currentTotalHours;
                MarkDirty();
                TickFuel();
                return;
            }

            // pause the process time while structure is incomplete or door is open (heat loss)
            if (wasNotProcessing)
            {
                wasNotProcessing = false;
                TotalHoursLastUpdate = currentTotalHours;
            }

            var hoursPassed = currentTotalHours - TotalHoursLastUpdate;

            var heatHoursReceived = Math.Max(0, GameMath.Min((float)hoursPassed, minHeatHours));

            // Api.Logger.Notification($"hhr: {heatHoursReceived:F3} hp: {hoursPassed:F3} mhh: {minHeatHours:F3}");
            // Api.Logger.Notification($"TH:{TotalHoursHeatReceived:F3} T:{currentTotalHours:F3} NTH:{TotalHoursHeatReceived+heatHoursReceived:F3}");

            TotalHoursHeatReceived += heatHoursReceived;
            updateGroundStorage(heatHoursReceived, forceStandardSmelt);
            TotalHoursLastUpdate = currentTotalHours;
            markDirty = true;
        }

        // check damage every 7 * 24h = 168 ingame hours to damage - same time as cementation furnace
        if (TotalHoursHeatReceived >= KilnBreakAfterHours)
        {
            ApplyAccumulatedDamage();
        }

        if (markDirty)
        {
            MarkDirty();
        }

        TickFuel();
    }

    private void TickFuel()
    {
        var fuelPos = new BlockPos(0);
        for (var j = 0; j < 9; j++)
        {
            fuelPos.Set(particlePositions[j].X, particlePositions[j].Y - 1, particlePositions[j].Z);
            var blockEntity = Api.World.BlockAccessor.GetBlockEntity(fuelPos);
            if (blockEntity is BlockEntityCoalPile becp && becp.IsBurning)
            {
                becp.OnExternalTick(3);
            }
            else if (blockEntity is BlockEntityGroundStorage begs && begs.IsBurning)
            {
                begs.OnExternalTick(3);
            }
        }
    }

    private void updateGroundStorage(float hoursHeatReceived, bool forceStandardSmelt)
    {
        var doorOpen = GetOpenDoors();

        for (int j = 0; j < 9; j++)
        {
            for (int i = 1; i < 4; i++)
            {
                var pos = particlePositions[j].UpCopy(i);
                var groundStorage = Api.World.BlockAccessor.GetBlockEntity<BlockEntityGroundStorage>(pos);
                if (groundStorage == null) continue;

                for (var index = 0; index < groundStorage.Inventory.Count; index++)
                {
                    var itemSlot = groundStorage.Inventory[index];
                    if (itemSlot.Empty) continue;
                    float itemHoursHeatReceived = 0;
                    var collectible = itemSlot.Itemstack.Collectible;

                    var combustibleProps = collectible.GetCombustibleProperties(Api.World, itemSlot.Itemstack, null);

                    if (combustibleProps?.SmeltedStack?.ResolvedItemstack.Block?.BlockMaterial == EnumBlockMaterial.Ceramic
                        || combustibleProps?.SmeltingType == EnumSmeltType.Fire
                        || collectible.Attributes?["beehivekiln"].Exists == true)
                    {
                        var temp = itemSlot.Itemstack.Collectible.GetTemperature(Api.World, itemSlot.Itemstack, hoursHeatReceived);
                        var tempGain = hoursHeatReceived * ItemTemperatureGainPerHour;
                        var hoursHeatingUp = (ItemBurnTemperature - temp) / ItemTemperatureGainPerHour;
                        if (hoursHeatingUp < 0)
                        {
                            hoursHeatingUp = 0;
                        }
                        if (temp < ItemMaxTemperature)
                        {
                            temp = GameMath.Min(ItemMaxTemperature, temp + tempGain);
                            collectible.SetTemperature(Api.World, itemSlot.Itemstack, temp);
                        }

                        var heatReceived = (hoursHeatReceived - hoursHeatingUp);
                        if (temp >= ItemBurnTemperature && heatReceived > 0)
                        {
                            itemHoursHeatReceived = itemSlot.Itemstack.Attributes.GetFloat("hoursHeatReceived") + heatReceived;
                            itemSlot.Itemstack.Attributes.SetFloat("hoursHeatReceived", itemHoursHeatReceived);
                        }
                        itemSlot.MarkDirty();
                    }

                    if (itemHoursHeatReceived >= ItemBurnTimeHours)
                    {
                        fireItemInGroundStorage(groundStorage, itemSlot, doorOpen.ToString(), forceStandardSmelt);
                    }
                }

                groundStorage.MarkDirty();
            }
        }
    }

    /// <summary>
    /// Fires the item in the ground storage, replacing it with the smelted version or the beehive kiln version if applicable.
    /// </summary>
    /// <param name="groundStorage"></param>
    /// <param name="itemSlot"></param>
    /// <param name="doorOpen"></param>
    /// <param name="forceStandardSmelt">If true, forces the use of the standard smelting process instead of the beehive kiln process</param>
    private void fireItemInGroundStorage(BlockEntityGroundStorage groundStorage, ItemSlot itemSlot, string doorOpen, bool forceStandardSmelt)
    {
        groundStorage.forceStorageProps = true;

        if (itemSlot != null && !itemSlot.Empty)
        {
            var rawStack = itemSlot.Itemstack;
            var rawCombustibleProps = rawStack.Collectible.GetCombustibleProperties(Api.World, rawStack, null);
            var firedStack = rawCombustibleProps?.SmeltedStack?.ResolvedItemstack;
            var kilnStack = forceStandardSmelt ? null : rawStack.Collectible.Attributes?["beehivekiln"][doorOpen].AsObject<JsonItemStack>();
            var temp = itemSlot.Itemstack.Collectible.GetTemperature(Api.World, itemSlot.Itemstack);
            if (!forceStandardSmelt && kilnStack?.Resolve(Api.World, "beehivekiln-burn") == true)
            {
                itemSlot.Itemstack = kilnStack.ResolvedItemstack.Clone();
                itemSlot.Itemstack!.StackSize = rawStack.StackSize / (rawCombustibleProps?.SmeltedRatio ?? 1);
            }
            else if (firedStack != null)
            {
                itemSlot.Itemstack = firedStack.Clone();
                itemSlot.Itemstack!.StackSize = rawStack.StackSize / rawCombustibleProps.SmeltedRatio;
            }
            itemSlot.Itemstack.Collectible.SetTemperature(Api.World, itemSlot.Itemstack, temp);
            itemSlot.MarkDirty();
        }

        groundStorage.MarkDirty(true);
    }

    protected static TagSet forceStandardSmelt = TagSet.Empty;

    /// <summary>
    /// If true, causes the bee hive kiln to smelt items into the default smelting result instead of the door-opening specific one
    /// </summary>
    /// <param name="api"></param>
    /// <param name="fuelStack"></param>
    /// <returns></returns>
    public static bool ForcesStandardSmelt(ICoreAPI api, ItemStack fuelStack)
    {
        var fuelObject = fuelStack?.Collectible;
        if (fuelObject == null) return false;

        if (forceStandardSmelt.IsEmpty)
        {
            api.CollectibleTagRegistry.TryCreateTagSet(out forceStandardSmelt, "smeltbehavior-forcestandard");
        }

        return forceStandardSmelt.Overlaps(fuelObject.GetTags(fuelStack));
    }

    private int GetOpenDoors()
    {
        var backDoorPos = CenterPos.AddCopy(Orientation.Normali * 2).Up();
        var rightDoorPos = CenterPos.AddCopy(Orientation.GetCW().Normali * 2).Up();
        var leftDoorPos = CenterPos.AddCopy(Orientation.GetCCW().Normali * 2).Up();
        var doorOpen = 0;
        foreach (var doorPos in new[] { backDoorPos, rightDoorPos, leftDoorPos })
        {
            var door = Api.World.BlockAccessor.GetBlock(doorPos);

            if (door.Variant["state"] != null && door.Variant["state"] == "opened")
            {
                doorOpen++;
            }
        }

        return doorOpen;
    }

    public void Interact(IPlayer byPlayer)
    {
        if (Api is not ICoreClientAPI capi) return;

        bool sneaking = byPlayer.WorldData.EntityControls.ShiftKey;

        int damagedTiles = 0;
        int wrongTiles = 0;
        int incompleteCount = 0;
        BlockPos posMain = Pos;

        // set up incompleteCount (etc) for both orientations and pick whichever is more complete
        if (!sneaking)
        {
            incompleteCount = structure.InCompleteBlockCount(Api.World, Pos,
                (haveBlock, wantLoc) =>
                {
                    var firstCodePart = haveBlock.FirstCodePart();
                    if ((firstCodePart == "refractorybricks" || firstCodePart == "claybricks" || firstCodePart == "refractorybrickgrating") && haveBlock.Variant["state"] == "damaged")
                    {
                        damagedTiles++;
                    }
                    else wrongTiles++;
                }
            );

            if (incompleteCount > 0)
                highlightedStructure = structure;
        }

        if (!sneaking && incompleteCount > 0)
        {
            if (wrongTiles > 0 && damagedTiles > 0)
            {
                capi.TriggerIngameError(this, "incomplete",
                    Lang.Get("Structure is not complete, {0} blocks are missing or wrong, {1} tiles are damaged!", wrongTiles, damagedTiles));
            }
            else
            {
                if (wrongTiles > 0)
                {
                    capi.TriggerIngameError(this, "incomplete",
                        Lang.Get("Structure is not complete, {0} blocks are missing or wrong!", wrongTiles));
                }
                else
                {
                    if (damagedTiles == 1)
                    {
                        capi.TriggerIngameError(this, "incomplete",
                            Lang.Get("Structure is not complete, {0} tile is damaged!", damagedTiles));
                    }
                    else
                    {
                        capi.TriggerIngameError(this, "incomplete",
                            Lang.Get("Structure is not complete, {0} tiles are damaged!", damagedTiles));
                    }
                }
            }

            highlightedStructure.HighlightIncompleteParts(Api.World, byPlayer, posMain);
            return;
        }

        highlightedStructure?.ClearHighlights(Api.World, byPlayer);
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
    {
        base.FromTreeAttributes(tree, worldAccessForResolve);

        receivesHeat = tree.GetBool("receivesHeat");
        TotalHoursLastUpdate = tree.GetDouble("totalHoursLastUpdate");
        StructureComplete = tree.GetBool("structureComplete");
        Orientation = BlockFacing.FromFirstLetter(tree.GetString("orientation"));
        TotalHoursHeatReceived = tree.GetDouble("totalHoursHeatReceived");

        if (Api is ICoreClientAPI && structure.TransformedOffsets == null)    // In multiplayer, other players receiving this BE will not yet have called Init() - see also BlockBeeHiveKilnDoor.placeDoor() method which is called only on the client placing the door
        {
            Init();
        }
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);

        tree.SetBool("receivesHeat", receivesHeat);
        tree.SetDouble("totalHoursLastUpdate", TotalHoursLastUpdate);
        tree.SetBool("structureComplete", StructureComplete);
        tree.SetString("orientation", Orientation.Code);
        tree.SetDouble("totalHoursHeatReceived", TotalHoursHeatReceived);
    }

    public override void OnBlockRemoved()
    {
        stopParticleSpawn = true;
        base.OnBlockRemoved();

        if (Api is ICoreClientAPI capi)
        {
            highlightedStructure?.ClearHighlights(Api.World, capi.World.Player);
        }

        if (Api is ICoreServerAPI sapi)
        {
            for (int j = 0; j < 9; j++)
            {
                var pos = particlePositions[j].DownCopy();
                var blockEntity = Api.World.BlockAccessor.GetBlockEntity(pos);
                if (blockEntity is IExternalTickable xt)
                {
                    xt.SetInternallyTicked();
                }
            }
        }
    }

    public override void OnBlockUnloaded()
    {
        stopParticleSpawn = true;
        base.OnBlockUnloaded();

        if (Api is ICoreClientAPI capi)
        {
            highlightedStructure?.ClearHighlights(Api.World, capi.World.Player);
        }
    }

    public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
    {
        if (GetBehavior<BEBehaviorDoor>().Opened)
        {
            dsc.AppendLine(Lang.Get("Door must be closed for firing!"));
        }

        if (!StructureComplete)
        {
            dsc.AppendLine(Lang.Get("Structure incomplete! Can't get hot enough, paused."));
            return;
        }

        if (receivesHeat)
        {
            dsc.AppendLine(Lang.Get("cementationfurnace-receivesheat"));
        }
        else
        {
            dsc.AppendLine(Lang.Get("Ready to be fired. Ignite 3x3 piles of coal below. (progress will proceed once all 9 piles have ignited)"));
        }

        if (TotalHoursHeatReceived > 0)
        {
            dsc.AppendLine(Lang.Get("Firing: for {0:0.##} hours", TotalHoursHeatReceived));
        }
    }

    public void OnTransformed(IWorldAccessor worldAccessor, ITreeAttribute tree, int degreeRotation, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping,
        EnumAxis? flipAxis)
    {
        var orientation = BlockFacing.FromFirstLetter(tree.GetString("orientation"));
        var horizontalRotated = orientation.GetHorizontalRotated(-degreeRotation - 180);
        tree.SetString("orientation", horizontalRotated.Code);

        var rotateYRad = tree.GetFloat("rotateYRad");
        rotateYRad = (rotateYRad - degreeRotation * GameMath.DEG2RAD) % GameMath.TWOPI;
        tree.SetFloat("rotateYRad", rotateYRad);
    }

    /// Anti-cheese:
    ///
    /// Apply all accumulated damage before resetting the timer.
    /// Prevents simply breaking and replacing components from
    /// stopping all damage.
    ///
    /// This is important for the beehive kiln because its function is not
    /// applied in discrete chunks like the cementation furnace, where breaking
    /// it before the timer is up has no value and just wastes fuel.
    public void ApplyAccumulatedDamage()
    {
        if (KilnBreakAfterHours <= 0) return;

        bool markDirty = false;
        double timeMul = TotalHoursHeatReceived / KilnBreakAfterHours;
        TotalHoursHeatReceived = 0;

        structure.WalkMatchingBlocks(Api.World, Pos, (block, pos) =>
        {
            float heatResistance = block.Attributes?["heatResistance"].AsFloat(1) ?? 1;

            if (Api.World.Rand.NextDouble() > 1 - (1 - heatResistance) * timeMul)
            {
                Block nowBlock = Api.World.GetBlock(block.CodeWithVariant("state", "damaged"));
                Api.World.BlockAccessor.SetBlock(nowBlock.Id, pos);
                StructureComplete = false;
                markDirty = true;
            }
        });

        if (markDirty) MarkDirty();
    }
}
