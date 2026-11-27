// Mollusc Weaponry - quenching tweaks.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// 1) "MolluscQuenchTuning" - goes next to "Quenchable" on a weapon head:
//   { "name": "MolluscQuenchTuning", "properties": {
//       "breakChancePerQuench": 0.025,     // vanilla 0.05  - shatter chance added per quench
//
//       // Instability (all optional; instability is off unless instabilityChance > 0)
//       // chance on quench k = instabilityChance * instabilityGrowth^(k-1)
//       //                    + instabilityChancePerStack * unstableStacks        (capped at 100%)
//       "instabilityChance": 0.04,          // chance to become (more) unstable on the 1st quench
//       "instabilityGrowth": 1.45,          // multiplier per earlier quench (1 = flat, >1 = exponential)
//       "instabilityChancePerStack": 0.10,  // + this for every unstable stack already on the head
//       "shatterChancePerStack": 0.025,     // extra shatter chance added per quench, per unstable stack
//       "durabilityPenaltyPerStack": 0.10   // max durability lost per unstable stack (on the finished weapon)
//   } }
//
// 2) "MolluscUnstable" - goes on the finished weapons. Copies the head's unstable stacks
//    when the weapon is crafted and applies the durability penalty.

using System;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace MolluscWeaponry
{
    public class MolluscWeaponryModSystem : ModSystem
    {
        public override void Start(ICoreAPI api)
        {
            base.Start(api);
            api.RegisterCollectibleBehaviorClass("MolluscQuenchTuning", typeof(CollectibleBehaviorQuenchTuning));
            api.RegisterCollectibleBehaviorClass("MolluscUnstable", typeof(CollectibleBehaviorUnstable));
            api.RegisterItemClass("MolluscDaggerBag", typeof(ItemDaggerBag));
            api.RegisterItemClass("MolluscThrowingDagger", typeof(ItemThrowingDagger));
            api.RegisterItemClass("MolluscBlowgun", typeof(ItemBlowgun));
            api.RegisterEntity("MolluscThrownDagger", typeof(EntityThrownDagger));
        }
    }

    public static class Instability
    {
        public const string StacksAttr = "molluscUnstable";
        public const string PenaltyAttr = "molluscUnstablePenalty";
        public const string SeenQuenchAttr = "molluscQuenchSeen";
        public const string QuenchIterationAttr = "quenchIteration"; // written by vanilla CollectibleBehaviorQuenchable

        public static int GetStacks(ItemStack stack)
        {
            return stack == null ? 0 : stack.Attributes.GetInt(StacksAttr, 0);
        }

        public static float Clamp01(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        public static float DurabilityMultiplier(int stacks, float penaltyPerStack)
        {
            // Never drop below 10% of the base durability.
            return Math.Max(0.1f, 1f - stacks * penaltyPerStack);
        }
    }

    public class CollectibleBehaviorQuenchTuning : CollectibleBehavior
    {
        private CollectibleBehaviorQuenchable quenchable;

        private float instabilityChance;
        private float instabilityGrowth;
        private float instabilityChancePerStack;
        private float shatterChancePerStack;
        private float durabilityPenaltyPerStack;

        private JsonObject props;

        public CollectibleBehaviorQuenchTuning(CollectibleObject collObj) : base(collObj)
        {
        }

        public override void Initialize(JsonObject properties)
        {
            base.Initialize(properties);
            props = properties;

            instabilityChance = Instability.Clamp01(properties["instabilityChance"].AsFloat(0f));
            instabilityGrowth = Math.Max(0f, properties["instabilityGrowth"].AsFloat(1f));
            instabilityChancePerStack = Instability.Clamp01(properties["instabilityChancePerStack"].AsFloat(0f));
            shatterChancePerStack = Instability.Clamp01(properties["shatterChancePerStack"].AsFloat(0f));
            durabilityPenaltyPerStack = Instability.Clamp01(properties["durabilityPenaltyPerStack"].AsFloat(0.1f));
        }

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);

            foreach (CollectibleBehavior behavior in collObj.CollectibleBehaviors)
            {
                quenchable = behavior as CollectibleBehaviorQuenchable;
                if (quenchable != null) break;
            }

            if (quenchable == null)
            {
                api.Logger.Warning("[molluscweaponry] {0} has MolluscQuenchTuning but no Quenchable behavior; ignoring.", collObj.Code);
                return;
            }

            if (props == null) return;

            if (props["breakChancePerQuench"].Exists)
            {
                quenchable.BreakChancePerQuench = Instability.Clamp01(props["breakChancePerQuench"].AsFloat(quenchable.BreakChancePerQuench));
            }
        }

        private bool InstabilityEnabled
        {
            get { return quenchable != null && instabilityChance > 0f; }
        }

        // Chance to gain a stack on the quench that is about to happen (or that just happened, quenchNumber 1-based).
        public float ChanceForQuench(int quenchNumber, int stacks)
        {
            int earlier = Math.Max(0, quenchNumber - 1);
            double chance = instabilityChance * Math.Pow(instabilityGrowth, earlier)
                + instabilityChancePerStack * stacks;
            return Instability.Clamp01((float)Math.Min(1.0, chance));
        }

        // Vanilla finishes a quench inside its own SetTemperature / AfterGetTemperature (which run before ours,
        // since this behavior is listed after Quenchable). We spot a finished quench by the quench counter going up.
        public override void SetTemperature(IWorldAccessor world, ItemStack itemstack, float temperature, bool delayCooldown, ref EnumHandling handling)
        {
            CheckForNewQuenches(world, itemstack);
        }

        public override void AfterGetTemperature(IWorldAccessor world, ItemStack itemstack, float temperature, ref EnumHandling handling)
        {
            CheckForNewQuenches(world, itemstack);
        }

        private void CheckForNewQuenches(IWorldAccessor world, ItemStack itemstack)
        {
            if (!InstabilityEnabled || world == null || itemstack == null) return;
            if (world.Side != EnumAppSide.Server) return;

            ITreeAttribute attrs = itemstack.Attributes;
            int quenches = attrs.GetInt(Instability.QuenchIterationAttr, 0);

            if (!attrs.HasAttribute(Instability.SeenQuenchAttr))
            {
                // First time we see this head: anything already done before this mod tracked it is not re-rolled.
                attrs.SetInt(Instability.SeenQuenchAttr, quenches);
                return;
            }

            int seen = attrs.GetInt(Instability.SeenQuenchAttr, 0);
            if (quenches <= seen) return;

            int stacks = attrs.GetInt(Instability.StacksAttr, 0);
            for (int quenchNumber = seen + 1; quenchNumber <= quenches; quenchNumber++)
            {
                if (world.Rand.NextDouble() < ChanceForQuench(quenchNumber, stacks))
                {
                    stacks++;
                }

                // Every unstable stack makes the next quench riskier.
                if (stacks > 0 && shatterChancePerStack > 0f)
                {
                    float shatter = quenchable.GetShatterChance(world, itemstack);
                    quenchable.SetShatterChance(world, itemstack, Instability.Clamp01(shatter + stacks * shatterChancePerStack));
                }
            }

            attrs.SetInt(Instability.SeenQuenchAttr, quenches);
            if (stacks > 0)
            {
                attrs.SetInt(Instability.StacksAttr, stacks);
                attrs.SetFloat(Instability.PenaltyAttr, durabilityPenaltyPerStack);
            }
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            if (!InstabilityEnabled || inSlot == null || inSlot.Itemstack == null) return;

            ItemStack stack = inSlot.Itemstack;
            int stacks = Instability.GetStacks(stack);
            int quenches = stack.Attributes.GetInt(Instability.QuenchIterationAttr, 0);

            if (stacks > 0)
            {
                dsc.AppendLine(Lang.Get("molluscweaponry:unstable-info",
                    stacks,
                    (int)Math.Round(stacks * durabilityPenaltyPerStack * 100),
                    (int)Math.Round(stacks * shatterChancePerStack * 100 * 10) / 10f));
            }
            dsc.AppendLine(Lang.Get("molluscweaponry:unstable-next-chance",
                (int)Math.Round(ChanceForQuench(quenches + 1, stacks) * 100)));
        }
    }

    public class CollectibleBehaviorUnstable : CollectibleBehavior
    {
        public CollectibleBehaviorUnstable(CollectibleObject collObj) : base(collObj)
        {
        }

        public override void OnCreatedByCrafting(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe, ref EnumHandling bhHandling)
        {
            if (outputSlot == null || outputSlot.Itemstack == null || allInputSlots == null) return;

            foreach (ItemSlot slot in allInputSlots)
            {
                if (slot == null || slot.Itemstack == null) continue;
                int stacks = Instability.GetStacks(slot.Itemstack);
                if (stacks <= 0) continue;

                ITreeAttribute outAttrs = outputSlot.Itemstack.Attributes;
                outAttrs.SetInt(Instability.StacksAttr, stacks);
                outAttrs.SetFloat(Instability.PenaltyAttr, slot.Itemstack.Attributes.GetFloat(Instability.PenaltyAttr, 0.1f));
                return;
            }
        }

        // The game only keeps a behavior's durability result when handling is set to Handled
        // (PassThrough results are discarded), so this must set it - same as vanilla's Buffable.
        public override int GetMaxDurability(ItemStack itemstack, int durability, ref EnumHandling bhHandling)
        {
            int stacks = Instability.GetStacks(itemstack);
            if (stacks <= 0) return durability;

            float penalty = itemstack.Attributes.GetFloat(Instability.PenaltyAttr, 0.1f);
            bhHandling = EnumHandling.Handled;
            return Math.Max(1, (int)(durability * Instability.DurabilityMultiplier(stacks, penalty)));
        }

        // Remaining durability must never exceed the reduced maximum (e.g. a "durability" value stored before the penalty).
        public override int GetRemainingDurability(ItemStack itemstack, int durability, ref EnumHandling bhHandling)
        {
            if (Instability.GetStacks(itemstack) <= 0) return durability;

            int max = itemstack.Collectible.GetMaxDurability(itemstack);
            if (durability <= max) return durability;

            bhHandling = EnumHandling.Handled;
            return max;
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
            if (inSlot == null || inSlot.Itemstack == null) return;

            int stacks = Instability.GetStacks(inSlot.Itemstack);
            if (stacks <= 0) return;

            float penalty = inSlot.Itemstack.Attributes.GetFloat(Instability.PenaltyAttr, 0.1f);
            int lost = (int)Math.Round((1f - Instability.DurabilityMultiplier(stacks, penalty)) * 100);
            dsc.AppendLine(Lang.Get("molluscweaponry:unstable-weapon-info", stacks, lost));
        }
    }
}
