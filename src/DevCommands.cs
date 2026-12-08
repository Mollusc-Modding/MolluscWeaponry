// Mollusc Weaponry - developer commands.
// Compiled by the game at load time (source-code mod), so this sticks to C# 5 syntax.
//
// /weapon me   Places chests in front of you holding one copper (wooden handle) copy of every
//              weapon in the mod, plus the blowgun and a dart. Needs the "gamemode" privilege.

using System.Collections.Generic;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace MolluscWeaponry
{
    public class MolluscWeaponryDevCommands : ModSystem
    {
        private const string Domain = "molluscweaponry";
        private const string ChestCode = "game:chest-";
        private const int ChestSlots = 16;

        private ICoreServerAPI sapi;

        public override bool ShouldLoad(EnumAppSide forSide)
        {
            return forSide == EnumAppSide.Server;
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            api.ChatCommands.Create("weapon")
                .WithDescription("Spawns chests holding one copper copy of every Mollusc Weaponry weapon.")
                .RequiresPrivilege(Privilege.gamemode)
                .RequiresPlayer()
                .WithArgs(api.ChatCommands.Parsers.OptionalWord("target"))
                .HandleWith(OnWeaponCommand);
        }

        private TextCommandResult OnWeaponCommand(TextCommandCallingArgs args)
        {
            string target = args[0] as string;
            if (target != null && target.ToLowerInvariant() != "me")
            {
                return TextCommandResult.Error("Usage: /weapon me");
            }

            IPlayer player = args.Caller.Player;
            List<ItemStack> stacks = CollectWeapons();
            if (stacks.Count == 0) return TextCommandResult.Error("No Mollusc Weaponry weapons found.");

            // Chests go in a row starting one block in front of the player, facing back at them.
            BlockFacing look = LookFacing(player.Entity.Pos);
            BlockFacing row = look.GetCW();
            Block chest = sapi.World.GetBlock(new AssetLocation(ChestCode + look.Opposite.Code));
            if (chest == null) return TextCommandResult.Error("Could not find the vanilla chest block.");

            int chestCount = (stacks.Count + ChestSlots - 1) / ChestSlots;
            BlockPos start = player.Entity.Pos.AsBlockPos.AddCopy(look);
            IBlockAccessor ba = sapi.World.BlockAccessor;

            List<BlockPos> positions = new List<BlockPos>();
            for (int i = 0; i < chestCount; i++)
            {
                BlockPos pos = start.AddCopy(row.Normali.X * i, 0, row.Normali.Z * i);
                if (ba.GetBlock(pos).Replaceable < 6000)
                {
                    return TextCommandResult.Error("Not enough free space in front of you for " + chestCount + " chest(s).");
                }
                positions.Add(pos);
            }

            int next = 0;
            foreach (BlockPos pos in positions)
            {
                ba.SetBlock(chest.BlockId, pos);
                IBlockEntityContainer container = ba.GetBlockEntity(pos) as IBlockEntityContainer;
                if (container == null) return TextCommandResult.Error("Chest placed but has no inventory.");

                IInventory inv = container.Inventory;
                for (int slot = 0; slot < inv.Count && next < stacks.Count; slot++)
                {
                    inv[slot].Itemstack = stacks[next++];
                    inv[slot].MarkDirty();
                }
                ba.MarkBlockEntityDirty(pos);
            }

            return TextCommandResult.Success("Spawned " + stacks.Count + " weapons in " + chestCount + " chest(s).");
        }

        // Items with no variants that still belong in the chest.
        private static readonly string[] PlainWeapons = { "blowgun", "dart" };

        // One copper, wooden-handled copy of each weapon, picked by item code:
        //   <weapon>-copper-wood   (swords, axes, polearms)
        //   <weapon>-copper        (throwing dagger)
        // Anything else (tin bronze, iron, steel, damascus, ferrouranium, reinforced handles,
        // weapon heads, bandoliers) is left out. Every pick is written to the server log.
        private List<ItemStack> CollectWeapons()
        {
            List<ItemStack> stacks = new List<ItemStack>();
            HashSet<string> seen = new HashSet<string>();
            foreach (Item item in sapi.World.Items)
            {
                if (item == null || item.Code == null || item.Code.Domain != Domain) continue;
                string path = item.Code.Path;
                if (!IsCopperWeapon(path) || !seen.Add(path)) continue;

                stacks.Add(new ItemStack(item, 1));
                sapi.Logger.Notification("[molluscweaponry] /weapon picked " + item.Code);
            }
            return stacks;
        }

        private static bool IsCopperWeapon(string path)
        {
            if (System.Array.IndexOf(PlainWeapons, path) >= 0) return true;

            string[] parts = path.Split('-');
            if (parts[0] == "weaponhead" || parts[0] == "bandolier") return false;
            if (parts.Length == 2) return parts[1] == "copper";
            if (parts.Length == 3) return parts[1] == "copper" && parts[2] == "wood";
            return false;
        }

        private static BlockFacing LookFacing(EntityPos pos)
        {
            Vec3f view = pos.GetViewVector();
            if (System.Math.Abs(view.X) > System.Math.Abs(view.Z))
            {
                return view.X > 0 ? BlockFacing.EAST : BlockFacing.WEST;
            }
            return view.Z > 0 ? BlockFacing.SOUTH : BlockFacing.NORTH;
        }
    }
}
