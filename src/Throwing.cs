// Mollusc Weaponry - shared projectile firing, dagger throwing, and the throwing dagger item class.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// Throwing daggers have no durability. Each hand throw has a small chance to break the dagger on
// impact ("breakChanceOnThrow", same mechanism as vanilla arrows' breakChanceOnImpact).
//
// With a dagger bandolier worn in the emblem slot (see DaggerBag.cs), daggers held in the hand:
//   - use the bandolier's draw time, throw speed and spread instead of their own;
//   - ignore the running/jumping aim penalties while aiming;
//   - are replaced in the hand from the bandolier right after each throw.
//
// Dagger item JSON attributes (all resolved per variant, so *ByType works):
//   "spearEntityCode"     projectile entity, with domain (e.g. "molluscweaponry:daggerthrow-steel")
//   "damage", "damageTier", "ignoreInvFrames"   - as vanilla spears
//   "breakChanceOnThrow"  0..1 chance to break when thrown
//   "throwSpeedMul" (1), "throwDispersion" (0.75), "minChargeSeconds" (0.35) - hand-throw feel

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
    public static class Projectiles
    {
        // Server side: spawns one projectile entity carrying "ammo". Returns false if it could not be
        // fired (the caller keeps/returns the ammo in that case).
        public static bool Fire(EntityAgent byEntity, ItemStack ammo, string entityCode, float damage, int damageTier,
            float breakChance, double speed, double dispersion, float weight, bool ignoreInvFrames, string sound, ILogger logger)
        {
            IWorldAccessor world = byEntity.World;
            EntityProperties type = entityCode == null ? null : world.GetEntityType(new AssetLocation(entityCode));
            if (type == null)
            {
                if (logger != null) logger.Warning("[molluscweaponry] {0}: projectile entity '{1}' not found.", ammo.Collectible.Code, entityCode);
                return false;
            }

            Entity entity = world.ClassRegistry.CreateEntity(type);
            IProjectile projectile = entity as IProjectile;
            if (projectile == null) return false;

            breakChance = Instability.Clamp01(breakChance);

            projectile.FiredBy = byEntity;
            projectile.Damage = damage;
            projectile.DamageTier = damageTier;
            projectile.ProjectileStack = ammo;
            // Same as vanilla arrows: when the drop roll fails, the projectile is destroyed.
            projectile.DropOnImpactChance = breakChance <= 0f ? 1.1f : 1f - breakChance;
            projectile.DamageStackOnImpact = false;
            projectile.Weight = weight;
            projectile.IgnoreInvFrames = ignoreInvFrames;

            EntityProjectileBase.SpawnProjectile(entity, byEntity, speed, dispersion, 0, 0.3, -0.15, 20);

            IPlayer byPlayer = byEntity is EntityPlayer ? ((EntityPlayer)byEntity).Player : null;
            world.PlaySoundAt(new AssetLocation(sound), byEntity, byPlayer, false, 8);
            return true;
        }
    }

    public static class DaggerThrow
    {
        // Vanilla ItemSpear numbers.
        public const double BaseSpeed = 0.65;
        public const double BaseDispersion = 0.75;
        public const float BaseMinCharge = 0.35f;

        // Big enough that vanilla's moving/sprinting/jumping aim penalties (divided by this stat) vanish.
        public const float MovementImmuneBonus = 1000f;

        public static bool Throw(EntityAgent byEntity, ItemStack dagger, double speedMul, double dispersion, float breakChance, ILogger logger)
        {
            JsonObject attrs = dagger.Collectible.Attributes;
            if (attrs == null)
            {
                if (logger != null) logger.Warning("[molluscweaponry] {0} has no attributes; cannot throw it.", dagger.Collectible.Code);
                return false;
            }
            double speed = BaseSpeed * speedMul * byEntity.Stats.GetBlended("bowDrawingStrength");
            return Projectiles.Fire(byEntity, dagger, attrs["spearEntityCode"].AsString(null),
                attrs["damage"].AsFloat(0), attrs["damageTier"].AsInt(0), breakChance, speed, dispersion,
                0.3f, attrs["ignoreInvFrames"].AsBool(false), "sounds/player/throw", logger);
        }

        // Temporary aim-steadiness bonus. Vanilla's aiming system divides the moving and sprinting
        // accuracy penalties by the "rangedWeaponsAcc" stat.
        public const string AccStat = "rangedWeaponsAcc";
        public const string AccStatCode = "mollusc-bandolier-aim";

        public static void StartAim(EntityAgent byEntity)
        {
            StartAim(byEntity, 0f);
        }

        public static void StartAim(EntityAgent byEntity, float aimAccuracyBonus)
        {
            ClearAimBonus(byEntity);
            if (aimAccuracyBonus > 0f)
            {
                byEntity.Stats.Set(AccStat, AccStatCode, aimAccuracyBonus, false);
            }
            byEntity.Attributes.SetInt("aiming", 1);
            byEntity.Attributes.SetInt("aimingCancel", 0);
            byEntity.StartAnimation("aim");
        }

        public static void ClearAimBonus(EntityAgent byEntity)
        {
            byEntity.Stats.Remove(AccStat, AccStatCode);
        }

        public static void CancelAim(EntityAgent byEntity, EnumItemUseCancelReason cancelReason)
        {
            ClearAimBonus(byEntity);
            byEntity.Attributes.SetInt("aiming", 0);
            byEntity.StopAnimation("aim");
            if (cancelReason != EnumItemUseCancelReason.ReleasedMouse)
            {
                byEntity.Attributes.SetInt("aimingCancel", 1);
            }
        }

        // Returns true when the release should fire. Callers clear the aim bonus themselves afterwards.
        public static bool FinishAim(EntityAgent byEntity, float secondsUsed, float minCharge, ICoreAPI api)
        {
            return FinishAim(byEntity, secondsUsed, minCharge, api, "throw");
        }

        public static bool FinishAim(EntityAgent byEntity, float secondsUsed, float minCharge, ICoreAPI api, string releaseAnimation)
        {
            if (byEntity.Attributes.GetInt("aimingCancel") == 1) { ClearAimBonus(byEntity); return false; }
            byEntity.Attributes.SetInt("aiming", 0);
            byEntity.StopAnimation("aim");
            if (secondsUsed < minCharge) return false;

            if (releaseAnimation != null) byEntity.StartAnimation(releaseAnimation);
            ICoreClientAPI capi = api as ICoreClientAPI;
            if (capi != null) capi.World.AddCameraShake(0.17f);
            return true;
        }
    }

    public class ItemThrowingDagger : Item
    {
        public float BreakChance
        {
            get { return Attributes == null ? 0f : Attributes["breakChanceOnThrow"].AsFloat(0f); }
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
            if (handling == EnumHandHandling.PreventDefault) return;

            bool bandolier = ItemDaggerBag.FindWorn(byEntity) != null;
            DaggerThrow.StartAim(byEntity, bandolier ? DaggerThrow.MovementImmuneBonus : 0f);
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
            ItemSlot bandolierSlot = ItemDaggerBag.FindWorn(byEntity);
            ItemDaggerBag bandolier = bandolierSlot == null ? null : (ItemDaggerBag)bandolierSlot.Itemstack.Collectible;

            float minCharge = bandolier != null ? bandolier.MinCharge
                : (Attributes == null ? DaggerThrow.BaseMinCharge : Attributes["minChargeSeconds"].AsFloat(DaggerThrow.BaseMinCharge));
            bool doThrow = DaggerThrow.FinishAim(byEntity, secondsUsed, minCharge, api);
            DaggerThrow.ClearAimBonus(byEntity);
            if (!doThrow) return;
            if (byEntity.World.Side != EnumAppSide.Server || slot.Empty) return;

            double speedMul = bandolier != null ? bandolier.SpeedMul : (Attributes == null ? 1.0 : Attributes["throwSpeedMul"].AsDouble(1.0));
            double dispersion = bandolier != null ? bandolier.Dispersion
                : (Attributes == null ? DaggerThrow.BaseDispersion : Attributes["throwDispersion"].AsDouble(DaggerThrow.BaseDispersion));

            ItemStack stack = slot.TakeOut(1);
            slot.MarkDirty();

            if (!DaggerThrow.Throw(byEntity, stack, speedMul, dispersion, BreakChance, api.Logger))
            {
                // Could not throw: put it back.
                if (slot.Empty) slot.Itemstack = stack; else byEntity.World.SpawnItemEntity(stack, byEntity.Pos.XYZ);
                slot.MarkDirty();
                return;
            }

            if (!slot.Empty || !(byEntity is EntityPlayer)) return;

            // Hand is empty: draw the next dagger from the worn bandolier, else fall back to the inventory.
            if (bandolier != null && bandolier.DrawInto(bandolierSlot, slot, byEntity, stack.Collectible.Code)) return;
            RefillSlotIfEmpty(slot, byEntity, delegate (ItemStack s) { return s.Collectible is ItemThrowingDagger; });
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            if (Attributes == null) return;

            dsc.AppendLine(Lang.Get("molluscweaponry:dagger-thrown-damage", Attributes["damage"].AsFloat(0)));
            dsc.AppendLine(Lang.Get("molluscweaponry:dagger-breakchance", (int)Math.Round(BreakChance * 100)));
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            return new WorldInteraction[]
            {
                new WorldInteraction() { ActionLangCode = "heldhelp-throw", MouseButton = EnumMouseButton.Right }
            }.Append(base.GetHeldInteractionHelp(inSlot));
        }
    }
}
