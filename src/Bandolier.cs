// Mollusc Weaponry - dagger bandolier.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// A wearable (emblem slot, like a brooch) that stores throwing daggers.
//   - Held: sneak + right click loads daggers from your hotbar/backpack. If there is nothing to
//     load, it empties the bandolier back into your inventory instead. Plain right click wears it.
//   - Worn: daggers held in your hand use the bandolier's throw stats, ignore running/jumping aim
//     penalties, and after each throw the next dagger is drawn from the bandolier into your hand
//     (see ItemThrowingDagger in Throwing.cs). Each draw costs bandolier durability ("wearByMetal").
//   - If a draw would break the bandolier, its remaining daggers are given back / dropped first.
//
// Item JSON attributes (per tier via attributesByType):
//   "capacity": 6,                                   // max daggers stored
//   "minChargeSeconds": 0.25,                        // draw time for hand throws while worn (hand: 0.35)
//   "throwSpeedMul": 1.2,                            // hand-throw speed while worn (hand: 1.0)
//   "throwDispersion": 0.35,                         // aim spread while worn, lower = more accurate (hand: 0.75)
//   "accepts": "molluscweaponry:daggerthrow-*",      // what can be loaded (wildcard)
//   "wearByMetal": { "copper": 1, ..., "*": 1 }      // durability lost per dagger drawn, by the dagger's "metal" variant
//
// Customisation: the crafting recipe's letters say which ingredient sets which texture
// (M = main leather, I = interior leather, W = grip wrap, N = nails and strips -> blades).
// The chosen textures are stored on the stack ("molluscLook") and used for the inventory/held
// model. (The worn model uses the item's default textures: per-stack worn textures need
// IAttachableToEntity, whose Dictionary parameter the game's mod compiler can't reference.)

using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MolluscWeaponry
{
    public class ItemBandolier : Item
    {
        public const string DaggersAttr = "molluscDaggers";
        public const string LookAttr = "molluscLook";

        // Recipe letter -> shape texture code it customises.
        private static readonly Dictionary<char, string> LookSlots = new Dictionary<char, string>
        {
            { 'M', "leather" },
            { 'I', "interiorleather" },
            { 'W', "leatherwrappedhandle" },
            { 'N', "blade" }
        };

        private Dictionary<string, MultiTextureMeshRef> meshRefs = new Dictionary<string, MultiTextureMeshRef>();

        private int capacity = 6;
        private AssetLocation accepts;

        public float MinCharge = DaggerThrow.BaseMinCharge;
        public double SpeedMul = 1.0;
        public double Dispersion = DaggerThrow.BaseDispersion;

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            capacity = Attributes == null ? 6 : Math.Max(1, Attributes["capacity"].AsInt(6));
            accepts = new AssetLocation(Attributes == null ? "molluscweaponry:daggerthrow-*" : Attributes["accepts"].AsString("molluscweaponry:daggerthrow-*"));
            if (Attributes != null)
            {
                MinCharge = Attributes["minChargeSeconds"].AsFloat(DaggerThrow.BaseMinCharge);
                SpeedMul = Attributes["throwSpeedMul"].AsDouble(1.0);
                Dispersion = Attributes["throwDispersion"].AsDouble(DaggerThrow.BaseDispersion);
            }
        }

        // The bandolier the entity is wearing (character gear slots), or null.
        public static ItemSlot FindWorn(EntityAgent byEntity)
        {
            EntityPlayer eplr = byEntity as EntityPlayer;
            if (eplr == null || eplr.Player == null || eplr.Player.InventoryManager == null) return null;
            IInventory gear = eplr.Player.InventoryManager.GetOwnInventory(GlobalConstants.characterInvClassName);
            if (gear == null) return null;
            foreach (ItemSlot slot in gear)
            {
                if (!slot.Empty && slot.Itemstack.Collectible is ItemBandolier) return slot;
            }
            return null;
        }

        // ---- storage ---------------------------------------------------------------------------

        public bool Accepts(ItemStack stack)
        {
            if (stack == null || stack.Collectible == null || stack.Collectible is ItemBandolier) return false;
            return WildcardUtil.Match(accepts, stack.Collectible.Code);
        }

        public List<ItemStack> GetDaggers(ItemStack bag, IWorldAccessor world)
        {
            List<ItemStack> list = new List<ItemStack>();
            ITreeAttribute tree = bag.Attributes.GetTreeAttribute(DaggersAttr);
            if (tree == null) return list;

            for (int i = 0; i < tree.Count; i++)
            {
                ItemStack stack = tree.GetItemstack(i.ToString());
                if (stack == null) continue;
                if (world != null) stack.ResolveBlockOrItem(world);
                if (stack.Collectible != null) list.Add(stack);
            }
            return list;
        }

        public void SetDaggers(ItemStack bag, List<ItemStack> daggers)
        {
            TreeAttribute tree = new TreeAttribute();
            for (int i = 0; i < daggers.Count; i++)
            {
                tree.SetItemstack(i.ToString(), daggers[i]);
            }
            bag.Attributes[DaggersAttr] = tree;
        }

        public int Count(ItemStack bag)
        {
            ITreeAttribute tree = bag.Attributes.GetTreeAttribute(DaggersAttr);
            return tree == null ? 0 : tree.Count;
        }

        public int WearFor(ItemStack dagger)
        {
            if (Attributes == null || dagger == null) return 1;
            JsonObject wear = Attributes["wearByMetal"];
            string metal = dagger.Collectible.Variant["metal"];
            if (metal != null && wear[metal].Exists) return Math.Max(0, wear[metal].AsInt(1));
            return Math.Max(0, wear["*"].AsInt(1));
        }

        // ---- drawing into the hand (server side) -----------------------------------------------

        // Moves one dagger from the bandolier into an empty hand slot, preferring the same kind as
        // "preferCode". Returns false if the bandolier is empty.
        public bool DrawInto(ItemSlot bagSlot, ItemSlot handSlot, EntityAgent byEntity, AssetLocation preferCode)
        {
            IWorldAccessor world = byEntity.World;
            if (world.Side != EnumAppSide.Server || bagSlot == null || bagSlot.Empty || !handSlot.Empty) return false;

            ItemStack bag = bagSlot.Itemstack;
            List<ItemStack> daggers = GetDaggers(bag, world);
            if (daggers.Count == 0) return false;

            int pick = daggers.Count - 1;
            if (preferCode != null)
            {
                for (int i = daggers.Count - 1; i >= 0; i--)
                {
                    if (daggers[i].Collectible.Code.Equals(preferCode)) { pick = i; break; }
                }
            }
            ItemStack dagger = daggers[pick];
            daggers.RemoveAt(pick);

            handSlot.Itemstack = dagger;
            handSlot.MarkDirty();

            // Wear the bandolier. If this draw breaks it, hand back whatever is still inside first.
            int wear = WearFor(dagger);
            int remaining = GetRemainingDurability(bag);
            if (wear > 0 && remaining <= wear && daggers.Count > 0)
            {
                GiveOrDrop(daggers, byEntity);
                daggers = new List<ItemStack>();
            }
            SetDaggers(bag, daggers);
            bagSlot.MarkDirty();

            if (wear > 0) DamageItem(world, byEntity, bagSlot, wear);
            return true;
        }

        // ---- loading / unloading (sneak + right click while held) ------------------------------

        private void LoadOrUnload(ItemSlot bagSlot, EntityAgent byEntity)
        {
            IWorldAccessor world = byEntity.World;
            if (world.Side != EnumAppSide.Server) return;

            EntityPlayer eplr = byEntity as EntityPlayer;
            if (eplr == null || eplr.Player == null) return;
            IPlayer player = eplr.Player;

            ItemStack bag = bagSlot.Itemstack;
            List<ItemStack> daggers = GetDaggers(bag, world);
            int loaded = 0;

            foreach (string invName in new string[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
            {
                IInventory inv = player.InventoryManager.GetOwnInventory(invName);
                if (inv == null) continue;

                foreach (ItemSlot slot in inv)
                {
                    if (daggers.Count >= capacity) break;
                    if (slot == bagSlot || slot.Empty || !Accepts(slot.Itemstack)) continue;

                    while (daggers.Count < capacity && !slot.Empty)
                    {
                        daggers.Add(slot.TakeOut(1));
                        loaded++;
                    }
                    slot.MarkDirty();
                }
            }

            if (loaded > 0)
            {
                SetDaggers(bag, daggers);
                bagSlot.MarkDirty();
                world.PlaySoundAt(new AssetLocation("sounds/player/build"), byEntity, player, true, 8);
                return;
            }

            // Nothing to load: empty the bandolier instead.
            if (daggers.Count > 0)
            {
                SetDaggers(bag, new List<ItemStack>());
                bagSlot.MarkDirty();
                GiveOrDrop(daggers, byEntity);
                world.PlaySoundAt(new AssetLocation("sounds/player/build"), byEntity, player, true, 8);
            }
        }

        private static void GiveOrDrop(List<ItemStack> stacks, EntityAgent byEntity)
        {
            EntityPlayer eplr = byEntity as EntityPlayer;
            foreach (ItemStack stack in stacks)
            {
                bool given = eplr != null && eplr.Player != null && eplr.Player.InventoryManager.TryGiveItemstack(stack, true);
                if (!given)
                {
                    byEntity.World.SpawnItemEntity(stack, byEntity.Pos.XYZ.Add(0, 0.5, 0));
                }
            }
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (firstEvent && byEntity.Controls.ShiftKey)
            {
                LoadOrUnload(slot, byEntity);
                handling = EnumHandHandling.PreventDefault;
                return;
            }
            // Plain right click: the Wearable behavior puts it on.
            base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
        }

        // ---- customisation (crafting) -------------------------------------------------------------

        public override void OnCreatedByCrafting(ItemSlot[] allInputslots, ItemSlot outputSlot, IRecipeBase byRecipe)
        {
            base.OnCreatedByCrafting(allInputslots, outputSlot, byRecipe);

            // This also runs for handbook previews, with whatever slots the handbook passes in.
            // A look is cosmetic, so never let it break crafting or the handbook.
            try
            {
                string layout = Attributes == null ? null : Attributes["lookLayout"].AsString(null);
                ApplyLook(allInputslots, outputSlot, byRecipe as GridRecipe, layout);
            }
            catch (Exception e)
            {
                if (api != null) api.Logger.Warning("[molluscweaponry] Could not read bandolier look from the crafting grid: {0}", e.Message);
            }
        }

        // "layout" is the tier's "lookLayout" attribute: the recipe pattern's letters, e.g. "_W_,INM,_W_".
        // It lives on the item, not read from the recipe, because the server clears
        // GridRecipe.IngredientPattern after loading (it is null when crafting).
        private static void ApplyLook(ItemSlot[] slots, ItemSlot outputSlot, GridRecipe recipe, string layout)
        {
            if (recipe == null || outputSlot == null || outputSlot.Itemstack == null || slots == null || layout == null) return;

            // Flattened to Width * Height cells, row by row (same layout as ResolvedIngredients).
            string pattern = layout.Replace(",", "").Replace("\t", "").Replace("\r", "").Replace("\n", "");
            int w = recipe.Width, h = recipe.Height;
            if (w <= 0 || h <= 0 || pattern.Length != w * h) return;

            int gridSize = (int)Math.Round(Math.Sqrt(slots.Length));
            if (gridSize * gridSize != slots.Length || w > gridSize || h > gridSize) return;

            // Find where in the grid the recipe was placed.
            for (int dy = 0; dy + h <= gridSize; dy++)
            {
                for (int dx = 0; dx + w <= gridSize; dx++)
                {
                    if (!PlacedAt(recipe, pattern, slots, gridSize, dx, dy)) continue;
                    ReadLook(recipe, pattern, slots, gridSize, dx, dy, outputSlot.Itemstack);
                    return;
                }
            }
        }

        private static bool IsEmptyCell(char c)
        {
            return c == '_' || c == ' ';
        }

        private static bool PlacedAt(GridRecipe recipe, string pattern, ItemSlot[] slots, int gridSize, int dx, int dy)
        {
            int w = recipe.Width, h = recipe.Height;
            // ResolvedIngredients has one entry per pattern cell (null = empty).
            // (recipe.Ingredients is a Dictionary, which the game's mod compiler can't see.)
            CraftingRecipeIngredient[] resolved = recipe.ResolvedIngredients;

            for (int y = 0; y < gridSize; y++)
            {
                for (int x = 0; x < gridSize; x++)
                {
                    int py = y - dy, px = x - dx;
                    bool inside = py >= 0 && py < h && px >= 0 && px < w;
                    int idx = py * w + px;
                    CraftingRecipeIngredient ing = inside && resolved != null && idx < resolved.Length ? resolved[idx] : null;

                    ItemSlot slot = slots[y * gridSize + x];
                    if (ing == null)
                    {
                        if (slot != null && !slot.Empty) return false;
                        continue;
                    }
                    if (slot == null || slot.Empty) return false;
                    if (!ing.SatisfiesAsIngredient(slot.Itemstack, false)) return false;
                    // The item's layout must agree with the recipe about which cells are filled.
                    if (IsEmptyCell(pattern[idx])) return false;
                }
            }
            return true;
        }

        private static void ReadLook(GridRecipe recipe, string pattern, ItemSlot[] slots, int gridSize, int dx, int dy, ItemStack output)
        {
            int w = recipe.Width, h = recipe.Height;
            TreeAttribute look = new TreeAttribute();
            for (int py = 0; py < h; py++)
            {
                for (int px = 0; px < w; px++)
                {
                    string texCode;
                    if (!LookSlots.TryGetValue(pattern[py * w + px], out texCode) || look.HasAttribute(texCode)) continue;

                    int si = (py + dy) * gridSize + (px + dx);
                    if (si < 0 || si >= slots.Length) continue;
                    ItemSlot slot = slots[si];
                    if (slot == null || slot.Empty) continue;

                    string tex = TextureFor(slot.Itemstack);
                    if (tex != null) look.SetString(texCode, tex);
                }
            }
            if (look.Count > 0) output.Attributes[LookAttr] = look;
        }

        // Texture an ingredient gives its part of the bandolier.
        private static string TextureFor(ItemStack stack)
        {
            CollectibleObject coll = stack.Collectible;
            if (coll == null || coll.Code == null) return null;
            string path = coll.Code.Path;
            string domain = coll.Code.Domain;

            if (path.StartsWith("leather-"))
            {
                string color = coll.Variant["color"];
                if (color == null) return null;
                if (coll.Variant["type"] == "sturdy" && color == "plain") return domain + ":block/leather/chromium";
                return domain + ":block/leather/" + color;
            }
            if (path.StartsWith("metalnailsandstrips-"))
            {
                string metal = coll.Variant["metal"];
                return metal == null ? null : domain + ":block/metal/ingot/" + metal;
            }
            return null;
        }

        private static ITreeAttribute GetLook(ItemStack stack)
        {
            if (stack == null || stack.Attributes == null) return null;
            ITreeAttribute look = stack.Attributes.GetTreeAttribute(LookAttr);
            return look == null || look.Count == 0 ? null : look;
        }

        private static string LookKey(ITreeAttribute look)
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, IAttribute> kv in look)
            {
                parts.Add(kv.Key + "=" + kv.Value.GetValue());
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join("|", parts.ToArray());
        }

        // ---- rendering ---------------------------------------------------------------------------
        //
        // Note: the game compiles this file without a reference to System.Collections, so any game
        // API member typed as Dictionary<,> (Item.Textures, Shape.Textures, ContainedTextureSource,
        // IAttachableToEntity.CollectTextures, ...) fails to compile. The code below avoids them.

        // Crafted textures first, then the tier's defaults from the item JSON ("lookTextures").
        private class LookTextureSource : ITexPositionSource
        {
            private readonly ICoreClientAPI capi;
            private readonly JsonObject defaults;
            private readonly ITreeAttribute look;

            public LookTextureSource(ICoreClientAPI capi, JsonObject defaults, ITreeAttribute look)
            {
                this.capi = capi;
                this.defaults = defaults;
                this.look = look;
            }

            public Size2i AtlasSize
            {
                get { return capi.ItemTextureAtlas.Size; }
            }

            public TextureAtlasPosition this[string textureCode]
            {
                get
                {
                    string path = look.GetString(textureCode);
                    if (!string.IsNullOrEmpty(path))
                    {
                        TextureAtlasPosition pos = GetOrInsert(new AssetLocation(path));
                        if (pos != null) return pos;
                    }
                    string def = defaults == null || !defaults.Exists ? null : defaults[textureCode].AsString(null);
                    TextureAtlasPosition defPos = string.IsNullOrEmpty(def) ? null : GetOrInsert(new AssetLocation(def));
                    return defPos ?? capi.ItemTextureAtlas.UnknownTexturePosition;
                }
            }

            private TextureAtlasPosition GetOrInsert(AssetLocation loc)
            {
                TextureAtlasPosition pos = capi.ItemTextureAtlas[loc];
                if (pos != null) return pos;

                IAsset asset = capi.Assets.TryGet(loc.Clone().WithPathPrefixOnce("textures/").WithPathAppendixOnce(".png"));
                if (asset == null) return null;

                int subId;
                capi.ItemTextureAtlas.GetOrInsertTexture(loc, out subId, out pos, () => asset.ToBitmap(capi));
                return pos;
            }
        }

        // The Wearable behavior would swap the item mesh for a whole seraph body wearing the worn
        // shape. Skip it so inventory/hand/ground use the bandolier's own model - with the crafted
        // look when the stack has one.
        public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
            ITreeAttribute look = GetLook(itemstack);
            if (look == null) return;

            string key = LookKey(look);
            MultiTextureMeshRef meshRef;
            if (!meshRefs.TryGetValue(key, out meshRef))
            {
                MeshData mesh = GenMesh(capi, look);
                if (mesh == null) return;
                meshRef = capi.Render.UploadMultiTextureMesh(mesh);
                meshRefs[key] = meshRef;
            }
            renderinfo.ModelRef = meshRef;
        }

        private MeshData GenMesh(ICoreClientAPI capi, ITreeAttribute look)
        {
            if (Shape == null || Shape.Base == null) return null;
            AssetLocation shapeLoc = Shape.Base.Clone().WithPathPrefixOnce("shapes/").WithPathAppendixOnce(".json");
            Shape shape = Vintagestory.API.Common.Shape.TryGet(capi, shapeLoc);
            if (shape == null) return null;

            ITexPositionSource texSource = new LookTextureSource(capi, Attributes == null ? null : Attributes["lookTextures"], look);
            MeshData mesh;
            capi.Tesselator.TesselateShape("bandolier", shape, out mesh, texSource);
            return mesh;
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            foreach (MultiTextureMeshRef meshRef in meshRefs.Values)
            {
                if (meshRef != null) meshRef.Dispose();
            }
            meshRefs.Clear();
            base.OnUnloaded(api);
        }

        // ---- tooltip & help ----------------------------------------------------------------------

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            if (inSlot == null || inSlot.Itemstack == null) return;

            List<ItemStack> daggers = GetDaggers(inSlot.Itemstack, world);
            dsc.AppendLine(Lang.Get("molluscweaponry:bandolier-contents", daggers.Count, capacity));

            Dictionary<string, int> counts = new Dictionary<string, int>();
            List<string> order = new List<string>();
            foreach (ItemStack d in daggers)
            {
                string name = d.GetName();
                if (!counts.ContainsKey(name)) { counts[name] = 0; order.Add(name); }
                counts[name]++;
            }
            foreach (string name in order)
            {
                dsc.AppendLine("  " + counts[name] + "x " + name);
            }

            ITreeAttribute look = GetLook(inSlot.Itemstack);
            if (look == null) return;
            AppendLook(dsc, look, "leather", "bandolier-look-leather");
            AppendLook(dsc, look, "interiorleather", "bandolier-look-interior");
            AppendLook(dsc, look, "leatherwrappedhandle", "bandolier-look-grips");
            AppendLook(dsc, look, "blade", "bandolier-look-blades");
        }

        // "Lining: Red" etc. Uses the vanilla colour / metal names when they exist.
        private static void AppendLook(StringBuilder dsc, ITreeAttribute look, string texCode, string langKey)
        {
            string tex = look.GetString(texCode);
            if (string.IsNullOrEmpty(tex)) return;
            string word = tex.Substring(tex.LastIndexOf('/') + 1);
            string name = word;
            string key = texCode == "blade" ? "game:material-" + word : "game:color-" + word;
            if (Lang.HasTranslation(key)) name = Lang.Get(key);
            else if (word == "chromium") name = Lang.Get("molluscweaponry:bandolier-look-sturdy");
            dsc.AppendLine(Lang.Get("molluscweaponry:" + langKey, name));
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return new WorldInteraction[]
            {
                new WorldInteraction() { ActionLangCode = "molluscweaponry:heldhelp-bandolier-load", HotKeyCode = "shift", MouseButton = EnumMouseButton.Right }
            }.Append(base.GetHeldInteractionHelp(inSlot));
        }
    }
}
