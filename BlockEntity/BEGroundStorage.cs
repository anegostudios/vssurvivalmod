using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.Common.Collectible.Block;

#nullable disable

namespace Vintagestory.GameContent
{
    public class BlockEntityGroundStorage : BlockEntityDisplay, IBlockEntityContainer, IRotatable, IHeatSource, ITemperatureSensitive, IExternalTickable
    {
        static SimpleParticleProperties smokeParticles;

        static BlockEntityGroundStorage()
        {
            smokeParticles = new SimpleParticleProperties(
                1, 1,
                ColorUtil.ToRgba(150, 40, 40, 40),
                new Vec3d(),
                new Vec3d(1, 0, 1),
                new Vec3f(-1 / 32f, 0.1f, -1 / 32f),
                new Vec3f(1 / 32f, 0.1f, 1 / 32f),
                2f,
                -0.025f / 4,
                0.2f,
                1f,
                EnumParticleModel.Quad
            );

            smokeParticles.SizeEvolve = new EvolvingNatFloat(EnumTransformFunction.LINEAR, -0.25f);
            smokeParticles.SelfPropelled = true;
            smokeParticles.AddPos.Set(1, 0, 1);
        }

        public object inventoryLock = new object(); // Because OnTesselation runs in another thread

        protected InventoryGeneric inventory;

        public GroundStorageProperties StorageProps { get; protected set; }
        public bool forceStorageProps = false;
        protected EnumGroundStorageLayout? overrideLayout;

        public int TransferQuantity => StorageProps?.TransferQuantity ?? 1;
        public int BulkTransferQuantity => StorageProps?.Layout switch
        {
            EnumGroundStorageLayout.Stacking => StorageProps.BulkTransferQuantity,
            EnumGroundStorageLayout.Messy12 => Math.Min(StorageProps.BulkTransferQuantity, 12),
            _ => 1
        };

        protected virtual int invSlotCount => 4;
        protected Cuboidf[] colBoxes;
        protected Cuboidf[] selBoxes;

        ItemSlot isUsingSlot;
        /// <summary>
        /// Needed to suppress client-side "set this block to air on empty inventory" functionality for newly placed blocks
        /// otherwise set block to air can be triggered e.g. by the second tick of a player's right-click block interaction client-side, before the first server packet arrived to set the inventory to non-empty (due to lag of any kind)
        /// </summary>
        public bool clientsideFirstPlacement = false;

        private GroundStorageRenderer renderer;
        public bool UseRenderer;
        public bool NeedsRetesselation;

        /// <summary>
        /// used for rendering in GroundStorageRenderer
        /// </summary>
        public MultiTextureMeshRef[] MeshRefs = new MultiTextureMeshRef[4];

        /// <summary>
        /// used for custom scales when using GroundStorageRenderer
        /// </summary>
        public ModelTransform[] ModelTransformsRenderer = new ModelTransform[4];

        /// <summary>
        /// For Stacking layout only, cache each uploaded mesh so that it can be reused by the GroundStorageRenderer
        /// </summary>
        private Dictionary<string, MultiTextureMeshRef> UploadedMeshCache => ObjectCacheUtil.GetOrCreate(Api, "groundStorageUMC", () => new Dictionary<string, MultiTextureMeshRef>());

        private bool burning;
        private double burnStartTotalHours;
        private ILoadedSound ambientSound;
        private long listenerId;
        private float burnHoursPerItem;
        private BlockFacing[] facings = (BlockFacing[])BlockFacing.ALLFACES.Clone();
        public virtual bool CanIgnite => burnHoursPerItem > 0 && inventory[0].Itemstack?.Collectible.GetCombustibleProperties(Api.World, inventory[0].Itemstack, null)?.BurnTemperature > 200;

        public int ItemModelCount => StorageProps == null ? 1 : (int)Math.Ceiling(inventory[0].StackSize / (float)StorageProps.ItemsPerModel);
        [Obsolete("Use ItemModelCount * CuboidsPerModel instead, for correct rounding")]
        public int Layers => inventory[0].StackSize == 1 || StorageProps == null ? 1 : (int)(inventory[0].StackSize * StorageProps.ModelItemsToStackSizeRatio);
        public bool IsBurning => burning;

        public bool IsHot => burning;

        public bool IsExternallyTicked { get; set; }

        public override int DisplayedItems {
            get
            {
                if (StorageProps == null) return 0;
                switch (StorageProps.Layout)
                {
                    case EnumGroundStorageLayout.SingleCenter: return 1;
                    case EnumGroundStorageLayout.Halves: return 2;
                    case EnumGroundStorageLayout.WallHalves: return 2;
                    case EnumGroundStorageLayout.Quadrants: return 4;
                    case EnumGroundStorageLayout.Messy12: return 1; // Pretend its only one, but we'll render 12
                    case EnumGroundStorageLayout.Stacking: return 1;
                }

                return 0;
            }
        }

        public int TotalStackSize
        {
            get
            {
                int sum = 0;
                foreach (var slot in inventory) sum += slot.StackSize;
                return sum;
            }
        }

        public int Capacity
        {
            get {
                if (StorageProps == null) return 1;
                switch (StorageProps.Layout)
                {
                    case EnumGroundStorageLayout.SingleCenter: return 1;
                    case EnumGroundStorageLayout.Halves: return 2;
                    case EnumGroundStorageLayout.WallHalves: return 2;
                    case EnumGroundStorageLayout.Quadrants: return 4;
                    case EnumGroundStorageLayout.Messy12: return 12;
                    case EnumGroundStorageLayout.Stacking: return StorageProps.StackingCapacity;
                    default: return 1;
                }
            }
        }


        public override InventoryBase Inventory
        {
            get { return inventory; }
        }

        public override string InventoryClassName
        {
            get { return "groundstorage"; }
        }

        public override string AttributeTransformCode => "groundStorageTransform";

        public float MeshAngle { get; set; }
        public float[] QuadrantMeshAngleOffset { get; set; } = new float[4];
        public BlockFacing AttachFace { get; set; }

        public override TextureAtlasPosition this[string textureCode]
        {
            get
            {
                // Prio 1: Get from list of explicility defined textures
                if (StorageProps?.Layout == EnumGroundStorageLayout.Stacking && StorageProps.StackingTextures != null)
                {
                    if (StorageProps.StackingTextures.TryGetValue(textureCode, out var texturePath))
                    {
                        return getOrCreateTexPos(texturePath);
                    }
                }

                // Prio 2: Try other texture sources
                return base[textureCode];
            }
        }

        public bool CanAttachBlockAt(BlockFacing blockFace, Cuboidi attachmentArea)
        {
            if (StorageProps == null) return false;
            return blockFace == BlockFacing.UP && StorageProps.Layout == EnumGroundStorageLayout.Stacking && inventory[0].StackSize == Capacity && StorageProps.UpSolid;
        }

        public BlockEntityGroundStorage() : base()
        {
            inventory = new InventoryGeneric(invSlotCount, null, null, (int slotId, InventoryGeneric inv) => new ItemSlot(inv));
            foreach (var slot in inventory)
            {
                slot.StorageType |= EnumItemStorageFlags.Backpack;
            }
            inventory.SlotModified += Inventory_SlotModified;
            inventory.OnGetAutoPushIntoSlot = GetAutoPushIntoSlot;
            inventory.OnGetAutoPullFromSlot = GetAutoPullFromSlot;

            colBoxes = new Cuboidf[] { new Cuboidf(0, 0, 0, 1, 0.25f, 1) };
            selBoxes = new Cuboidf[] { new Cuboidf(0, 0, 0, 1, 0.25f, 1) };
        }

        protected void Inventory_SlotModified(int slotId)
        {
            MarkDirty(true);
        }

        private ItemSlot GetAutoPullFromSlot(BlockFacing atBlockFace)
        {
            return null;
        }

        private ItemSlot GetAutoPushIntoSlot(BlockFacing atBlockFace, ItemSlot fromSlot)
        {
            return null;
        }

        public void ForceStorageProps(GroundStorageProperties storageProps)
        {
            StorageProps = storageProps;
            forceStorageProps = true;
            renderer?.UpdateOffsets();
        }


        public override void Initialize(ICoreAPI api)
        {
            capi = api as ICoreClientAPI;
            base.Initialize(api);
            var bh = GetBehavior<BEBehaviorBurning>();
            // TODO properly fix this (GenDeposit [halite] /Genstructures issue) , Th3Dilli
            if (bh != null)
            {
                bh.FirePos = Pos.Copy();
                bh.FuelPos = Pos.Copy();
                bh.OnFireDeath = _ => { Extinguish(); };
            }
            UpdateIgnitable();

            DetermineStorageProperties(null);

            if (capi != null)
            {
                float temp = 0;
                if (!Inventory.Empty)
                {
                    int index = 0;
                    foreach (var slot in Inventory)
                    {
                        if (slot.Itemstack is { } stack)
                        {
                            temp = Math.Max(temp, stack.Collectible.GetTemperature(capi.World, stack));

                            if (stack.Class == EnumItemClass.Block && stack.Block is IBlockMealContainer be and not BlockCrock) // Crocks don't render the actual meal mesh
                            {
                                GetOrCreateMealMesh(be, stack, index);   // pre-generate any meal meshes during initialization, as these might have to be uploaded to the GPU
                            }
                        }

                        index++;
                    }

                    if (temp >= 450)
                    {
                        renderer = new GroundStorageRenderer(capi, this);
                    }
                }

                MarkMeshesDirty();
                //initMealRandomizer();
            }

            UpdateBurningState();
        }

        public override void CheckInventoryClearedMidTick()
        {
            if (Inventory.Empty)
            {
                // all slots are null, we need to destroy this GroundStorage BlockEntity
                Api.World.BlockAccessor.SetBlock(0, Pos);
            }
        }

        public void CoolNow(float amountRel, OnStackToCool onStackToCoolCallback)
        {
            if (!Inventory.Empty)
            {
                for (var index = 0; index < Inventory.Count; index++)
                {
                    var slot = Inventory[index];
                    var itemStack = slot.Itemstack;
                    if (itemStack?.Collectible == null) continue;

                    if (itemStack.Collectible.HasBehavior<CollectibleBehaviorQuenchable>())
                    {
                        onStackToCoolCallback(slot, Pos.ToVec3d(), GlobalConstants.CollectibleDefaultTemperature, true);
                        continue;
                    }

                    var temperature = itemStack.Collectible.GetTemperature(Api.World, itemStack);
                    var breakChance = Math.Max(0, amountRel - 0.6f) * Math.Max(temperature - 250f, 0) / 5000f;

                    var canShatter = itemStack.Collectible.Code.Path.Contains("burn") || itemStack.Collectible.Code.Path.Contains("fired");
                    if (canShatter && Api.World.Rand.NextDouble() < breakChance)
                    {
                        Api.World.PlaySoundAt(new AssetLocation("sounds/block/ceramicbreak"), Pos, -0.4);
                        Block.SpawnBlockBrokenParticles(Pos);
                        Block.SpawnBlockBrokenParticles(Pos);
                        var size = itemStack.StackSize;
                        slot.Itemstack = GetShatteredStack(itemStack);
                        StorageProps = null;
                        DetermineStorageProperties(slot);
                        forceStorageProps = true;
                        slot.Itemstack.StackSize = size;
                        slot.MarkDirty();
                    }
                    else
                    {
                        if (temperature > 120)
                        {
                            Api.World.PlaySoundAt(new AssetLocation("sounds/effect/extinguish"), Pos, -0.5, null, false, 16);
                        }

                        itemStack.Collectible.SetTemperature(Api.World, itemStack, Math.Max(20, temperature - amountRel * 20), false);
                    }
                }

                MarkDirty(true);

                CheckInventoryClearedMidTick();
            }
        }

        private void UpdateIgnitable()
        {
            var cbhgs = Inventory[0].Itemstack?.Collectible?.GetBehavior<CollectibleBehaviorGroundStorable>();
            if (cbhgs != null)
            {
                burnHoursPerItem = cbhgs.GetStorageProperties(Inventory[0].Itemstack)?.BurnHoursPerItem ?? burnHoursPerItem;
            }
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="contents"></param>
        /// <returns></returns>
        protected ItemStack GetShatteredStack(ItemStack contents)
        {
            var shatteredStack = contents.Collectible.Attributes?["shatteredStack"].AsObject<JsonItemStack>();
            if (shatteredStack != null)
            {
                shatteredStack.Resolve(Api.World, "shatteredStack for" + contents.Collectible.Code);
                if (shatteredStack.ResolvedItemstack != null)
                {
                    var stack = shatteredStack.ResolvedItemstack;
                    return stack;
                }
            }
            shatteredStack = Block.Attributes?["shatteredStack"].AsObject<JsonItemStack>();
            if (shatteredStack != null)
            {
                shatteredStack.Resolve(Api.World, "shatteredStack for" + contents.Collectible.Code);
                if (shatteredStack.ResolvedItemstack != null)
                {
                    var stack = shatteredStack.ResolvedItemstack;
                    return stack;
                }
            }
            return null;
        }

        #region For trailer making
        /*void initMealRandomizer()
        {
            RegisterGameTickListener(Every50ms, 150);

            recipes = [.. Api.GetCookingRecipes().Where(recipe => recipe.CooksInto == null)];
            var possibleStacks = Api.World.Collectibles.Select(obj => new ItemStack(obj));

            foreach (var recipe in recipes)
            {
                ObjectCacheUtil.GetOrCreate(Api, "trailermaking-cachedvalidstacks-" + recipe.Code, () =>
                {
                    Dictionary<CookingRecipeIngredient, HashSet<ItemStack>> valStacksByIng = [];

                    foreach (var ingredient in recipe.Ingredients)
                    {
                        HashSet<ItemStack> ingredientStacks = [];

                        ingredient.Resolve(Api.World, "trailer making recipe randomizer");
                        foreach (var astack in possibleStacks)
                        {
                            if (ingredient.GetMatchingStack(astack) is not CookingRecipeStack vstack) continue;

                            ItemStack stack = astack.Clone();
                            stack.StackSize = vstack.StackSize;

                            if (BlockLiquidContainerBase.GetContainableProps(stack) is WaterTightContainableProps props)
                            {
                                stack.StackSize *= (int)(props.ItemsPerLitre * ingredient.PortionSizeLitres);
                            }

                            ingredientStacks.Add(stack);
                        }

                        var validStacks = ingredient.ValidStacks.Select(vStack => vStack.ResolvedItemstack).Where(stack => stack != null);

                        foreach (var vstack in validStacks)
                        {
                            ItemStack stack = vstack.Clone();

                            if (BlockLiquidContainerBase.GetContainableProps(stack) is WaterTightContainableProps props)
                            {
                                stack.StackSize *= (int)(props.ItemsPerLitre * ingredient.PortionSizeLitres);
                            }

                            ingredientStacks.Add(stack);
                        }

                        if (ingredient.MinQuantity <= 0) ingredientStacks.Add(null);

                        valStacksByIng.Add(ingredient.Clone(), ingredientStacks);
                    }

                    return valStacksByIng;
                });
            }
        }

        CookingRecipe[] recipes;
        private void Every50ms(float t1)
        {
            for (int i = 0; i < inventory.Count; i++)
            {
                if (inventory[i].Itemstack is not ItemStack stack || stack.Collectible is not IBlockMealContainer blockMeal) continue;

                var recipe = recipes[Api.World.Rand.Next(recipes.Length)];
                var cachedValidStacks = ObjectCacheUtil.TryGet<Dictionary<CookingRecipeIngredient, HashSet<ItemStack>>>(Api, "trailermaking-cachedvalidstacks-" + recipe.Code);
                blockMeal.SetContents(recipe.Code, stack, recipe.GenerateRandomMeal(Api, ref cachedValidStacks, null));
                GetOrCreateMealMesh(blockMeal, stack, i);
            }

            MarkMeshesDirty();
            Api.World.BlockAccessor.MarkBlockDirty(Pos);
        }*/
        #endregion
        public Cuboidf[] GetSelectionBoxes()
        {
            return selBoxes;
        }

        public Cuboidf[] GetCollisionBoxes()
        {
            return colBoxes;
        }

        byte[] lastLightHsv;

        public virtual bool OnPlayerInteractStart(IPlayer player, BlockSelection bs)
        {
            isUsingSlot = null;
            if (GetSlotAt(bs) is ItemSlot ourSlot && !ourSlot.Empty)
            {
                var collIci = ourSlot.Itemstack.Collectible.GetCollectibleInterface<IContainedInteractable>();
                if (collIci?.OnContainedInteractStart(this, ourSlot, player, bs) == true)
                {
                    BlockGroundStorage.IsUsingContainedBlock = true;
                    isUsingSlot = ourSlot;
                    return true;
                }
            }

            ItemSlot hotbarSlot = player.InventoryManager.ActiveHotbarSlot;

            if (!hotbarSlot.Empty && !hotbarSlot.Itemstack.Collectible.HasBehavior<CollectibleBehaviorGroundStorable>()) return false;

            if (!BlockBehaviorReinforcable.AllowRightClickPickup(Api.World, Pos, player)) return false;

            DetermineStorageProperties(hotbarSlot);

            bool ok = false;

            if (StorageProps != null)
            {
                if (!hotbarSlot.Empty && StorageProps.CtrlKey && !player.Entity.Controls.CtrlKey) return false;

                // fix RAD rotation being CCW - since n=0, e=-PiHalf, s=Pi, w=PiHalf so we swap east and west by inverting sign
                // changed since > 1.18.1 since east west on WE rotation was broken, to allow upgrading/downgrading without issues we invert the sign for all* usages instead of saving new value
                var hitPos = rotatedOffset(bs.HitPosition.ToVec3f(), -MeshAngle);

                if (StorageProps.Layout == EnumGroundStorageLayout.Quadrants && inventory.Empty)
                {
                    double dx = Math.Abs(hitPos.X - 0.5);
                    double dz = Math.Abs(hitPos.Z - 0.5);
                    if (dx < 2 / 16f && dz < 2 / 16f)
                    {
                        overrideLayout = EnumGroundStorageLayout.SingleCenter;
                        DetermineStorageProperties(hotbarSlot);
                    }
                }

                switch (StorageProps.Layout)
                {
                    case EnumGroundStorageLayout.SingleCenter:
                        setSingleCenterRotation(player, bs);
                        ok = putOrGetItemSingle(inventory[0], player, bs);
                        break;


                    case EnumGroundStorageLayout.WallHalves:
                    case EnumGroundStorageLayout.Halves:
                        if (hitPos.X < 0.5)
                        {
                            ok = putOrGetItemSingle(inventory[0], player, bs);
                        }
                        else
                        {
                            ok = putOrGetItemSingle(inventory[1], player, bs);
                        }
                        break;

                    case EnumGroundStorageLayout.Quadrants:
                        int pos = ((hitPos.X > 0.5) ? 2 : 0) + ((hitPos.Z > 0.5) ? 1 : 0);
                        ok = putOrGetItemSingle(inventory[pos], player, bs);
                        setQuadrantRotationOffsets(pos, player, bs);
                        break;

                    case EnumGroundStorageLayout.Messy12:
                    case EnumGroundStorageLayout.Stacking:
                        ok = putOrGetItemStacking(player, bs);
                        break;
                }
            }
            UpdateIgnitable();
            renderer?.UpdateTemps();

            if (ok)
            {
                MarkDirty();    // Don't re-draw on client yet, that will be handled in FromTreeAttributes after we receive an updating packet from the server  (updating meshes here would have the wrong inventory contents, and also create a potential race condition)
            }

            if (inventory.Empty && !clientsideFirstPlacement)
            {
                Api.World.BlockAccessor.SetBlock(0, Pos);
                Api.World.BlockAccessor.TriggerNeighbourBlockUpdate(Pos);
                if (lastLightHsv != null && lastLightHsv[2] > 0)
                {
                    Api.World.BlockAccessor.RemoveBlockLight((byte[])lastLightHsv.Clone(), Pos);
                }
            } else
            {
                var lshv = GetLightHsv();
                if ((lastLightHsv != null && lastLightHsv[2] > 0) && (lshv == null || lshv[2] == 0))
                {
                    Api.World.BlockAccessor.RemoveBlockLight((byte[])lastLightHsv.Clone(), Pos);
                }
            }

            return ok;
        }

        void setSingleCenterRotation(IPlayer player, BlockSelection bs)
        {
            if (StorageProps.RandomizeCenterRotation)
            {
                double randomX = Api.World.Rand.NextDouble() * 6.28 - 3.14;
                double randomZ = Api.World.Rand.NextDouble() * 6.28 - 3.14;
                MeshAngle = (float)Math.Atan2(randomX, randomZ);
            }
            else if (StorageProps.CenterRotationMode != EnumGroundStorageRotationMode.Deg90)
            {
                double dx = player.Entity.Pos.X - (Pos.X + bs.HitPosition.X);
                double dz = player.Entity.Pos.Z - (Pos.Z + bs.HitPosition.Z);
                float angleHor = (float)Math.Atan2(dx, dz);

                float deg45rad = GameMath.PIHALF / 2;
                float deg22dot5rad = GameMath.PIHALF / 4;

                switch (StorageProps.CenterRotationMode)
                {
                    case EnumGroundStorageRotationMode.Deg45:
                        MeshAngle = (int)Math.Round(angleHor / deg45rad) * deg45rad;
                        break;
                    case EnumGroundStorageRotationMode.Deg22Dot5:
                        MeshAngle = (int)Math.Round(angleHor / deg22dot5rad) * deg22dot5rad;
                        break;
                    case EnumGroundStorageRotationMode.Deg22Dot5NotDeg45:
                        float angleDiff = angleHor - MeshAngle;
                        if (Math.Abs(angleDiff) >= deg22dot5rad) MeshAngle += deg22dot5rad * Math.Sign(angleDiff);
                        break;
                }
            }
        }

        void setQuadrantRotationOffsets(int slotIndex, IPlayer player, BlockSelection bs)
        {
            var storageProps = inventory[slotIndex].Itemstack?.Collectible.GetBehavior<CollectibleBehaviorGroundStorable>()?.GetStorageProperties(inventory[slotIndex].Itemstack);
            if (storageProps?.QuadrantRotationMode is EnumGroundStorageRotationMode rotationMode)
            {
                double dx = player.Entity.Pos.X - (Pos.X + bs.HitPosition.X);
                double dz = player.Entity.Pos.Z - (Pos.Z + bs.HitPosition.Z);
                float angleHor = (float)Math.Atan2(dx, dz);

                float deg45rad = GameMath.PIHALF / 2;
                float deg22dot5rad = GameMath.PIHALF / 4;

                switch (rotationMode)
                {
                    case EnumGroundStorageRotationMode.Deg90:
                        QuadrantMeshAngleOffset[slotIndex] = (int)Math.Round(angleHor / GameMath.PIHALF) * GameMath.PIHALF;
                        break;
                    case EnumGroundStorageRotationMode.Deg45:
                        QuadrantMeshAngleOffset[slotIndex] = (int)Math.Round(angleHor / deg45rad) * deg45rad;
                        break;
                    case EnumGroundStorageRotationMode.Deg22Dot5:
                        QuadrantMeshAngleOffset[slotIndex] = (int)Math.Round(angleHor / deg22dot5rad) * deg22dot5rad - MeshAngle;
                        break;
                    case EnumGroundStorageRotationMode.Deg22Dot5NotDeg45:
                        float angleDiff = angleHor - MeshAngle;
                        QuadrantMeshAngleOffset[slotIndex] = (int)Math.Round(angleHor / GameMath.PIHALF) * GameMath.PIHALF;
                        if (Math.Abs(angleDiff) >= deg22dot5rad) QuadrantMeshAngleOffset[slotIndex] += deg22dot5rad * Math.Sign(angleDiff);
                        break;
                }

                QuadrantMeshAngleOffset[slotIndex] -= MeshAngle;
                MarkMeshesDirty();
            }
            else QuadrantMeshAngleOffset[slotIndex] = 0;
        }

        public bool OnPlayerInteractStep(float secondsUsed, IPlayer byPlayer, BlockSelection blockSel)
        {
            var collIci = isUsingSlot?.Itemstack?.Collectible.GetCollectibleInterface<IContainedInteractable>();
            if (collIci != null)
            {
                return collIci.OnContainedInteractStep(secondsUsed, this, isUsingSlot, byPlayer, blockSel);
            }

            isUsingSlot = null;
            return false;
        }

        public void OnPlayerInteractStop(float secondsUsed, IPlayer byPlayer, BlockSelection blockSel)
        {
            var collIci = isUsingSlot?.Itemstack?.Collectible.GetCollectibleInterface<IContainedInteractable>();
            collIci?.OnContainedInteractStop(secondsUsed, this, isUsingSlot, byPlayer, blockSel);

            isUsingSlot = null;
        }

        public bool OnPlayerInteractCancel(float secondsUsed, IPlayer byPlayer, BlockSelection blockSel, EnumItemUseCancelReason cancelReason)
        {
            var collIci = isUsingSlot?.Itemstack?.Collectible.GetCollectibleInterface<IContainedInteractable>();

            isUsingSlot = null;
            return collIci?.OnContainedInteractCancel(secondsUsed, this, isUsingSlot, byPlayer, blockSel, cancelReason) ?? true;
        }

        public ItemSlot GetSlotAt(BlockSelection bs)
        {
            if (StorageProps == null) return null;
            var hitPos = rotatedOffset(bs.HitPosition.ToVec3f(), -MeshAngle);

            switch (StorageProps.Layout)
            {
                case EnumGroundStorageLayout.Halves:
                case EnumGroundStorageLayout.WallHalves:
                    if (hitPos.X < 0.5)
                    {
                        return inventory[0];
                    }
                    else
                    {
                        return inventory[1];
                    }

                case EnumGroundStorageLayout.Quadrants:
                    int pos = ((hitPos.X > 0.5) ? 2 : 0) + ((hitPos.Z > 0.5) ? 1 : 0);
                    return inventory[pos];


                case EnumGroundStorageLayout.SingleCenter:
                case EnumGroundStorageLayout.Messy12:
                case EnumGroundStorageLayout.Stacking:
                    return inventory[0];
            }

            return null;
        }

        public bool OnTryCreateKiln()
        {
            ItemStack stack = inventory.FirstNonEmptySlot.Itemstack;
            if (stack == null || StorageProps == null) return false;

            if (stack.StackSize > StorageProps.MaxFireable)
            {
                capi?.TriggerIngameError(this, "overfull", Lang.Get("Can only fire up to {0} at once.", StorageProps.MaxFireable));
                return false;
            }

            CombustibleProperties combustibleProps = stack.Collectible.GetCombustibleProperties(Api.World, stack, null);
            if (combustibleProps == null || combustibleProps.SmeltingType != EnumSmeltType.Fire)
            {
                capi?.TriggerIngameError(this, "notfireable", Lang.Get("This is not a fireable block or item", StorageProps.MaxFireable));
                return false;
            }


            return true;
        }

        public virtual void DetermineStorageProperties(ItemSlot sourceSlot)
        {
            ItemStack sourceStack = inventory.FirstNonEmptySlot?.Itemstack ?? sourceSlot?.Itemstack;

            var StorageProps = this.StorageProps;
            if (!forceStorageProps)
            {
                if (StorageProps == null)
                {
                    if (sourceStack == null) return;

                    StorageProps = this.StorageProps = sourceStack.Collectible?.GetBehavior<CollectibleBehaviorGroundStorable>()?.GetStorageProperties(sourceStack);
                }
            }

            if (StorageProps == null) return;  // Seems necessary to avoid crash with certain items placed in game version 1.15-pre.1?

            regenCollisionSelectionBox();

            UpdateLegacyStorageLayouts();

            if (overrideLayout != null)
            {
                this.StorageProps = StorageProps.Clone();
                this.StorageProps.Layout = (EnumGroundStorageLayout)overrideLayout;
            }

            renderer?.UpdateOffsets();
        }

        private void regenCollisionSelectionBox()
        {
            ItemStack sourceStack = inventory.FirstNonEmptySlot?.Itemstack;

            Cuboidf colBox, selBox;
            if (StorageProps.CollisionBox != null)
            {
                colBox = selBox = StorageProps.CollisionBox.Clone();
            }
            else
            {
                if (sourceStack?.Block != null)
                {
                    colBox = selBox = sourceStack.Block.CollisionBoxes[0].Clone();
                }
                else colBox = selBox = null;
            }

            if (StorageProps.SelectionBox != null)
            {
                selBox = StorageProps.SelectionBox.Clone();
            }

            if (StorageProps.CbScaleYByLayer != 0)
            {
                colBox = colBox.Clone();
                colBox.Y2 *= ((int)Math.Ceiling(StorageProps.CbScaleYByLayer * inventory[0].StackSize) * 8) / 8;

                selBox = colBox;
            }

            if (colBox != null)
            {
                colBoxes[0] = colBox;
            }
            if (selBox != null)
            {
                selBoxes[0] = selBox;
            }
        }

        /// <summary>
        /// In 1.21, ground storage created in game version 1.20 or earlier could be laid out in an unintended way after updating the game
        /// </summary>
        protected virtual void UpdateLegacyStorageLayouts()
        {
            if (StorageProps == null) return;

            // Stacking and WallHalves are incompatible with other types so we want to make sure they don't mix
            if (StorageProps.Layout is EnumGroundStorageLayout.Stacking or EnumGroundStorageLayout.WallHalves ||
                overrideLayout is EnumGroundStorageLayout.Stacking or EnumGroundStorageLayout.WallHalves)
            {
                overrideLayout = null;
            }

            var currentLayout = overrideLayout ?? StorageProps.Layout;
            int totalSlots = UsableSlots(currentLayout);
            if (totalSlots <= 0) return; // This should never happen, but just in case
            if (totalSlots >= 4) return; // Everything should be visible and interactable in this case

            ItemSlot[] fullSlots = [.. inventory.Where(slot => !slot.Empty)];
            if (fullSlots.Length <= 0) return; // Again, should never happen, but better safe than sorry

            // Everything should be visible and interactable in any of these cases
            if (fullSlots.Length == 1 && totalSlots == 1 && !inventory[0].Empty) return;
            if (fullSlots.Length == 2 && totalSlots == 2 && !inventory[0].Empty && !inventory[1].Empty) return;

            // Flip the items into the first slot if possible
            if (fullSlots.Length == 1)
            {
                if (totalSlots == 2 && (!inventory[0].Empty || !inventory[1].Empty)) return; // Item is already visible

                inventory[0].TryFlipWith(fullSlots[0]);
                if (!inventory[0].Empty) return;
            }

            // Try to collect all the items into the first slot if layout is stacking
            if (currentLayout is EnumGroundStorageLayout.Stacking &&
                inventory.All(slot => slot.Empty || slot.Itemstack.Equals(Api.World, fullSlots[0].Itemstack, GlobalConstants.IgnoredStackAttributes)))
            {
                for (int i = 0; i < fullSlots.Length; i++) fullSlots[i].TryPutInto(Api.World, inventory[0]);

                fullSlots = [.. inventory.Where(slot => !slot.Empty)];

                if (fullSlots.Length == 1) return;
            }

            // Try to move everything into the first two slots if they are all the layout displays
            if (totalSlots == 2 && fullSlots.Length == 2)
            {
                fullSlots[0].TryPutInto(Api.World, inventory[0]); // Shift the first item to the first slot

                fullSlots[1].TryPutInto(Api.World, inventory[1]); // Shift the second item to the second slot

                if (!inventory[0].Empty && !inventory[1].Empty) return; // Everything is moved into the first two visible slots
            }

            // Make sure to cancel the override if it will cause issues with display
            if (fullSlots.Length > 2 && overrideLayout is EnumGroundStorageLayout.Halves)
            {
                overrideLayout = null;
            }

            // Assign Quadrants as an override to make sure things display, if necessary
            if (StorageProps.Layout != EnumGroundStorageLayout.Quadrants)
            {
                overrideLayout ??= EnumGroundStorageLayout.Quadrants;
            }
        }

        public int UsableSlots(EnumGroundStorageLayout layout)
        {
            switch (layout)
            {
                case EnumGroundStorageLayout.SingleCenter: return 1;
                case EnumGroundStorageLayout.Halves: return 2;
                case EnumGroundStorageLayout.WallHalves: return 2;
                case EnumGroundStorageLayout.Quadrants: return 4;
                case EnumGroundStorageLayout.Messy12: return 1;
                case EnumGroundStorageLayout.Stacking: return 1;
                default: return 0;
            }
        }

        protected bool putOrGetItemStacking(IPlayer byPlayer, BlockSelection bs)
        {
            if (Api.Side == EnumAppSide.Client)
            {
                (byPlayer as IClientPlayer)?.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);
                return true;
            }

            ItemSlot hotbarSlot = byPlayer.InventoryManager.ActiveHotbarSlot;

            bool sneaking = byPlayer.Entity.Controls.ShiftKey;

            bool equalStack = inventory[0].Empty || !sneaking || (hotbarSlot.Itemstack != null && hotbarSlot.Itemstack.Equals(Api.World, inventory[0].Itemstack, GlobalConstants.IgnoredStackAttributes));

            BlockPos abovePos = Pos.UpCopy();
            var beg = Block.GetBlockEntity<BlockEntityGroundStorage>(abovePos);
            if (TotalStackSize >= Capacity && ((beg != null && equalStack && beg.StorageProps.Layout == EnumGroundStorageLayout.Stacking) ||
                (hotbarSlot.Empty && beg?.inventory[0].Itemstack?.Equals(Api.World, inventory[0].Itemstack, GlobalConstants.IgnoredStackAttributes) == true)))
            {
                return beg.OnPlayerInteractStart(byPlayer, bs);
            }

            if (sneaking && hotbarSlot.Empty) return false;
            if (StorageProps == null) return false;

            if (sneaking && TotalStackSize >= Capacity)
            {
                Block pileblock = Api.World.BlockAccessor.GetBlock(Pos);
                Block aboveblock = Api.World.BlockAccessor.GetBlock(abovePos);

                if (abovePos.Y >= Api.World.BlockAccessor.MapSizeY) return false;

                if (aboveblock.IsReplacableBy(pileblock))
                {
                    if (!equalStack && bs.Face != BlockFacing.UP) return false;

                    int stackHeight = 1;
                    if (StorageProps.MaxStackingHeight > 0)
                    {
                        BlockPos tempPos = Pos.Copy();
                        while (Block.GetBlockEntity<BlockEntityGroundStorage>(tempPos.Down())?.inventory[0].Itemstack?.Equals(Api.World, inventory[0].Itemstack, GlobalConstants.IgnoredStackAttributes) == true)
                        {
                            stackHeight++;
                        }
                    }

                    if (StorageProps.MaxStackingHeight < 0 || stackHeight < StorageProps.MaxStackingHeight || !equalStack)
                    {
                        BlockGroundStorage bgs = pileblock as BlockGroundStorage;
                        var bsc = bs.Clone();
                        bsc.Position = Pos;
                        bsc.Face = BlockFacing.UP;
                        return bgs.CreateStorage(Api.World, bsc, byPlayer);
                    }
                }

                return false;
            }

            if (sneaking && !equalStack)
            {
                return false;
            }

            lock (inventoryLock)
            {
                if (sneaking)
                {
                    return TryPutItem(byPlayer);
                }
                else
                {
                    return TryTakeItem(byPlayer);
                }
            }
        }

        public virtual bool TryPutItem(IPlayer player)
        {
            if (TotalStackSize >= Capacity) return false;

            ItemSlot hotbarSlot = player.InventoryManager.ActiveHotbarSlot;

            if (hotbarSlot.Itemstack == null) return false;

            ItemSlot invSlot = inventory[0];

            if (invSlot.Empty)
            {
                bool putBulk = player.Entity.Controls.CtrlKey;

                if (hotbarSlot.TryPutInto(Api.World, invSlot, putBulk ? BulkTransferQuantity : TransferQuantity) > 0)
                {
                    Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound.WithPathPrefixOnce("sounds/"), Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, null, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);
                    LightUpdate(invSlot.Itemstack);
                }

                Api.World.Logger.Audit("{0} Put {1}x{2} into new Ground storage at {3}.",
                    player.PlayerName,
                    TransferQuantity,
                    invSlot.Itemstack.Collectible.Code,
                    Pos
                );

                Api.World.BlockAccessor.TriggerNeighbourBlockUpdate(Pos);
                regenCollisionSelectionBox();
                return true;
            }

            if (invSlot.Itemstack.Equals(Api.World, hotbarSlot.Itemstack, GlobalConstants.IgnoredStackAttributes))
            {
                bool putBulk = player.Entity.Controls.CtrlKey;

                int q = GameMath.Min(hotbarSlot.StackSize, putBulk ? BulkTransferQuantity : TransferQuantity, Capacity - TotalStackSize);

                // add to the pile and average item temperatures
                int oldSize = invSlot.Itemstack.StackSize;
                invSlot.Itemstack.StackSize += q;
                if (oldSize + q > 0)
                {
                    float tempPile = invSlot.Itemstack.Collectible.GetTemperature(Api.World, invSlot.Itemstack);
                    float tempAdded = hotbarSlot.Itemstack.Collectible.GetTemperature(Api.World, hotbarSlot.Itemstack);
                    invSlot.Itemstack.Collectible.SetTemperature(Api.World, invSlot.Itemstack, (tempPile * oldSize + tempAdded * q) / (oldSize + q), false);
                }

                if (player.WorldData.CurrentGameMode != EnumGameMode.Creative)
                {
                    hotbarSlot.TakeOut(q);
                    hotbarSlot.OnItemSlotModified(null);
                }

                LightUpdate(invSlot.Itemstack);
                Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound.WithPathPrefixOnce("sounds/"), Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, null, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);

                Api.World.Logger.Audit("{0} Put {1}x{2} into Ground storage at {3}.",
                    player.PlayerName,
                    q,
                    invSlot.Itemstack.Collectible.Code,
                    Pos
                );

                Api.World.BlockAccessor.TriggerNeighbourBlockUpdate(Pos);
                regenCollisionSelectionBox();

                MarkDirty();

                Cuboidf[] collBoxes = Api.World.BlockAccessor.GetBlock(Pos).GetCollisionBoxes(Api.World.BlockAccessor, Pos);
                if (collBoxes != null && collBoxes.Length > 0 && CollisionTester.AabbIntersect(collBoxes[0], Pos.X, Pos.Y, Pos.Z, player.Entity.SelectionBox, player.Entity.Pos.XYZ))
                {
                    player.Entity.Pos.Y += collBoxes[0].Y2 - (player.Entity.Pos.Y - (int)player.Entity.Pos.Y);
                }

                return true;
            }

            return false;
        }

        public void LightUpdate(ItemStack itemstack)
        {
            lastLightHsv = itemstack.Collectible.GetLightHsv(Api.World.BlockAccessor, null, itemstack);
            if (lastLightHsv != null && lastLightHsv[2] > 0) Api.World.BlockAccessor.ExchangeBlock(Block.Id, Pos); // Forces a lighting update
        }

        public bool TryTakeItem(IPlayer player)
        {
            bool takeBulk = player.Entity.Controls.CtrlKey;
            int q = GameMath.Min(takeBulk ? BulkTransferQuantity : TransferQuantity, TotalStackSize);

            ItemStack stack = null;
            if (inventory[0]?.Itemstack != null)
            {
                stack = inventory[0].TakeOut(q);
                player.InventoryManager.TryGiveItemstack(stack);

                if (stack.StackSize > 0)
                {
                    Api.World.SpawnItemEntity(stack, Pos);
                }

                Api.World.Logger.Audit("{0} Took {1}x{2} from Ground storage at {3}.",
                    player.PlayerName,
                    q,
                    stack.Collectible.Code,
                    Pos
                );

                LightUpdate(stack);
            }

            if (TotalStackSize == 0)
            {
                Api.World.BlockAccessor.SetBlock(0, Pos);
                if (stack != null) Api.World.BlockAccessor.RemoveBlockLight(stack.Collectible.GetLightHsv(Api.World.BlockAccessor, null, stack), Pos);
            }
            else Api.World.BlockAccessor.TriggerNeighbourBlockUpdate(Pos);

            Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound, Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, null, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);

            MarkDirty();
            regenCollisionSelectionBox();
            (player as IClientPlayer)?.TriggerFpAnimation(EnumHandInteract.HeldItemInteract);

            return true;
        }

        public bool putOrGetItemSingle(ItemSlot ourSlot, IPlayer player, BlockSelection bs)
        {
            ItemSlot hotbarSlot = player.InventoryManager.ActiveHotbarSlot;

            if (!hotbarSlot.Empty && !inventory.Empty)
            {
                var hotbarlayout = hotbarSlot.Itemstack.Collectible.GetBehavior<CollectibleBehaviorGroundStorable>()?.GetStorageProperties(hotbarSlot.Itemstack)?.Layout;
                bool layoutEqual = StorageProps.Layout == hotbarlayout;

                if (StorageProps.Layout == EnumGroundStorageLayout.Quadrants && hotbarlayout == EnumGroundStorageLayout.Messy12)
                {
                    layoutEqual = true;
                    overrideLayout = EnumGroundStorageLayout.Quadrants;
                }

                if (!layoutEqual) return false;
            }

            lock (inventoryLock)
            {
                if (ourSlot.Empty)
                {
                    if (hotbarSlot.Empty || !player.Entity.Controls.ShiftKey) return false;

                    if (player.WorldData.CurrentGameMode == EnumGameMode.Creative)
                    {
                        ItemStack stack = hotbarSlot.Itemstack.Clone();
                        stack.StackSize = 1;
                        if (new DummySlot(stack).TryPutInto(Api.World, ourSlot, TransferQuantity) > 0) {
                            Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound, Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, player, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);
                            Api.World.Logger.Audit("{0} Put 1x{1} into Ground storage at {2}.",
                                player.PlayerName,
                                ourSlot.Itemstack.Collectible.Code,
                                Pos
                            );
                            LightUpdate(stack);
                        }
                    } else {
                        if (hotbarSlot.TryPutInto(Api.World, ourSlot, TransferQuantity) > 0)
                        {
                            Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound, Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, player, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);
                            Api.World.Logger.Audit("{0} Put 1x{1} into Ground storage at {2}.",
                                player.PlayerName,
                                ourSlot.Itemstack.Collectible.Code,
                                Pos
                            );
                            LightUpdate(ourSlot.Itemstack);
                        }
                    }
                }
                else
                {
                    if (!player.InventoryManager.TryGiveItemstack(ourSlot.Itemstack, true))
                    {
                        Api.World.SpawnItemEntity(ourSlot.Itemstack, Pos);
                    }

                    LightUpdate(ourSlot.Itemstack);

                    Api.World.PlaySoundAt(StorageProps.PlaceRemoveSound, Pos.X + 0.5, Pos.InternalY, Pos.Z + 0.5, player, 0.88f + (float)Api.World.Rand.NextDouble() * 0.24f, 16);

                    Api.World.Logger.Audit("{0} Took 1x{1} from Ground storage at {2}.",
                        player.PlayerName,
                        ourSlot.Itemstack?.Collectible.Code,
                        Pos
                    );
                    ourSlot.Itemstack = null;
                    ourSlot.MarkDirty();
                }
            }

            return true;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldForResolving)
        {
            base.FromTreeAttributes(tree, worldForResolving);
            clientsideFirstPlacement = false;

            forceStorageProps = tree.GetBool("forceStorageProps");
            if (forceStorageProps)
            {
                StorageProps = JsonUtil.FromString<GroundStorageProperties>(tree.GetString("storageProps"));
            }

            overrideLayout = null;
            if (tree.HasAttribute("overrideLayout"))
            {
                overrideLayout = (EnumGroundStorageLayout)tree.GetInt("overrideLayout");
            }

            if (Api != null)
            {
                DetermineStorageProperties(null);
            }

            MeshAngle = tree.GetFloat("meshAngle");
            QuadrantMeshAngleOffset[0] = tree.GetFloat("quadrantMeshAngleOffset1");
            QuadrantMeshAngleOffset[1] = tree.GetFloat("quadrantMeshAngleOffset2");
            QuadrantMeshAngleOffset[2] = tree.GetFloat("quadrantMeshAngleOffset3");
            QuadrantMeshAngleOffset[3] = tree.GetFloat("quadrantMeshAngleOffset4");
            AttachFace = BlockFacing.ALLFACES[tree.GetInt("attachFace")];
            bool wasBurning = burning;

            burning = tree.GetBool("burning");
            burnStartTotalHours = tree.GetDouble("lastTickTotalHours");
            IsExternallyTicked = tree.GetBool("isExternallyTicked");

            if (Api?.Side == EnumAppSide.Client && !wasBurning && burning)
            {
                UpdateBurningState();
            }
            if (!burning)
            {
                UnregisterTickListener();
                ambientSound?.Stop();
            }

            // Do this last!!!  Prevents bug where initially drawn with wrong rotation
            RedrawAfterReceivingTreeAttributes(worldForResolving);     // Redraw on client after we have completed receiving the update from server
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);

            tree.SetBool("forceStorageProps", forceStorageProps);
            if (forceStorageProps && StorageProps != null)
            {
                tree.SetString("storageProps", JsonUtil.ToString(StorageProps));
            }
            if (overrideLayout != null)
            {
                tree.SetInt("overrideLayout", (int)overrideLayout);
            }

            tree.SetBool("burning", burning);
            tree.SetDouble("lastTickTotalHours", burnStartTotalHours);
            tree.SetFloat("meshAngle", MeshAngle);
            tree.SetFloat("quadrantMeshAngleOffset1", QuadrantMeshAngleOffset[0]);
            tree.SetFloat("quadrantMeshAngleOffset2", QuadrantMeshAngleOffset[1]);
            tree.SetFloat("quadrantMeshAngleOffset3", QuadrantMeshAngleOffset[2]);
            tree.SetFloat("quadrantMeshAngleOffset4", QuadrantMeshAngleOffset[3]);
            tree.SetInt("attachFace", AttachFace?.Index ?? 0);
            tree.SetBool("isExternallyTicked", IsExternallyTicked);
        }

        public override void OnBlockBroken(IPlayer byPlayer = null)
        {
            // Handled by block.GetDrops()
            /*if (Api.World.Side == EnumAppSide.Server)
            {
                inventory.DropAll(Pos.ToVec3d().Add(0.5, 0.5, 0.5), 4);
            }*/

            Api.World.BlockAccessor.RemoveBlockLight(GetLightHsv(), Pos);
        }

        public virtual string GetBlockName()
        {
            var props = StorageProps;
            if (props == null || inventory.Empty) return Lang.Get("Empty pile");

            string[] contentSummary = getContentSummary();
            if (contentSummary.Length == 1)
            {
                var firstSlot = inventory.FirstNonEmptySlot;

                ItemStack stack = firstSlot.Itemstack;
                int sumQ = inventory.Sum(s => s.StackSize);

                string name = firstSlot.Itemstack.Collectible.GetCollectibleInterface<IContainedCustomName>()?.GetContainedName(firstSlot, sumQ);
                if (name != null) return name;

                if (sumQ == 1) return stack.GetName();
                return contentSummary[0];
            }

            return Lang.Get("Ground Storage");
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            if (inventory.Empty) return;

            string[] contentSummary = getContentSummary();

            ItemStack stack = inventory.FirstNonEmptySlot.Itemstack;
            // Only add supplemental info for non-BlockEntities (otherwise it will be wrong or will get into a recursive loop, because right now this BEGroundStorage is the BlockEntity)
            if (contentSummary.Length == 1 && stack.Collectible.GetCollectibleInterface<IContainedCustomName>() == null && stack.Class == EnumItemClass.Block && ((Block)stack.Collectible).EntityClass == null)
            {
                string detailedInfo = stack.Block.GetPlacedBlockInfo(Api.World, Pos, forPlayer);
                if (detailedInfo != null && detailedInfo.Length > 0) dsc.Append(detailedInfo);
            } else
            {
                foreach (var line in contentSummary) dsc.AppendLine(line);
            }

            if (!inventory.Empty)
            {
                foreach (var slot in inventory)
                {
                    var temperature = slot.Itemstack?.Collectible.GetTemperature(Api.World, slot.Itemstack) ?? 0;

                    if (temperature > 20)
                    {
                        var f = slot.Itemstack?.Attributes.GetFloat("hoursHeatReceived") ?? 0;
                        dsc.AppendLine(Lang.Get("temperature-precise", temperature));
                        if (f > 0) dsc.AppendLine(Lang.Get("Fired for {0:0.##} hours", f));
                    }
                }
            }
        }

        public virtual string[] getContentSummary()
        {
            API.Datastructures.OrderedDictionary<string, int> dict = new ();

            if (StorageProps.Layout == EnumGroundStorageLayout.SingleCenter)
            {
                var slot = inventory.FirstNonEmptySlot;
                var stackInfo = slot?.Itemstack?.Collectible.GetCollectibleInterface<IContainedCustomName>()?.GetContainedInfo(slot);
                if (stackInfo != null) return [stackInfo];
            }

            foreach (var slot in inventory)
            {
                if (slot.Empty) continue;

                string stackInfo = slot.Itemstack.GetName();

                stackInfo = slot.Itemstack.Collectible.GetCollectibleInterface<IContainedCustomName>()?.GetContainedInfo(slot) ?? stackInfo;

                if (!dict.TryGetValue(stackInfo, out int cnt)) cnt = 0;

                dict[stackInfo] = cnt + slot.StackSize;
            }

            return dict.Select(elem => Lang.Get("{0}x {1}", elem.Value, elem.Key)).ToArray();
        }

        public override bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            float temp = 0;
            if (!Inventory.Empty)
            {
                foreach (var slot in Inventory)
                {
                    temp = Math.Max(temp, slot.Itemstack?.Collectible.GetTemperature(capi.World, slot.Itemstack) ?? 0);
                }
            }

            UseRenderer = temp >= 500;
            // enable the renderer before we need it to avoid a frame where there is no mesh rendered (flicker)
            if (renderer == null && temp >= 450)
            {
                capi.Event.EnqueueMainThreadTask(() =>
                {
                    if (renderer == null)
                    {
                        renderer = new GroundStorageRenderer(capi, this);
                    }
                },"groundStorageRendererE");
            }
            if (UseRenderer)
            {
                updateMeshes();
                return true;
            }
            // once the items cools down again we can remove the renderer
            if (renderer != null && temp < 450)
            {
                capi.Event.EnqueueMainThreadTask(() =>
                {
                    if (renderer != null)
                    {
                        renderer.Dispose();
                        renderer = null;
                    }
                }, "groundStorageRendererD");
            }
            NeedsRetesselation = false;
            lock (inventoryLock)
            {
                return base.OnTesselation(mesher, tesselator);
            }
        }

        protected Vec3f rotatedOffset(Vec3f offset, float radY)
        {
            Matrixf mat = new Matrixf();
            mat.Translate(0.5f, 0.5f, 0.5f).RotateY(radY).Translate(-0.5f, -0.5f, -0.5f);
            return mat.TransformVector(new Vec4f(offset.X, offset.Y, offset.Z, 1)).XYZ;
        }

        protected override float[][] genTransformationMatrices()
        {
            float[][] tfMatrices = new float[DisplayedItems][];

            Vec3f[] offs = new Vec3f[DisplayedItems];

            lock (inventoryLock)
            {
                GetLayoutOffset(offs);
            }

            for (int i = 0; i < tfMatrices.Length; i++)
            {
                Vec3f off = offs[i];
                off = new Matrixf().RotateY(MeshAngle).TransformVector(off.ToVec4f(0)).XYZ;

                float rotationAngle = MeshAngle;
                if (StorageProps.Layout == EnumGroundStorageLayout.Quadrants)
                {
                    rotationAngle += QuadrantMeshAngleOffset[i];
                }
                tfMatrices[i] =
                    new Matrixf()
                    .Translate(off.X + 0.5f, off.Y, off.Z + 0.5f)
                    .RotateY(rotationAngle)
                    .Translate(-0.5f, 0, -0.5f)
                    .Values
                ;
            }

            return tfMatrices;
        }

        public void GetLayoutOffset(Vec3f[] offs)
        {
            if (StorageProps == null) return;
            switch (StorageProps.Layout)
            {
                case EnumGroundStorageLayout.Messy12:
                case EnumGroundStorageLayout.SingleCenter:
                case EnumGroundStorageLayout.Stacking:
                    offs[0] = new Vec3f();
                    break;

                case EnumGroundStorageLayout.Halves:
                case EnumGroundStorageLayout.WallHalves:
                    // Left
                    offs[0] = new Vec3f(-0.25f, 0, 0);
                    // Right
                    offs[1] = new Vec3f(0.25f, 0, 0);
                    break;

                case EnumGroundStorageLayout.Quadrants:
                    // Top left
                    offs[0] = new Vec3f(-0.25f, 0, -0.25f);
                    // Top right
                    offs[1] = new Vec3f(-0.25f, 0, 0.25f);
                    // Bot left
                    offs[2] = new Vec3f(0.25f, 0, -0.25f);
                    // Bot right
                    offs[3] = new Vec3f(0.25f, 0, 0.25f);
                    break;
            }
        }

        protected override string getMeshCacheKey(ItemSlot slot)
        {
            return (StorageProps?.Layout == EnumGroundStorageLayout.Messy12 ? "messy12-" : "") + ItemModelCount + "x" + base.getMeshCacheKey(slot);
        }

        protected override MeshData getOrCreateMesh(ItemSlot slot, int index)
        {
            var stack = slot.Itemstack;
            if (stack.Class == EnumItemClass.Block)
            {
                if (stack.Block is IBlockMealContainer be and not BlockCrock) // Crocks don't render the actual meal mesh
                {
                    GetOrCreateMealMesh(be, stack, index);
                }
                else
                {
                    MeshRefs[index] = capi.TesselatorManager.GetDefaultBlockMeshRef(stack.Block);
                }
            }
            // shingle/bricks are items but uses Stacking layout to get the mesh, so this should be not needed atm
            else if (stack.Class == EnumItemClass.Item && StorageProps != null && StorageProps.Layout != EnumGroundStorageLayout.Stacking)
            {
                MeshRefs[index] = capi.TesselatorManager.GetDefaultItemMeshRef(stack.Item);
            }

            if (StorageProps?.Layout == EnumGroundStorageLayout.Messy12)
            {
                string key = getMeshCacheKey(slot);
                var mesh = getMesh(slot);
                if (mesh != null)
                {
                    return mesh;
                }

                var meshDataOne = getDefaultMesh(stack);
                applyDefaultTranforms(stack, meshDataOne);

                var meshData12 = meshDataOne.Clone().Clear();
                var bgs = Block as BlockGroundStorage;

                for (int i = 0; i < stack.StackSize; i++)
                {
                    var tf = bgs.Messy12Transforms[Math.Min(11, i)];

                    // Yes, we apply scaling and rotation multiple times to the same mesh here
                    // But its okay, as long as we don't apply translation multiple times, which we dont
                    meshDataOne.Rotate(0, GameMath.TWOPI * tf.Rotation.Y, 0);
                    meshDataOne.Scale(tf.Origin.ToVec3f(), tf.ScaleXYZ.X, tf.ScaleXYZ.Y, tf.ScaleXYZ.Z);
                    meshData12.AddMeshData(meshDataOne, tf.Translation.X, tf.Translation.Y, tf.Translation.Z);
                }

                MeshCache[key] = meshData12;

                return meshData12;
            }

            if (StorageProps?.Layout == EnumGroundStorageLayout.Stacking)
            {
                var key = getMeshCacheKey(slot);
                var mesh = getMesh(slot);

                if (mesh != null)
                {
                    if (UploadedMeshCache.TryGetValue(key, out MeshRefs[index]))
                    {
                        return mesh;
                    }
                    // if the key is not in the cache, then we need to re-upload the mesh and re-populate MeshRefs
                }

                if (mesh == null)
                {
                    var loc = StorageProps.StackingModel.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
                    nowTesselatingShape = Shape.TryGet(capi, loc);
                    nowTesselatingObj = stack.Collectible;

                    if (nowTesselatingShape == null)
                    {
                        capi.Logger.Error("Stacking model shape for collectible " + stack.Collectible.Code + " not found. Block will be invisible!");
                        return null;
                    }

                    if (StorageProps.CuboidsPerModel <= -1)
                    {
                        var selectiveElements = nowTesselatingShape.Elements.Select(ele => ele.Name + "/*").Take(ItemModelCount).ToArray();
                        capi.Tesselator.TesselateShape("storagePile", nowTesselatingShape, out mesh, this, null, 0, 0, 0, null, selectiveElements);
                    } else
                    {
                        capi.Tesselator.TesselateShape("storagePile", nowTesselatingShape, out mesh, this, null, 0, 0, 0, StorageProps.CuboidsPerModel * ItemModelCount);
                    }   
                }

                MeshCache[key] = mesh;

                // Must not dispose a meshref here. This would invalidate it also for other ground storage BEs
                //if (UploadedMeshCache.TryGetValue(key, out var mr)) mr.Dispose();

                if (Environment.CurrentManagedThreadId != RuntimeEnv.MainThreadId)
                {
                    Api.Event.EnqueueMainThreadTask(() =>
                    {
                        MultiTextureMeshRef newMeshRef;
                        if (!UploadedMeshCache.TryGetValue(key, out newMeshRef)) // Since this tesselation is enqueued in a separate thread we may have 2 enqueues for the same mesh, so we do need to check again
                        {
                            newMeshRef = capi.Render.UploadMultiTextureMesh(mesh);
                        }
                        UploadedMeshCache[key] = newMeshRef;
                        MeshRefs[index] = newMeshRef;
                        Api.World.BlockAccessor.MarkBlockDirty(Pos);
                    }, "groundstoragemeshupload");

                    return null;
                }

                MultiTextureMeshRef newMeshRef;
                if (!UploadedMeshCache.TryGetValue(key, out newMeshRef))
                {
                    newMeshRef = capi.Render.UploadMultiTextureMesh(mesh);
                }
                UploadedMeshCache[key] = newMeshRef;
                MeshRefs[index] = newMeshRef;
                return mesh;
            }

            var meshData = base.getOrCreateMesh(slot, index);
            if (stack.Collectible.Attributes?[AttributeTransformCode].Exists == true)
            {
                var transform = stack.Collectible.Attributes?[AttributeTransformCode].AsObject<ModelTransform>();
                ModelTransformsRenderer[index] = transform;
            }
            else
            {
                ModelTransformsRenderer[index] = null;
            }

            return meshData;
        }

#nullable enable
        public virtual void GetOrCreateMealMesh(IBlockMealContainer be, ItemStack stack, int index)
        {
            var mealMeshCache = capi.ModLoader.GetModSystem<MealMeshCache>();
            Vec3f? vec = be is BlockCookedContainer bc ? new Vec3f(0, bc.yoff / 16f, 0) : null;
            MeshRefs[index] = mealMeshCache.GetOrCreateMealInContainerMeshRef(be, stack, vec);
        }
#nullable disable

        public void TryIgnite()
        {
            if (burning || !CanIgnite) return;

            burning = true;
            burnStartTotalHours = Api.World.Calendar.TotalHours;
            MarkDirty();

            UpdateBurningState();
        }

        public void Extinguish()
        {
            if (!burning) return;

            burning = false;
            UnregisterTickListener();
            MarkDirty(true);
            Api.World.PlaySoundAt(new AssetLocation("sounds/effect/extinguish"), Pos, 0, null, false, 16);
        }

        /// <summary>
        /// Returns the amount of hours this coal pile has been lit until given timestamp
        /// </summary>
        /// <param name="currentTotalHours"></param>
        /// <returns></returns>
        public float GetLitHoursUntil(double currentTotalHours)
        {
            double totalHoursPassed = currentTotalHours - burnStartTotalHours;
            double burnHourTimeLeft = inventory[0].StackSize * burnHoursPerItem;
            return (float)Math.Max(0, Math.Min(totalHoursPassed , burnHourTimeLeft));
        }

        private void UpdateBurningState()
        {
            if (!burning) return;

            if (Api.World.Side == EnumAppSide.Client)
            {
                if (ambientSound == null || !ambientSound.IsPlaying)
                {
                    ambientSound = ((IClientWorldAccessor)Api.World).LoadSound(new SoundParams()
                    {
                        Location = new AssetLocation("sounds/held/torch-idle.ogg"),
                        ShouldLoop = true,
                        Position = Pos.ToVec3f().Add(0.5f, 0.25f, 0.5f),
                        DisposeOnFinish = false,
                        Volume = 1
                    });

                    if (ambientSound != null)
                    {
                        ambientSound.PlaybackPosition = ambientSound.SoundLengthSeconds * (float)Api.World.Rand.NextDouble();
                        ambientSound.Start();
                    }
                }

                listenerId = RegisterGameTickListener(OnBurningTickClient, 100);
            } else
            {
                if (!IsExternallyTicked)
                {
                    RegisterServerTickListener();
                }
            }
        }

        public void UnregisterTickListener()
        {
            if (listenerId != 0)
            {
                UnregisterGameTickListener(listenerId);
                listenerId = 0;
            }
        }

        public void RegisterServerTickListener()
        {
            if (listenerId == 0 && IsBurning)
            {
                listenerId = RegisterGameTickListener(OnBurningTickServer, 10000);
            }
        }

        public void OnExternalTick(float dt)
        {
            OnBurningTickServer(dt);
        }

        private void OnBurningTickClient(float dt)
        {
            if (burning && Api.World.Rand.NextDouble() < 0.93 && StorageProps != null)
            {
                var yOffset = ItemModelCount * StorageProps.ItemsPerModel / StorageProps.StackingCapacity;
                var pos = Pos.ToVec3d().Add(0, yOffset, 0);
                var rnd = Api.World.Rand;
                for (int i = 0; i < Entity.FireParticleProps.Length; i++)
                {
                    var particles = Entity.FireParticleProps[i];

                    particles.Velocity[1].avg = (float)(rnd.NextDouble() - 0.5);
                    particles.basePos.Set(pos.X + 0.5, pos.Y, pos.Z + 0.5);
                    if (i == 0)
                    {
                        particles.Quantity.avg = 1;
                    }
                    if (i == 1)
                    {
                        particles.Quantity.avg = 2;

                        particles.PosOffset[0].var = 0.39f;
                        particles.PosOffset[1].var = 0.39f;
                        particles.PosOffset[2].var = 0.39f;
                    }

                    Api.World.SpawnParticles(particles);
                }
            }
        }

        private void OnBurningTickServer(float dt)
        {
            facings.Shuffle(Api.World.Rand);

            var bh = GetBehavior<BEBehaviorBurning>();
            foreach (var val in facings)
            {
                var blockPos = Pos.AddCopy(val);
                var blockEntity = Api.World.BlockAccessor.GetBlockEntity(blockPos);
                if (blockEntity is BlockEntityCoalPile becp)
                {
                    becp.TryIgnite();
                    if (Api.World.Rand.NextDouble() < 0.75) break;
                }
                else if (blockEntity is BlockEntityGroundStorage besg)
                {
                    besg.TryIgnite();
                    if (Api.World.Rand.NextDouble() < 0.75) break;
                }
                else if (Api.World.Config.GetBool("allowFireSpread") && 0.5f > Api.World.Rand.NextDouble())
                {
                    var didSpread = bh.TrySpreadTo(blockPos);
                    if (didSpread && Api.World.Rand.NextDouble() < 0.75) break;
                }
            }

            var changed = false;
            while (Api.World.Calendar.TotalHours - burnStartTotalHours > burnHoursPerItem)
            {
                burnStartTotalHours += burnHoursPerItem;
                inventory[0].TakeOut(1);

                if (inventory[0].Empty)
                {
                    Api.World.BlockAccessor.SetBlock(0, Pos);
                    break;
                }

                changed = true;
            }

            if (changed)
            {
                MarkDirty(true);
            }
        }

        public byte[] GetLightHsv()
        {
            byte[] lighthsv = null;

            foreach (var slot in inventory)
            {
                if (slot.Empty) continue;
                var stacklighthsv = slot.Itemstack?.Collectible?.GetLightHsv(Api.World.BlockAccessor, null, slot.Itemstack);
                if (lighthsv == null) lighthsv = (byte[])stacklighthsv?.Clone();
                else lighthsv = ColorUtil.MergeLightHSV(lighthsv, stacklighthsv);
            }

            return lighthsv ?? new byte[3];
        }

        public void OnTransformed(IWorldAccessor worldAccessor, ITreeAttribute tree, int degreeRotation, Dictionary<int, AssetLocation> oldBlockIdMapping, Dictionary<int, AssetLocation> oldItemIdMapping, EnumAxis? flipAxis)
        {
            MeshAngle = tree.GetFloat("meshAngle");
            MeshAngle -= degreeRotation * GameMath.DEG2RAD;
            tree.SetFloat("meshAngle", MeshAngle);

            AttachFace = BlockFacing.ALLFACES[tree.GetInt("attachFace")];
            AttachFace = AttachFace.FaceWhenRotatedBy(0, -degreeRotation * GameMath.DEG2RAD, 0);
            tree.SetInt("attachFace", AttachFace?.Index ?? 0);
        }

        public override void OnBlockUnloaded()
        {
            base.OnBlockUnloaded();
            Dispose();
        }

        public override void OnBlockRemoved()
        {
            base.OnBlockRemoved();
            Dispose();
        }

        protected override void Dispose()
        {
            base.Dispose();
            renderer?.Dispose();
            ambientSound?.Stop();
        }

        public static void OnGameDisposed(ICoreClientAPI capi)
        {
            if (capi == null) return; // we're server side then

            Dictionary<string, MultiTextureMeshRef> UploadedMeshCache = ObjectCacheUtil.TryGet<Dictionary<string, MultiTextureMeshRef>>(capi, "groundStorageUMC");
            if (UploadedMeshCache != null)
            {
                foreach (var mesh in UploadedMeshCache.Values)
                {
                    mesh?.Dispose();
                }
            }
        }

        public virtual float GetHeatStrength(IWorldAccessor world, BlockPos heatSourcePos, BlockPos heatReceiverPos)
        {
            return IsBurning ? 10 : 0;
        }


    }
}
