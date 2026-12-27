using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent.Mechanics
{
    public class BlockLargeGear3m : BlockMPBase, IHandBookPageCodeProvider
    {
        static readonly BlockFacing[][] axleFacings = [getFacesOnAxis(EnumAxis.X), getFacesOnAxis(EnumAxis.Y), getFacesOnAxis(EnumAxis.Z)];
        static readonly BlockFacing[][] ringFacings = [getFacesOffAxis(EnumAxis.X), getFacesOffAxis(EnumAxis.Y), getFacesOffAxis(EnumAxis.Z)];

        public const int RimTeeth = 44;
        const int pinionTeeth = 24;
        const float pinionRadius = 0.66667f;

        public const int AxleIndex = 0;
        public const string BodyAttribute = "largeGearBody";
        public const string AxleAttribute = "largeGearAxle";
        public BlockAxle LegacyAxle { get; private set; }
        public CompositeShape BodyShape { get; private set; }
        public CompositeShape CollisionShape { get; private set; }

        public override void OnLoaded(ICoreAPI api)
        {
            string code = Attributes?["axleBlockCode"].AsString();
            if (code != null) LegacyAxle = api.World.GetBlock(AssetLocation.Create(code, Code.Domain)) as BlockAxle;
            BodyShape = Shape?.Clone();
            BodyShape?.SelectiveElements = Attributes?["bodyElements"].AsArray<string>();
            PlacedPriorityInteract = true;
            CollisionShape = Attributes?["collisionShape"].AsObject<CompositeShape>(null, Code.Domain);
            if (CollisionShape != null)
            {
                CollisionShape.rotateX = Shape.rotateX;
                CollisionShape.rotateY = Shape.rotateY;
                CollisionShape.rotateZ = Shape.rotateZ;
            }
            base.OnLoaded(api);
        }

        public MechanicalRotor CreateRotor(ICoreAPI api, BlockPos pos, System.Func<Block, BlockPos, bool> ignoreTerrain)
        {
            return new MechanicalRotor(api, pos, MechanicalRotor.GetRotationAxis(GetGearAxis(this)), CollisionShape) { IgnoreTerrain = ignoreTerrain };
        }

        public override Cuboidf[] GetCollisionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            if (blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPLargeGear3m>()?.Rotor != null) return [];
            return base.GetCollisionBoxes(blockAccessor, pos);
        }

        public override Cuboidf[] GetSelectionBoxes(IBlockAccessor blockAccessor, BlockPos pos)
        {
            var gear = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPLargeGear3m>();
            return gear?.RotorSelectionBoxes ?? base.GetSelectionBoxes(blockAccessor, pos);
        }

        public static void SetAxle(ItemStack gear, ItemStack axle)
        {
            if (axle == null)
            {
                gear.Attributes.RemoveAttribute(AxleAttribute);
                gear.Attributes.SetBool(BodyAttribute, true);
                return;
            }

            ItemStack fitted = axle.Clone();
            fitted.StackSize = 1;
            gear.Attributes.SetItemstack(AxleAttribute, fitted);
            gear.Attributes.RemoveAttribute(BodyAttribute);
        }

        public override void OnCreatedByCrafting(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe)
        {
            base.OnCreatedByCrafting(allInputSlots, outputSlot, byRecipe);
            foreach (ItemSlot slot in allInputSlots)
            {
                if (slot.Itemstack?.Block is not BlockAxle) continue;

                SetAxle(outputSlot.Itemstack, slot.Itemstack);
                return;
            }
        }

        public override void OnLoadCollectibleMappings(IWorldAccessor worldForResolve, ItemSlot inSlot, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, bool resolveImports)
        {
            base.OnLoadCollectibleMappings(worldForResolve, inSlot, oldBlockIdMapping, oldItemIdMapping, resolveImports);
            ItemStack gear = inSlot.Itemstack;
            if (gear.Attributes.HasAttribute(AxleAttribute) && !canFitAxle(gear.Attributes.GetItemstack(AxleAttribute))) SetAxle(gear, null);
        }

        public string HandbookPageCodeForStack(IWorldAccessor world, ItemStack stack)
        {
            ItemStack wheel = new(this);
            string wood = stack.Attributes.GetString("wood");
            if (wood != null) wheel.Attributes.SetString("wood", wood);
            return GuiHandbookItemStackPage.PageCodeForStack(wheel);
        }

        public override string GetHeldItemName(ItemStack itemStack)
        {
            string name = base.GetHeldItemName(itemStack);
            return itemStack.Attributes.GetBool(BodyAttribute) ? Lang.Get("largegear-body-name", name) : name;
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            ItemStack gear = inSlot.Itemstack;
            if (gear.Attributes.GetBool(BodyAttribute))
            {
                dsc.AppendLine(Lang.Get("placefailure-largegear-noaxle"));
                return;
            }

            ItemStack axle = gear.Attributes.GetItemstack(AxleAttribute);
            if (axle != null && (axle.Block != null || axle.ResolveBlockOrItem(world))) dsc.AppendLine(Lang.Get("helddesc-largegearaxle", axle.GetName()));
        }

        protected override string getInventoryMeshKey(ItemStack stack)
        {
            string wood = GetMaterialKey(stack);
            if (stack.Attributes.GetBool(BodyAttribute)) return $"{wood}-body";

            ItemStack axle = stack.Attributes.GetItemstack(AxleAttribute);
            return axle == null ? wood : $"{wood}-axle-{axle.Attributes.GetString("wood")}";
        }

        protected override (CompositeShape Shape, IDictionary<string, CompositeTexture> Textures) getInventoryModel(ItemStack stack)
        {
            var (shape, textures) = base.getInventoryModel(stack);
            if (stack.Attributes.GetBool(BodyAttribute)) return (BodyShape, textures);

            ItemStack axle = stack.Attributes.GetItemstack(AxleAttribute);
            if (axle != null)
            {
                textures ??= new Dictionary<string, CompositeTexture>(Textures);
                textures["axle"] = (MaterialProperties.GetMaterialTextures(axle) ?? Textures)["axle"];
            }
            return (shape, textures);
        }

        public BEBehaviorMPSpurGear GetPinion(IWorldAccessor world, BlockPos pos, BlockFacing ringFace)
        {
            if (ringFace.Axis == GetGearAxis(this)) return null;

            var principal = world.BlockAccessor.GetBlockEntity(pos) as BELargeGear3m;
            if (principal?.GetBehavior<BEBehaviorMPLargeGear3m>()?.HasAxle == false) return null;

            BlockPos ringPos = pos.AddCopy(ringFace);
            if (principal?.HasGearAt(world.Api, ringPos) == true) return null;

            BEBehaviorMPSpurGear spur = world.BlockAccessor.GetBlockEntity(ringPos.Add(ringFace))?.GetBehavior<BEBehaviorMPSpurGear>();
            if (spur == null || spur.ExternalSpurFaceCount != 1 || spur.Facing != GetStubFacing(this).Opposite) return null;
            if (!spur.TryGetExternalSpur(spur.Facing, out int teeth, out float radius) || teeth != pinionTeeth || Math.Abs(radius - pinionRadius) > 0.001f) return null;

            return HasCompatibleConnector(spur.Block as BlockMPBase) ? spur : null;
        }

        // The axle ends, with the end that counts as inverted last, see BEBehaviorMPLargeGear3m.IsRimInverted().
        // That is south, east and down, so only the X pair comes out of ALLFACES the wrong way round.
        static BlockFacing[] getFacesOnAxis(EnumAxis axis)
        {
            var faces = BlockFacing.ALLFACES.Where(face => face.Axis == axis);
            return [..(axis == EnumAxis.X ? faces.Reverse() : faces)];
        }

        // The ring is every face that is not on the gear axis.
        static BlockFacing[] getFacesOffAxis(EnumAxis axis)
        {
            return [..BlockFacing.ALLFACES.Where(face => face.Axis != axis)];
        }

        // The orientation variant is the direction of the axle stub.
        public static BlockFacing GetStubFacing(Block block)
        {
            if (block == null) return BlockFacing.UP;
            return BlockFacing.FromFirstLetter(block.Variant["orientation"][0]) ?? BlockFacing.UP;
        }

        // The axle axis is also the normal of the gear plane.
        public static EnumAxis GetGearAxis(Block block)
        {
            return GetStubFacing(block).Axis;
        }

        public static BlockFacing[] GetAxleFacings(Block block) => axleFacings[(int)GetGearAxis(block)];

        public static BlockFacing[] GetAxleFacings(EnumAxis axis) => axleFacings[(int)axis];

        public static BlockFacing[] GetRingFacings(Block block) => ringFacings[(int)GetGearAxis(block)];

        public static BlockFacing[] GetRingFacings(EnumAxis axis) => ringFacings[(int)axis];

        // A ring step of (da, db) laid onto the plane of the gear.
        static FastVec3i getRingOffset(EnumAxis axis, int da, int db)
        {
            if (axis == EnumAxis.Z) return new FastVec3i(da, db, 0);   // XY plane
            if (axis == EnumAxis.X) return new FastVec3i(0, db, da);   // ZY plane
            return new FastVec3i(da, 0, db);   // XZ plane
        }

        static BlockFacing getRingFacing(EnumAxis axis, int da, int db)
        {
            if (axis == EnumAxis.Z)
            {
                if (da != 0) return da > 0 ? BlockFacing.EAST : BlockFacing.WEST;
                return db > 0 ? BlockFacing.UP : BlockFacing.DOWN;
            }
            if (axis == EnumAxis.X)
            {
                if (da != 0) return da > 0 ? BlockFacing.SOUTH : BlockFacing.NORTH;
                return db > 0 ? BlockFacing.UP : BlockFacing.DOWN;
            }
            if (da != 0) return da > 0 ? BlockFacing.EAST : BlockFacing.WEST;
            return db > 0 ? BlockFacing.SOUTH : BlockFacing.NORTH;
        }

        static BlockMPBase getCageGearReplacementAt(IWorldAccessor world, BlockPos pos, BlockFacing gearFace)
        {
            IBlockAccessor blockAccessor = world.BlockAccessor;
            Block block = blockAccessor.GetBlock(pos);
            BlockAngledGears gear = block as BlockAngledGears;
            if (block is BlockAngledGearMulti)
            {
                gear = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPAngledGears>()?.GetGearBlock(gearFace);
            }
            return gear?.GetGearBlock(world, true, gearFace) as BlockMPBase;
        }

        public override void DidConnectAt(IWorldAccessor world, BlockPos pos, BlockFacing face)
        {
            //TODO - change model, start with half axle but extend axle upwards to full block height if connection above
        }

        public override bool HasMechPowerConnectorAt(IWorldAccessor world, BlockPos pos, BlockFacing face, BlockMPBase forBlock)
        {
            bool axial = face.Axis == GetGearAxis(this);
            if (!axial && forBlock is BlockSpurGear) return GetPinion(world, pos, face) != null;
            var principal = world.BlockAccessor.GetBlockEntity(pos) as BELargeGear3m;
            if (principal?.GetBehavior<BEBehaviorMPLargeGear3m>()?.HasAxle == false) return false;
            return axial || principal?.HasGearAt(world.Api, pos.AddCopy(face)) == true;
        }

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref string failureCode)
        {
            // The stub points out from the face the player clicked against.
            BlockFacing stub = blockSel.Face ?? BlockFacing.UP;
            BEBehaviorMPAxle shaft = null;
            ItemStack axle = itemstack.Attributes.GetItemstack(AxleAttribute);
            if (itemstack.Attributes.GetBool(BodyAttribute))
            {
                if (!blockSel.DidOffset) shaft = world.BlockAccessor.GetBlockEntity(blockSel.Position)?.GetBehavior<BEBehaviorMPAxle>();
                if (shaft?.Block is not BlockAxle host)
                {
                    failureCode = "largegear-noaxle";
                    return false;
                }
                if (host is BlockAxleAttachmentAssembly || shaft.SpurGearFaceCount > 0)
                {
                    failureCode = "notenoughspace";
                    return false;
                }

                stub = host.GetAxleEndFromSelection(blockSel.Position, blockSel, stub);
                axle = host.OnPickBlock(world, blockSel.Position);
            }

            EnumAxis axis = stub.Axis;
            if (axle != null)
            {
                if (axle.Collectible == null) axle.ResolveBlockOrItem(world);
                if (!canFitAxle(axle))
                {
                    failureCode = "incompatibleconnector";
                    return false;
                }
            }
            if (!FitsShaftsAlong(world, blockSel.Position, stub, GetShaftMaterial(axle ?? itemstack)))
            {
                failureCode = "shaftmaterial";
                return false;
            }

            if (world.GetBlock(CodeWithVariant("orientation", $"{stub.Code[0]}")) is not BlockLargeGear3m blockToPlace)
            {
                failureCode = "notreplaceable";
                return false;
            }

            if (!blockToPlace.canPlaceBlock(world, byPlayer, blockSel, ref failureCode, axis, shaft != null, out SmallBoolArray smallGearFaces))
            {
                return false;
            }

            BlockPos ringPos = new BlockPos(blockSel.Position.dimension);
            BlockMPBase[] cageGears = new BlockMPBase[BlockFacing.ALLFACES.Length];
            foreach (BlockFacing gearFace in GetRingFacings(axis))
            {
                if (!smallGearFaces[gearFace.Index]) continue;

                cageGears[gearFace.Index] = getCageGearReplacementAt(world, ringPos.Set(blockSel.Position).Add(gearFace), gearFace);
                if (cageGears[gearFace.Index] == null)
                {
                    failureCode = "notreplaceable";
                    return false;
                }
            }

            if (blockToPlace.CollisionShape != null)
            {
                // Only these neighbours will be converted into mating cage gears.
                bool isMatingGear(Block block, BlockPos pos)
                {
                    if (block is not BlockAngledGears && block is not BlockAngledGearMulti) return false;
                    BlockFacing face = pos.FacingFrom(blockSel.Position);
                    return smallGearFaces[face.Index] && ringPos.Set(blockSel.Position).Add(face).Equals(pos);
                }

                MechanicalRotor rotor = blockToPlace.CreateRotor(api, blockSel.Position, isMatingGear);
                if (!rotor.CanFit(world, shaft?.AngleRad ?? 0, 0))
                {
                    failureCode = "notenoughspace";
                    return false;
                }
            }

            bool ok = shaft != null || blockToPlace.DoPlaceBlock(world, byPlayer, blockSel, itemstack);
            if (ok)
            {
                BlockEntity beOwn;
                if (shaft != null)
                {
                    ItemStack assembly = itemstack.Clone();
                    assembly.StackSize = 1;
                    SetAxle(assembly, axle);
                    beOwn = replaceOnShaft(world, shaft.Blockentity, blockToPlace, assembly);
                }
                else beOwn = world.BlockAccessor.GetBlockEntity(blockSel.Position);

                List<BlockFacing> connections = [];
                BlockPos connectionPos = new BlockPos(blockSel.Position.dimension);

                foreach (BlockFacing gearFace in GetRingFacings(axis))
                {
                    if (!smallGearFaces[gearFace.Index]) continue;

                    connectionPos.Set(blockSel.Position).Add(gearFace);
                    BlockMPBase toPlaceBlock = cageGears[gearFace.Index];

                    BEBehaviorMPAngledGears gear = world.BlockAccessor.GetBlockEntity(connectionPos)?.GetBehavior<BEBehaviorMPAngledGears>();
                    gear?.LeaveNetwork();
                    ItemStack gearStack = gear?.Block is BlockAngledGearMulti ? gear.RemoveGear(gearFace) : null;
                    toPlaceBlock.ExchangeBlockAt(world, connectionPos);

                    if (gearStack != null) gear.OnBlockPlaced(gearStack);

                    toPlaceBlock.DidConnectAt(world, connectionPos, gearFace.Opposite);
                    if (beOwn is BELargeGear3m largeGearBe)
                    {
                        largeGearBe.AngledGearNotAlreadyAdded(connectionPos);
                    }
                    connections.Add(gearFace);
                }

                placeFakeBlocks(world, blockSel.Position, smallGearFaces, axis);

                // Connect to an axle on either end.
                foreach (BlockFacing axleFace in GetAxleFacings(axis))
                {
                    connectionPos.Set(blockSel.Position).Add(axleFace);
                    IMechanicalPowerBlock axleBlock = world.BlockAccessor.GetBlock(connectionPos) as IMechanicalPowerBlock;
                    if (axleBlock != null && axleBlock.HasMechPowerConnectorAt(world, connectionPos, axleFace.Opposite, blockToPlace))
                    {
                        axleBlock.DidConnectAt(world, connectionPos, axleFace.Opposite);
                        connections.Add(axleFace);
                    }
                }

                BEBehaviorMPBase beMechBase = beOwn?.GetBehavior<BEBehaviorMPBase>();
                foreach (BlockFacing face in connections)
                {
                    beMechBase?.WasPlaced(face);
                }

                foreach (BlockFacing gearFace in GetRingFacings(axis))
                {
                    if (!smallGearFaces[gearFace.Index]) continue;

                    connectionPos.Set(blockSel.Position).Add(gearFace);
                    BlockMPBase cageGear = cageGears[gearFace.Index];
                    if (cageGear.GetNetwork(world, connectionPos) == null)
                    {
                        cageGear.tryConnect(world, byPlayer, connectionPos, gearFace);
                    }
                }

                foreach (BlockFacing ringFace in GetRingFacings(axis))
                {
                    blockToPlace.GetPinion(world, blockSel.Position, ringFace)?.ConnectLargeGear();
                }
            }
            return ok;
        }

        void placeFakeBlocks(IWorldAccessor world, BlockPos pos, SmallBoolArray smallGearFaces, EnumAxis axis)
        {
            Block toPlaceBlock = world.GetBlock("mpmultiblockwood");
            BlockPos tmpPos = new BlockPos(pos.dimension);

            for (int da = -1; da <= 1; da++)
            {
                for (int db = -1; db <= 1; db++)
                {
                    if (da == 0 && db == 0) continue;
                    BlockFacing ringFacing = (da != 0 && db == 0) || (da == 0 && db != 0)
                        ? getRingFacing(axis, da, db)
                        : null;
                    if (ringFacing != null && smallGearFaces[ringFacing.Index]) continue;

                    tmpPos.Set(pos).Add(getRingOffset(axis, da, db));
                    world.BlockAccessor.SetBlock(toPlaceBlock.BlockId, tmpPos);
                    BEMPMultiblock be = world.BlockAccessor.GetBlockEntity(tmpPos) as BEMPMultiblock;
                    if (be != null) be.Principal = pos;
                }
            }
        }

        bool canPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref string failureCode, EnumAxis axis, bool onAxle, out SmallBoolArray smallGearFaces)
        {
            smallGearFaces = new SmallBoolArray();
            BlockPos pos = blockSel.Position;
            if (onAxle)
            {
                if (!CanConvertAt(world, byPlayer, pos, ref failureCode)) return false;
            }
            else if (!base.CanPlaceBlock(world, byPlayer, blockSel, ref failureCode)) return false;

            BlockPos tmpPos = new BlockPos(pos.dimension);
            BlockSelection bs = blockSel.Clone();

            for (int da = -1; da <= 1; da++)
            {
                for (int db = -1; db <= 1; db++)
                {
                    if (da == 0 && db == 0) continue;
                    tmpPos.Set(pos).Add(getRingOffset(axis, da, db));
                    BlockFacing ringFacing = (da != 0 && db == 0) || (da == 0 && db != 0)
                        ? getRingFacing(axis, da, db)
                        : null;

                    if (ringFacing != null && hasConvertibleSmallGear(world, tmpPos, ringFacing))
                    {
                        if (byPlayer != null && !world.Claims.TryAccess(byPlayer, tmpPos, EnumBlockAccessFlags.BuildOrBreak))
                        {
                            failureCode = "claimed";
                            return false;
                        }
                        smallGearFaces[ringFacing.Index] = true;
                        continue;
                    }
                    bs.Position = tmpPos;
                    if (!base.CanPlaceBlock(world, byPlayer, bs, ref failureCode)) return false;
                }
            }

            return true;
        }

        static bool hasConvertibleSmallGear(IWorldAccessor world, BlockPos pos, BlockFacing facing)
        {
            IBlockAccessor blockAccessor = world.BlockAccessor;
            Block block = blockAccessor.GetBlock(pos);
            if (block is BlockAngledGears gear)
            {
                return gear.Orientation?.Length == 1 && gear.IsOrientedTo(facing);
            }

            if (block is BlockAngledGearMulti)
            {
                BEBehaviorMPAngledGears beh = blockAccessor.GetBlockEntity(pos)?.GetBehavior<BEBehaviorMPAngledGears>();
                return beh?.GearCount == 1 && beh.GetGearBlock(facing) != null;
            }

            return false;
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            ItemSlot slot = byPlayer.InventoryManager.ActiveHotbarSlot;
            if (blockSel.SelectionBoxIndex == AxleIndex)
            {
                if (byPlayer.Entity.Controls.CtrlKey && slot.Itemstack?.Block is BlockAxle)
                {
                    string failureCode = "";
                    if (!TrySwapAxle(world, byPlayer, blockSel.Position, slot, ref failureCode) && failureCode.Length > 0)
                    {
                        (api as ICoreClientAPI)?.TriggerIngameError(this, failureCode, Lang.Get($"placefailure-{failureCode}"));
                    }
                    return true;
                }
                if (!byPlayer.Entity.Controls.ShiftKey) blockSel.Face = GetStubFacing(this);
            }
            else if (slot.Itemstack?.Block != null)
            {
                // These will select the center, so place against the rim cell the player actually clicked.
                BlockPos rimPos = blockSel.FullPosition.AsBlockPos;
                if (rimPos != blockSel.Position && world.BlockAccessor.GetBlockEntity(rimPos) is BEMPMultiblock rim && rim.Principal == blockSel.Position)
                {
                    if (slot.Itemstack.Block is BlockAngledGears && rimPos.ManhattanDistance(blockSel.Position) == 1)
                    {
                        blockSel.Face = rimPos.FacingFrom(blockSel.Position);
                    }
                    else
                    {
                        blockSel.HitPosition.Sub(rimPos.X - blockSel.Position.X, rimPos.Y - blockSel.Position.Y, rimPos.Z - blockSel.Position.Z);
                        blockSel.Position = rimPos;
                        blockSel.Block = rim.Block;
                    }
                }
            }
            return base.OnBlockInteractStart(world, byPlayer, blockSel);
        }

        bool canFitAxle(ItemStack stack) => stack?.Block is BlockAxle axle && axle is not BlockAxleAttachmentAssembly && HasCompatibleConnector(axle);

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer)
        {
            WorldInteraction[] help = base.GetPlacedBlockInteractionHelp(world, selection, forPlayer);
            ItemStack held = forPlayer.InventoryManager.ActiveHotbarSlot.Itemstack;
            if (selection.SelectionBoxIndex != AxleIndex || !canFitAxle(held)) return help;

            return [.. help, new WorldInteraction
            {
                ActionLangCode = "blockhelp-largegear-swapaxle",
                MouseButton = EnumMouseButton.Right,
                HotKeyCode = "ctrl",
                Itemstacks = [held]
            }];
        }

        public bool TrySwapAxle(IWorldAccessor world, IPlayer byPlayer, BlockPos pos, ItemSlot slot, ref string failureCode)
        {
            if (!canFitAxle(slot.Itemstack))
            {
                failureCode = "incompatibleconnector";
                return false;
            }
            if (!world.Claims.TryAccess(byPlayer, pos, EnumBlockAccessFlags.BuildOrBreak))
            {
                failureCode = "claimed";
                return false;
            }
            if (!FitsShaftsAlong(world, pos, GetStubFacing(this), GetShaftMaterial(slot.Itemstack)))
            {
                failureCode = "shaftmaterial";
                return false;
            }

            BEBehaviorMPLargeGear3m gear = GetBEBehavior<BEBehaviorMPLargeGear3m>(pos);
            if (gear == null) return false;
            BEBehaviorBurning burning = gear.Blockentity.GetBehavior<BEBehaviorBurning>();
            if (burning?.IsBurning == true && gear.GetFireFuel()?.Block is BlockAxle) extinguishPart(world, gear, burning);

            ItemStack previous = gear.GetAxleStack();
            gear.SetAxleStack(slot.Itemstack);
            List<MechanicalNetwork> networks = gear.GetConnectedNetworks();
            foreach (BlockFacing ringFace in GetRingFacings(this))
            {
                MechanicalNetwork network = GetPinion(world, pos, ringFace)?.Network;
                if (network != null) networks.AddIfNotPresent(network);
            }
            if (byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
                if (previous != null && world.Side == EnumAppSide.Server && !byPlayer.InventoryManager.TryGiveItemstack(previous))
                {
                    world.SpawnItemEntity(previous, pos);
                }
            }
            gear.RebuildNetworks(networks);
            world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
            return true;
        }

        public void RemovePart(IWorldAccessor world, BlockPos pos, bool removeAxle, bool dropPart = true)
        {
            BlockEntity entity = world.BlockAccessor.GetBlockEntity(pos);
            BEBehaviorMPLargeGear3m gear = entity?.GetBehavior<BEBehaviorMPLargeGear3m>();
            if (gear == null) return;

            BEBehaviorBurning burning = entity.GetBehavior<BEBehaviorBurning>();
            if (burning?.IsBurning == true && (removeAxle || gear.GetFireFuel()?.Block is BlockLargeGear3m)) extinguishPart(world, gear, burning);
            ItemStack axle = gear.GetAxleStack();
            ItemStack body = removeAxle || dropPart ? gear.GetPlacedStack() : null;

            if (removeAxle || axle == null)
            {
                world.BlockAccessor.SetBlock(0, pos);
                if (dropPart && axle != null) world.SpawnItemEntity(axle, pos);
            }
            else
            {
                string rotation = BlockAxle.GetRotation(GetGearAxis(this));
                BlockAxle replacement = world.GetBlock(axle.Block.CodeWithVariant("rotation", rotation)) as BlockAxle
                    ?? throw new InvalidOperationException($"Axle {axle.Collectible.Code} has no rotation {rotation}");
                replaceOnShaft(world, entity, replacement, axle);
                foreach (BlockFacing face in GetAxleFacings(this)) replacement.WasPlaced(world, pos, face);
            }

            if (body != null)
            {
                SetAxle(body, null);
                Block wheel = world.GetBlock(CodeWithVariant("orientation", "u"));
                world.SpawnItemEntity(new ItemStack(wheel) { Attributes = body.Attributes }, pos);
            }
            world.BlockAccessor.TriggerNeighbourBlockUpdate(pos);
        }

        // Keep the rotation and things like heat when placed on.
        static BlockEntity replaceOnShaft(IWorldAccessor world, BlockEntity previous, Block replacement, ItemStack stack)
        {
            TreeAttribute state = new();
            previous.ToTreeAttributes(state);
            state.SetItemstack("mechanicalMaterialStack", stack);
            world.BlockAccessor.SetBlock(replacement.BlockId, previous.Pos);
            BlockEntity restored = world.BlockAccessor.GetBlockEntity(previous.Pos);
            restored.FromTreeAttributes(state, world);
            restored.MarkDirty(true);
            return restored;
        }

        static void extinguishPart(IWorldAccessor world, BEBehaviorMPLargeGear3m gear, BEBehaviorBurning burning)
        {
            ItemStack fuel = gear.GetFireFuel();
            float temperature = fuel?.Collectible.GetTemperature(world, fuel) ?? 0;
            burning.KillFire(false);
            if (fuel != null) fuel.Collectible.SetTemperature(world, fuel, temperature, false);
        }

        public override AssetLocation GetRotatedBlockCode(int angle)
        {
            return getTransformedBlockCode(angle, null);
        }

        public override AssetLocation GetHorizontallyFlippedBlockCode(EnumAxis axis)
        {
            return getTransformedBlockCode(0, axis);
        }

        public override AssetLocation GetVerticallyFlippedBlockCode()
        {
            return getTransformedBlockCode(0, EnumAxis.Y);
        }

        AssetLocation getTransformedBlockCode(int angle, EnumAxis? flipAxis)
        {
            BlockFacing facing = GetStubFacing(this);
            if (facing.Axis == flipAxis) facing = facing.Opposite;
            return CodeWithVariant("orientation", $"{facing.GetHorizontalRotated(angle).Code[0]}");
        }

        public override void OnBlockRemoved(IWorldAccessor world, BlockPos pos)
        {
            base.OnBlockRemoved(world, pos);
            EnumAxis axis = GetGearAxis(this);
            BlockPos tmpPos = new BlockPos(pos.dimension);

            for (int da = -1; da <= 1; da++)
            {
                for (int db = -1; db <= 1; db++)
                {
                    if (da == 0 && db == 0) continue;
                    tmpPos.Set(pos).Add(getRingOffset(axis, da, db));

                    // Destroy fake blocks and restore cage gears to peg gears.
                    BEMPMultiblock be = world.BlockAccessor.GetBlockEntity(tmpPos) as BEMPMultiblock;
                    if (be != null && pos.Equals(be.Principal))
                    {
                        be.Principal = null;  // Allow the fake block to break without recursing.
                        world.BlockAccessor.SetBlock(0, tmpPos);
                    }
                    else
                    {
                        BlockAngledGears smallGear = world.BlockAccessor.GetBlock(tmpPos) as BlockAngledGears;
                        if (smallGear != null) smallGear.ToPegGear(world, tmpPos);
                    }
                }
            }
        }
    }
}
