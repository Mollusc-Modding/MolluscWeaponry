// Mollusc Weaponry - thrown dagger projectile.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// Vanilla EntityProjectile only rolls DropOnImpactChance when it hits a creature
// (EntityProjectileBase.DamageProjectile). When it hits a block it only wears durability, which
// throwing daggers don't have, so a hand-thrown dagger that missed could never break.
//
// This subclass also rolls the break chance when the dagger lands on a block:
//   - vanilla's block impact runs in IsColliding(), once per landing, server side only; it marks
//     that by setting the protected field beforeCollided = true;
//   - if the dagger already hit a creature (EntityHit), vanilla has rolled already -> no second roll;
//   - at most one block roll per throw.
// Daggers thrown from a bag use DropOnImpactChance 1.1, so they never break either way.

using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;

namespace MolluscWeaponry
{
    public class EntityThrownDagger : EntityProjectile
    {
        private bool blockBreakRolled;

        protected override void IsColliding(EntityPos pos, double impactSpeed)
        {
            bool wasFirstContact = !beforeCollided;
            base.IsColliding(pos, impactSpeed);

            // beforeCollided flips to true only when vanilla actually processed a landing (server side).
            bool landingProcessed = wasFirstContact && beforeCollided;
            if (!landingProcessed || blockBreakRolled || EntityHit || !Alive) return;
            if (World == null || World.Side != EnumAppSide.Server) return;

            blockBreakRolled = true;
            if (World.Rand.NextDouble() >= DropOnImpactChance)
            {
                World.PlaySoundAt(new AssetLocation("sounds/effect/toolbreak"), this, null, false, 16);
                Die();
            }
        }
    }
}
