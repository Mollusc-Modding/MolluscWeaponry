// Mollusc Weaponry - blowgun.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// Hold right click to draw breath, release to fire one dart taken from your hotbar/backpack.
// Each shot costs the blowgun 1 durability. Darts can break on impact like arrows.
//
// Blowgun item JSON attributes:
//   "ammo": "molluscweaponry:dart"     // what it fires (wildcard allowed)
//   "damage": 1.0                      // added to the dart's own damage
//   "minChargeSeconds": 0.3, "projectileSpeed": 1.6 (x vanilla spear speed), "dispersion": 0.4
// Dart item JSON attributes:
//   "damage", "damageTier", "breakChanceOnImpact", "projectileEntity" (entity code, with domain)

using System;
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
    public class ItemBlowgun : Item
    {
        private AssetLocation ammo;
        private float damage = 1f;
        private float minCharge = 0.3f;
        private double speedMul = 1.6;
        private double dispersion = 0.4;

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            JsonObject a = Attributes;
            ammo = new AssetLocation(a == null ? "molluscweaponry:dart" : a["ammo"].AsString("molluscweaponry:dart"));
            if (a == null) return;
            damage = a["damage"].AsFloat(1f);
            minCharge = a["minChargeSeconds"].AsFloat(0.3f);
            speedMul = a["projectileSpeed"].AsDouble(1.6);
            dispersion = a["dispersion"].AsDouble(0.4);
        }

        private ItemSlot FindAmmo(EntityAgent byEntity)
        {
            EntityPlayer eplr = byEntity as EntityPlayer;
            if (eplr == null || eplr.Player == null) return null;
            foreach (string invName in new string[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
            {
                IInventory inv = eplr.Player.InventoryManager.GetOwnInventory(invName);
                if (inv == null) continue;
                foreach (ItemSlot slot in inv)
                {
                    if (!slot.Empty && WildcardUtil.Match(ammo, slot.Itemstack.Collectible.Code)) return slot;
                }
            }
            return null;
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
            if (handling == EnumHandHandling.PreventDefault || !firstEvent) return;
            if (FindAmmo(byEntity) == null) return;

            DaggerThrow.StartAim(byEntity);
            handling = EnumHandHandling.PreventDefault;
        }

        public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            return true;
        }

        public override bool OnHeldInteractCancel(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, EnumItemUseCancelReason cancelReason)
        {
            DaggerThrow.CancelAim(byEntity, cancelReason);
            return true;
        }

        public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            bool fire = DaggerThrow.FinishAim(byEntity, secondsUsed, minCharge, api, null);
            DaggerThrow.ClearAimBonus(byEntity);
            if (!fire || byEntity.World.Side != EnumAppSide.Server || slot.Empty) return;

            ItemSlot ammoSlot = FindAmmo(byEntity);
            if (ammoSlot == null) return;

            ItemStack dart = ammoSlot.TakeOut(1);
            ammoSlot.MarkDirty();

            JsonObject da = dart.Collectible.Attributes;
            string entityCode = da == null ? null : da["projectileEntity"].AsString(null);
            float dmg = damage + (da == null ? 0f : da["damage"].AsFloat(0f));
            int tier = da == null ? 0 : da["damageTier"].AsInt(0);
            float breakChance = da == null ? 0.25f : da["breakChanceOnImpact"].AsFloat(0.25f);
            double speed = DaggerThrow.BaseSpeed * speedMul * byEntity.Stats.GetBlended("bowDrawingStrength");

            if (!Projectiles.Fire(byEntity, dart, entityCode, dmg, tier, breakChance, speed, dispersion, 0.05f, false, "sounds/bow-release", api.Logger))
            {
                EntityPlayer eplr = byEntity as EntityPlayer;
                if (eplr == null || eplr.Player == null || !eplr.Player.InventoryManager.TryGiveItemstack(dart, true))
                {
                    byEntity.World.SpawnItemEntity(dart, byEntity.Pos.XYZ);
                }
                return;
            }

            DamageItem(byEntity.World, byEntity, slot, 1);
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            dsc.AppendLine(Lang.Get("molluscweaponry:blowgun-damage", damage));
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return new WorldInteraction[]
            {
                new WorldInteraction() { ActionLangCode = "molluscweaponry:heldhelp-blowgun-fire", MouseButton = EnumMouseButton.Right }
            }.Append(base.GetHeldInteractionHelp(inSlot));
        }
    }
}
