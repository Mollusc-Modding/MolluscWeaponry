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

using System;
using System.Collections.Generic;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace MolluscWeaponry
{
    public class ItemDaggerBag : Item
    {
        public const string DaggersAttr = "molluscDaggers";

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
                if (!slot.Empty && slot.Itemstack.Collectible is ItemDaggerBag) return slot;
            }
            return null;
        }

        // ---- storage ---------------------------------------------------------------------------

        public bool Accepts(ItemStack stack)
        {
            if (stack == null || stack.Collectible == null || stack.Collectible is ItemDaggerBag) return false;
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

        // ---- rendering ---------------------------------------------------------------------------

        // The Wearable behavior would swap the item mesh for a whole seraph body wearing the worn
        // shape. Skip it so inventory/hand/ground use the bandolier's own model.
        public override void OnBeforeRender(ICoreClientAPI capi, ItemStack itemstack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
        }

        // ---- tooltip & help ----------------------------------------------------------------------

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            if (inSlot == null || inSlot.Itemstack == null) return;

            List<ItemStack> daggers = GetDaggers(inSlot.Itemstack, world);
            dsc.AppendLine(Lang.Get("molluscweaponry:daggerbag-contents", daggers.Count, capacity));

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
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return new WorldInteraction[]
            {
                new WorldInteraction() { ActionLangCode = "molluscweaponry:heldhelp-daggerbag-load", HotKeyCode = "shift", MouseButton = EnumMouseButton.Right }
            }.Append(base.GetHeldInteractionHelp(inSlot));
        }
    }
}
