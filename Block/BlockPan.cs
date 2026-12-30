using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

#nullable disable

namespace Vintagestory.GameContent
{
    public class PanningDrop : JsonItemStack
    {
        public NatFloat Chance;
        public string DropModbyStat;
        /// <summary>
        /// If true, will be removed when in playstyle "Homo Sapiens"
        /// </summary>
        public bool ManMade;
    }

    public class BlockPan : Block, ITexPositionSource, IContainedMeshSource, IHandBookPageCodeProvider
    {
        public Size2i AtlasSize { get; set; }

        ITexPositionSource ownTextureSource;
        TextureAtlasPosition matTexPosition;
        TextureAtlasPosition attributeTexPosition;

        ILoadedSound sound;
        Dictionary<string, PanningDrop[]> dropsBySourceMat;
        AssetLocation shapeEmpty;
        AssetLocation shapeFull;
        WorldInteraction[] interactions;
        float satietyUsedWhenPanning = 4f;
        AssetLocation attributeTextureLoc;

        public override string GetHeldTpUseAnimation(ItemSlot activeHotbarSlot, Entity forEntity)
        {
            string blockMatCode = GetBlockMaterialCode(activeHotbarSlot.Itemstack);
            if (blockMatCode == null) return null;

            return base.GetHeldTpUseAnimation(activeHotbarSlot, forEntity);
        }


        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            satietyUsedWhenPanning = Attributes["satietyUsedWhenPanning"].AsFloat(satietyUsedWhenPanning);

            dropsBySourceMat = Attributes["panningDrops"].AsObject<Dictionary<string, PanningDrop[]>>();
            shapeEmpty = Attributes["shapeEmpty"].AsObject<AssetLocation>("game:block/wood/pan/empty");
            shapeFull = Attributes["shapeFull"].AsObject<AssetLocation>("game:block/wood/pan/filled");
            attributeTextureLoc = Attributes["attributeTexture"].AsObject<AssetLocation>("game:block/wood/debarked/{type}");

            shapeEmpty = shapeEmpty?.WithPathPrefix("shapes/")?.WithPathAppendix(".json");
            shapeFull = shapeFull?.WithPathPrefix("shapes/")?.WithPathAppendix(".json");

            bool skipManmade = !api.World.Config.GetAsBool("loreContent", true);

            if (skipManmade)
            {
                var keys = dropsBySourceMat.Keys.ToArray();
                foreach (var key in keys)
                {
                    var drops = dropsBySourceMat[key];
                    List<PanningDrop> naturalDrops = new List<PanningDrop>();
                    foreach (var drop in drops)
                    {
                        if (!drop.ManMade) naturalDrops.Add(drop);
                    }

                    dropsBySourceMat[key] = naturalDrops.ToArray();
                }
            }


            foreach (var drops in dropsBySourceMat.Values)
            {
                for (int i = 0; i < drops.Length; i++)
                {
                    if (drops[i].Code.Path.Contains("{rocktype}")) continue;
                    drops[i].Resolve(api.World, "panningdrop");
                }
            }

            if (api.Side != EnumAppSide.Client) return;
            ICoreClientAPI capi = api as ICoreClientAPI;

            interactions = ObjectCacheUtil.GetOrCreate(api, "panInteractions", () =>
            {
                List<ItemStack> stacks = new List<ItemStack>();

                foreach (Block block in api.World.Blocks)
                {
                    if (block.IsMissing) continue;
                    if (block.CreativeInventoryTabs == null || block.CreativeInventoryTabs.Length == 0) continue;

                    if (IsPannableMaterial(block))
                    {
                        stacks.Add(new ItemStack(block));
                    }
                }

                ItemStack[] stacksArray = stacks.ToArray();

                return new WorldInteraction[]
                {
                    new WorldInteraction()
                    {
                        ActionLangCode = "heldhelp-addmaterialtopan",
                        MouseButton = EnumMouseButton.Right,
                        Itemstacks = stacks.ToArray(),
                        GetMatchingStacks = (wi, bs, es) => {
                            ItemStack stack = (api as ICoreClientAPI).World.Player.InventoryManager.ActiveHotbarSlot.Itemstack;
                            return GetBlockMaterialCode(stack) == null ? stacksArray : null;
                        },
                    },
                    new WorldInteraction()
                    {
                        ActionLangCode = "heldhelp-pan",
                        MouseButton = EnumMouseButton.Right,
                        ShouldApply = (wi, bs, es) => {
                            ItemStack stack = (api as ICoreClientAPI).World.Player.InventoryManager.ActiveHotbarSlot.Itemstack;
                            return GetBlockMaterialCode(stack) != null;
                        }
                    }
                };
            });
        }




        private ItemStack Resolve(EnumItemClass type, string code)
        {
            if (type == EnumItemClass.Block)
            {
                Block block = api.World.GetBlock(new AssetLocation(code));
                if (block == null)
                {
                    api.World.Logger.Error("Failed resolving panning block drop with code {0}. Will skip.", code);
                    return null;
                }
                return new ItemStack(block);

            }
            else
            {
                Item item = api.World.GetItem(new AssetLocation(code));
                if (item == null)
                {
                    api.World.Logger.Error("Failed resolving panning item drop with code {0}. Will skip.", code);
                    return null;
                }
                return new ItemStack(item);
            }
        }

        public TextureAtlasPosition this[string textureCode]
        {
            get
            {
                if (textureCode == "material") return matTexPosition;
                if (attributeTexPosition != null && textureCode == "wood-generic") return attributeTexPosition;
                return ownTextureSource[textureCode];
            }
        }

        public string GetPanType(ItemStack stack)
        {
            return stack?.Attributes?.GetString("panType", null);
        }

        public string GetBlockMaterialCode(ItemStack stack)
        {
            return stack?.Attributes?.GetString("materialBlockCode", null);
        }

        public void SetMaterial(ItemSlot slot, Block block)
        {
            slot.Itemstack.Attributes.SetString("materialBlockCode", block.Code.ToShortString());
        }

        public void RemoveMaterial(ItemSlot slot)
        {
            slot.Itemstack.Attributes.RemoveAttribute("materialBlockCode");
        }

        public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
            string blockMaterialCode = GetBlockMaterialCode(itemstack);
            string panType = GetPanType(itemstack);

            if (blockMaterialCode == null && panType == null) return;

            string key = getMeshCacheKey(itemstack, blockMaterialCode, panType);
            renderinfo.ModelRef = ObjectCacheUtil.GetOrCreate(capi, key, () =>
            {
                MeshData mesh = GenMesh(new DummySlot(itemstack), capi.BlockTextureAtlas, null);
                return capi.Render.UploadMultiTextureMesh(mesh);
            });
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            handling = EnumHandHandling.PreventDefault;

            if (!firstEvent && (GetBlockMaterialCode(slot.Itemstack) == null || byEntity.Controls.ShiftKey))
            {
                return;
            }

            IPlayer byPlayer = (byEntity as EntityPlayer)?.Player;
            if (byPlayer == null) return;
            if (blockSel != null && !byEntity.World.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak))
            {
                return;
            }

            string blockMatCode = GetBlockMaterialCode(slot.Itemstack);

            if (byEntity.Controls.ShiftKey)
            {
                base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
                return;
            }

            if (!byEntity.FeetInLiquid && api.Side == EnumAppSide.Client && blockMatCode != null)
            {
                (api as ICoreClientAPI).TriggerIngameError(this, "notinwater", Lang.Get("ingameerror-panning-notinwater"));
                return;
            }

            if (blockMatCode == null && blockSel != null)
            {
                TryTakeMaterial(slot, byEntity, blockSel.Position);
                slot.Itemstack.TempAttributes.SetBool("canpan", false);
                return;
            }

            if (blockMatCode != null)
            {
                slot.Itemstack.TempAttributes.SetBool("canpan", true);
            }
        }

        public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if ((byEntity.Controls.TriesToMove || byEntity.Controls.Jump) && !byEntity.Controls.Sneak) return false; // Cancel if the player begins walking

            IPlayer byPlayer = (byEntity as EntityPlayer)?.Player;
            if (byPlayer == null) return false;
            if (blockSel != null && !byEntity.World.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.BuildOrBreak))
            {
                return false;
            }


            string blockMaterialCode = GetBlockMaterialCode(slot.Itemstack);
            if (blockMaterialCode == null || !slot.Itemstack.TempAttributes.GetBool("canpan")) return false;

            Vec3d pos = byEntity.Pos.AheadCopy(0.4f).XYZ;
            pos.Y += byEntity.LocalEyePos.Y - 0.4f;

            if (secondsUsed > 0.5f && api.World.Rand.NextDouble() > 0.5)
            {
                Block block = api.World.GetBlock(new AssetLocation(blockMaterialCode));
                Vec3d particlePos = pos.Clone();

                particlePos.X += GameMath.Sin(-secondsUsed * 20) / 5f;
                particlePos.Z += GameMath.Cos(-secondsUsed * 20) / 5f;
                particlePos.Y -= 0.07f;

                byEntity.World.SpawnCubeParticles(particlePos, new ItemStack(block), 0.3f, (int)(1.5f + (float)api.World.Rand.NextDouble()), 0.3f + (float)api.World.Rand.NextDouble() / 6f, (byEntity as EntityPlayer)?.Player);
            }


            if (byEntity.World is IClientWorldAccessor)
            {
                ModelTransform tf = new ModelTransform();

                tf.EnsureDefaultValues();

                tf.Origin.Set(0f, 0, 0f);

                if (secondsUsed > 0.5f)
                {
                    tf.Translation.X = Math.Min(0.25f, GameMath.Cos(10 * secondsUsed) / 4f);
                    tf.Translation.Y = Math.Min(0.15f, GameMath.Sin(10 * secondsUsed) / 6.666f);

                    if (sound == null)
                    {
                        sound = (api as ICoreClientAPI).World.LoadSound(new SoundParams()
                        {
                            Location = new AssetLocation("sounds/player/panning.ogg"),
                            ShouldLoop = false,
                            RelativePosition = true,
                            Position = new Vec3f(),
                            DisposeOnFinish = true,
                            Volume = 0.5f,
                            Range = 8
                        });

                        sound.Start();
                    }
                }

                tf.Translation.X -= Math.Min(1.6f, secondsUsed * 4 * 1.57f);
                tf.Translation.Y -= Math.Min(0.1f, secondsUsed * 2);
                tf.Translation.Z -= Math.Min(1f, secondsUsed * 180);

                tf.Scale = 1 + Math.Min(0.6f, 2 * secondsUsed);

                return secondsUsed <= 4f;
            }

            // Let the client decide when he is done eating
            return true;
        }


        public override bool OnHeldInteractCancel(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, EnumItemUseCancelReason cancelReason)
        {
            if (cancelReason == EnumItemUseCancelReason.ReleasedMouse)
            {
                return false;
            }

            if (api.Side == EnumAppSide.Client)
            {
                sound?.Stop();
                sound = null;
            }
            return true;
        }


        public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            sound?.Stop();
            sound = null;

            if (secondsUsed >= 3.4f)
            {
                string code = GetBlockMaterialCode(slot.Itemstack);

                if (api.Side == EnumAppSide.Server && code != null)
                {
                    CreateDrop(byEntity, code);
                }

                RemoveMaterial(slot);
                slot.MarkDirty();

                byEntity.GetBehavior<EntityBehaviorHunger>()?.ConsumeSaturation(satietyUsedWhenPanning);
            }
        }



        private void CreateDrop(EntityAgent byEntity, string fromBlockCode)
        {
            IPlayer player = (byEntity as EntityPlayer)?.Player;

            PanningDrop[] drops = null;
            foreach (var val in dropsBySourceMat.Keys)
            {
                if (WildcardUtil.Match(val, fromBlockCode))
                {
                    drops = dropsBySourceMat[val];
                }
            }

            if (drops == null)
            {
                throw new InvalidOperationException("Coding error, no drops defined for source mat " + fromBlockCode);
            }

            string rocktype = api.World.GetBlock(new AssetLocation(fromBlockCode))?.Variant["rock"];

            drops.Shuffle(api.World.Rand);

            for (int i = 0; i < drops.Length; i++)
            {
                PanningDrop drop = drops[i];

                double rnd = api.World.Rand.NextDouble();

                float extraMul = 1f;
                if (drop.DropModbyStat != null)
                {
                    // If the stat does not exist, then GetBlended returns 1 \o/
                    extraMul = byEntity.Stats.GetBlended(drop.DropModbyStat);
                }

                float val = drop.Chance.nextFloat() * extraMul;


                ItemStack stack = drop.ResolvedItemstack;

                if (drops[i].Code.Path.Contains("{rocktype}"))
                {
                    stack = Resolve(drops[i].Type, drops[i].Code.Path.Replace("{rocktype}", rocktype));
                }

                if (rnd < val && stack != null)
                {
                    stack = stack.Clone();
                    if (player == null || !player.InventoryManager.TryGiveItemstack(stack, true))
                    {
                        api.World.SpawnItemEntity(stack, byEntity.Pos.XYZ);
                    }
                    break;
                }
            }
        }


        public virtual bool IsPannableMaterial(Block block)
        {
            return block.Attributes?.IsTrue("pannable") == true;
        }


        protected virtual void TryTakeMaterial(ItemSlot slot, EntityAgent byEntity, BlockPos position)
        {
            Block block = api.World.BlockAccessor.GetBlock(position);
            if (IsPannableMaterial(block))
            {
                if (api.World.BlockAccessor.GetBlock(position.UpCopy()).Id != 0)
                {
                    if (api.Side == EnumAppSide.Client)
                    {
                        (api as ICoreClientAPI).TriggerIngameError(this, "noair", Lang.Get("ingameerror-panning-requireairabove"));
                    }
                    return;
                }

                string layer = block.Variant["layer"];
                if (layer != null)
                {
                    string baseCode = block.FirstCodePart() + "-" + block.FirstCodePart(1);
                    Block origblock = api.World.GetBlock(new AssetLocation(baseCode));
                    SetMaterial(slot, origblock);

                    if (layer == "1")
                    {
                        api.World.BlockAccessor.SetBlock(0, position);
                    }
                    else
                    {
                        var code = block.CodeWithVariant("layer", "" + (int.Parse(layer) - 1));
                        Block reducedBlock = api.World.GetBlock(code);
                        api.World.BlockAccessor.SetBlock(reducedBlock.BlockId, position);
                    }

                    api.World.BlockAccessor.TriggerNeighbourBlockUpdate(position);

                }
                else
                {
                    Block reducedBlock;
                    string pannedBlock = block.Attributes["pannedBlock"].AsString();
                    if (pannedBlock != null)
                    {
                        reducedBlock = api.World.GetBlock(AssetLocation.Create(pannedBlock, block.Code.Domain));
                    }
                    else
                    {
                        reducedBlock = api.World.GetBlock(block.CodeWithVariant("layer", "7"));
                    }

                    if (reducedBlock != null)
                    {
                        SetMaterial(slot, block);
                        api.World.BlockAccessor.SetBlock(reducedBlock.BlockId, position);
                        api.World.BlockAccessor.TriggerNeighbourBlockUpdate(position);
                    }
                    else
                    {
                        api.Logger.Warning("Missing \"pannedBlock\" attribute for pannable block " + block.Code.ToShortString());
                    }
                }

                slot.MarkDirty();
            }
        }


        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return interactions.Append(base.GetHeldInteractionHelp(inSlot));
        }

        public override string GetHeldItemName(ItemStack itemStack)
        {
            string panType = GetPanType(itemStack);

            if (panType != null)
            {
                return Lang.GetMatchingIfExists($"{Code.Domain}:block-{Code.Path}-{panType}")
                    ?? base.GetHeldItemName(itemStack);
            }

            return base.GetHeldItemName(itemStack);
        }

        public MeshData GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos atBlockPos)
        {
            string blockMaterialCode = GetBlockMaterialCode(slot.Itemstack);

            ICoreClientAPI capi = api as ICoreClientAPI;
            AssetLocation shapeloc = blockMaterialCode != null ? shapeFull : shapeEmpty;

            Shape shape = API.Common.Shape.TryGet(capi, shapeloc);

            Block blockMat = blockMaterialCode != null ? capi.World.GetBlock(blockMaterialCode) : null;

            AtlasSize = capi.BlockTextureAtlas.Size;

            if (blockMat != null)
            {
                matTexPosition = capi.BlockTextureAtlas.GetPosition(blockMat, "up");
            }

            string panType = GetPanType(slot.Itemstack);
            if (panType != null)
            {
                var loc = attributeTextureLoc.Clone();
                loc.Path = FillPlaceHolder(loc.Path, "type", panType);
                capi.BlockTextureAtlas.GetOrInsertTexture(loc, out _, out attributeTexPosition);
            }

            ownTextureSource = capi.Tesselator.GetTextureSource(this);

            MeshData meshdata;
            if (blockMat != null || attributeTexPosition != null)
            {
                capi.Tesselator.TesselateShape($"{shapeloc.GetName()}pan", shape, out meshdata, this);
            }
            else capi.Tesselator.TesselateBlock(this, out meshdata);

            attributeTexPosition = null;
            return meshdata;
        }

        private string getMeshCacheKey(ItemStack stack, string blockMaterialCode, string panType)
        {
            string code = stack.Collectible.Code.ToShortString();
            if (panType != null) code = $"{code}-{panType}";
            return blockMaterialCode == null ? code : $"{code}-pan-filled-{blockMaterialCode}";
        }

        public string GetMeshCacheKey(ItemSlot slot)
        {
            var stack = slot.Itemstack;
            return getMeshCacheKey(stack, GetBlockMaterialCode(stack), GetPanType(stack));
        }

        public string HandbookPageCodeForStack(IWorldAccessor world, ItemStack stack)
        {
            var cleanStack = stack.Clone();
            cleanStack.Attributes.RemoveAttribute("materialBlockCode");
            return GuiHandbookItemStackPage.PageCodeForStack(cleanStack);
        }
    }
}
