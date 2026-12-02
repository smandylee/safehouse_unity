using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;

namespace Safehouse.UI
{
    /// <summary>The character a new player starts with: modest gear that works, to be named and given a class.</summary>
    public static class StarterCharacter
    {
        public const string Name = "Recruit";

        public static readonly IReadOnlyList<(string Slot, string ItemId)> Worn = new[]
        {
            (LoadoutSlots.Primary, "adar-2-15-556x45-carbine"),
            (LoadoutSlots.Ammo, "556x45mm-fmj"),
            (LoadoutSlots.Helmet, "kolpak-1s-riot-helmet"),
            (LoadoutSlots.Armor, "paca-soft-armor"),
            (LoadoutSlots.Rig, "scav-vest"),
            (LoadoutSlots.Backpack, "duffle-bag"),
            (LoadoutSlots.Meds, "ai-2-medkit"),
        };

        public static readonly IReadOnlyList<string> Rig = new[] { "556x45mm-fmj", "556x45mm-fmj", "ai-2-medkit" };

        public static readonly IReadOnlyList<string> Stash = new[]
        {
            "556x45mm-fmj", "556x45mm-fmj", "556x45mm-fmj", "salewa-first-aid-kit", "ai-2-medkit", "army-bandage", "army-bandage",
            "propane-tank-5l",
        };

        public static Profile Build(IReadOnlyDictionary<string, ItemDefinition> catalog)
        {
            return Equip(Profile.CreateNew(Guid.NewGuid().ToString("N"), Name), catalog);
        }

        /// <summary>Gives a character the gear an account's first one starts with.</summary>
        public static Profile Equip(Profile profile, IReadOnlyDictionary<string, ItemDefinition> catalog)
        {
            string NewId() => Guid.NewGuid().ToString("N");
            StashGrid Fill(StashGrid grid, IEnumerable<string> items) =>
                items.Aggregate(grid, (current, itemId) => InventoryRules.AddItems(current, catalog, itemId, 1));

            return profile.With(stash: Fill(profile.Stash, Stash), rig: Fill(profile.Rig, Rig),
                loadout: new Loadout(Worn.Select(entry => EquippedItem.Create(entry.Slot, NewId(), entry.ItemId))));
        }
    }
}
