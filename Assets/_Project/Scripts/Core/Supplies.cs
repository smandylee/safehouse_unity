using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>What one member has used up on a trip: rounds fired, health restored with meds, conditions treated.</summary>
    public sealed class SupplyUse
    {
        public SupplyUse(int rounds, int heal, int treated)
        {
            Rounds = Validate.Integer(rounds, "Rounds fired", 0, 1_000_000);
            Heal = Validate.Integer(heal, "Health restored", 0, 1_000_000);
            Treated = Validate.Integer(treated, "Conditions treated", 0, 1_000_000);
        }

        public int Rounds { get; }
        public int Heal { get; }
        public int Treated { get; }
    }

    /// <summary>A fighter's countable supplies in a fight. A fighter without one (Python rules, tests) never runs out.</summary>
    public sealed class FighterSupplies
    {
        public FighterSupplies(int capacity, int perAction, int left, int treatmentsLeft, int fired = 0, int treated = 0)
        {
            Capacity = Math.Max(1, capacity);
            PerAction = Math.Max(1, perAction);
            Left = Math.Max(0, left);
            TreatmentsLeft = Math.Max(0, treatmentsLeft);
            Fired = fired;
            Treated = treated;
        }

        public int Capacity { get; }

        /// <summary>Rounds one attack action fires when the magazine has them.</summary>
        public int PerAction { get; }

        public int Left { get; }
        public int TreatmentsLeft { get; }
        public int Fired { get; }
        public int Treated { get; }

        public FighterSupplies Fire(int rounds)
        {
            var spent = Math.Min(Left, rounds);
            return new FighterSupplies(Capacity, PerAction, Left - spent, TreatmentsLeft, Fired + spent, Treated);
        }

        public FighterSupplies Treat(int conditions)
        {
            var used = Math.Min(TreatmentsLeft, conditions);
            return new FighterSupplies(Capacity, PerAction, Left, TreatmentsLeft - used, Fired, Treated + used);
        }
    }

    /// <summary>A kind of medicine a token brought to a table: charges left and used, and what it does.</summary>
    public sealed class TokenMed
    {
        public TokenMed(string itemId, int left, int used, int perItem, bool kit, int stops)
        {
            ItemId = Validate.Identifier(itemId, "item_id");
            Left = Validate.Integer(left, "Charges left", 0, 100000);
            Used = Validate.Integer(used, "Charges used", 0, 100000);
            PerItem = Validate.Integer(perItem, "Charges per item", 1, 1000);
            Kit = kit;
            Stops = Validate.Integer(stops, "Bleeding it stops", 0, 2);
        }

        public string ItemId { get; }
        public int Left { get; }
        public int Used { get; }
        public int PerItem { get; }

        /// <summary>A first-aid kit: what a Medicine check needs. Otherwise it only stops bleeding, without a check.</summary>
        public bool Kit { get; }

        /// <summary>Dice of bleeding it takes off without a check: 1 light, 2 heavy.</summary>
        public int Stops { get; }

        public TokenMed Use() => new TokenMed(ItemId, Left - 1, Used + 1, PerItem, Kit, Stops);
    }

    /// <summary>
    /// Ammunition and medicine as things that run out. The game's items have no counts, so (our rule, not the
    /// book's) one ammo item is one magazine and a med item is a fixed amount of medicine. When a trip or session ends,
    /// every magazine and med emptied is taken away, and what is gone from the next one is remembered
    /// (<see cref="Profile.Opened"/>).
    /// </summary>
    public static class Supplies
    {
        private static readonly Dictionary<string, (int Capacity, int PerAction)> Magazines =
            new Dictionary<string, (int, int)>
            {
                ["pistol"] = (15, 3), ["smg"] = (30, 15), ["assault-rifle"] = (30, 9), ["carbine"] = (30, 9),
                ["shotgun"] = (6, 2), ["marksman"] = (20, 3), ["bolt-action"] = (5, 1), ["machine-gun"] = (100, 15),
                ["special"] = (1, 1),
            };

        /// <summary>Rounds in a magazine, and fired by one full attack action (the book's shots per round by fire mode).</summary>
        public static (int Capacity, int PerAction) Magazine(string weaponClass) =>
            Magazines.TryGetValue(weaponClass ?? "", out var found) ? found : (30, 9);

        private static WeaponStats Weapon(Profile profile, GearData gear) =>
            gear.Weapons.TryGetValue(profile.Loadout.Get(LoadoutSlots.Primary)?.ItemId ?? "", out var weapon) ? weapon : null;

        private static IEnumerable<string> Carried(Profile profile) =>
            profile.Rig.Stash.Concat(profile.Backpack.Stash).Select(item => item.ItemId);

        private static bool Fits(GearData gear, string itemId, string caliber) =>
            gear.Ammo.TryGetValue(itemId ?? "", out var ammo) && ammo.Caliber == caliber;

        /// <summary>Magazines carried for the weapon in hand: the ammo slot, and ammo of its caliber in rig and backpack.</summary>
        public static int MagazineCount(Profile profile, GearData gear)
        {
            var weapon = Weapon(profile, gear);
            return weapon == null ? 0
                : Carried(profile).Concat(new[] { profile.Loadout.Get(LoadoutSlots.Ammo)?.ItemId })
                    .Count(itemId => Fits(gear, itemId, weapon.Caliber));
        }

        public static int Rounds(Profile profile, GearData gear)
        {
            var weapon = Weapon(profile, gear);
            return weapon == null ? 0 : Math.Max(0, MagazineCount(profile, gear) * Magazine(weapon.WeaponClass).Capacity
                - Opened(profile, "rounds:" + weapon.Caliber));
        }

        private static int Opened(Profile profile, string key) => profile.Opened.TryGetValue(key, out var gone) ? gone : 0;

        /// <summary>What one item of a medicine holds: health it restores, or its uses if it restores none.</summary>
        private static int Amount(MedStats med) => Math.Max(1, med.Uses) * Math.Max(1, med.Heal);

        /// <summary>What is left of the worn medicine, its spares included, before this trip's use.</summary>
        public static int MedAmount(Profile profile, MedStats med) =>
            Math.Max(0, Amount(med) * MedCount(profile) - Opened(profile, "med:" + med.ItemId));

        /// <summary>How many of the worn medicine: the one in the slot and its like in rig and backpack.</summary>
        public static int MedCount(Profile profile)
        {
            var worn = profile.Loadout.Get(LoadoutSlots.Meds)?.ItemId;
            return worn == null ? 0 : 1 + Carried(profile).Count(itemId => itemId == worn);
        }

        /// <summary>Session charges of a medicine: a kit treats once per 100 health it restores, anything else per use.</summary>
        public static int Charges(MedStats med) => Math.Max(1, med.Uses) * Math.Max(1, med.Heal / 100);

        /// <summary>Everything a character brings to a table that helps there: the slot, the rig and the backpack.</summary>
        public static List<TokenMed> Meds(Profile profile, GearData gear) =>
            Carried(profile).Concat(new[] { profile.Loadout.Get(LoadoutSlots.Meds)?.ItemId })
                .Where(itemId => itemId != null && gear.Meds.ContainsKey(itemId))
                .GroupBy(itemId => itemId).Select(group => (Med: gear.Meds[group.Key], Count: group.Count()))
                .Where(entry => entry.Med.Heal > 0 || entry.Med.StopsLightBleed || entry.Med.StopsHeavyBleed)
                .OrderBy(entry => entry.Med.ItemId, StringComparer.Ordinal)
                .Select(entry => new TokenMed(entry.Med.ItemId, Math.Max(0, Amount(entry.Med) * entry.Count
                        - Opened(profile, "med:" + entry.Med.ItemId)) * Charges(entry.Med) / Amount(entry.Med), 0, Charges(entry.Med),
                    entry.Med.Heal > 0, entry.Med.StopsHeavyBleed ? 2 : entry.Med.StopsLightBleed ? 1 : 0)).ToList();

        /// <summary>The supplies a character takes into a fight on a trip that has used this much already.</summary>
        public static FighterSupplies ForFighter(Profile profile, GearData gear, SupplyUse used)
        {
            var magazine = Magazine(Weapon(profile, gear)?.WeaponClass);
            gear.Meds.TryGetValue(profile.Loadout.Get(LoadoutSlots.Meds)?.ItemId ?? "", out var med);
            return new FighterSupplies(magazine.Capacity, magazine.PerAction, Rounds(profile, gear) - used.Rounds,
                med == null ? 0 : med.Heal > 0 ? int.MaxValue : MedAmount(profile, med) - used.Treated);
        }

        /// <summary>Takes what a trip used up away.</summary>
        public static Profile Consume(Profile profile, GearData gear, SupplyUse used)
        {
            profile = TakeRounds(profile, gear, used.Rounds);
            var worn = profile.Loadout.Get(LoadoutSlots.Meds)?.ItemId;
            return worn != null && gear.Meds.TryGetValue(worn, out var med)
                ? TakeMeds(profile, med, med.Heal > 0 ? used.Heal : used.Treated)
                : profile;
        }

        /// <summary>Takes what a session used up away.</summary>
        public static Profile Consume(Profile profile, GearData gear, int fired, IEnumerable<TokenMed> meds)
        {
            profile = TakeRounds(profile, gear, fired);
            foreach (var used in meds)
            {
                if (gear.Meds.TryGetValue(used.ItemId, out var med))
                {
                    profile = TakeMeds(profile, med, used.Used * (Amount(med) / Charges(med)));
                }
            }

            return profile;
        }

        private static Profile TakeRounds(Profile profile, GearData gear, int fired)
        {
            var weapon = Weapon(profile, gear);
            return weapon == null ? profile : TakeUsed(profile, "rounds:" + weapon.Caliber, LoadoutSlots.Ammo,
                itemId => Fits(gear, itemId, weapon.Caliber), fired, Magazine(weapon.WeaponClass).Capacity);
        }

        private static Profile TakeMeds(Profile profile, MedStats med, int amount) =>
            TakeUsed(profile, "med:" + med.ItemId, LoadoutSlots.Meds, itemId => itemId == med.ItemId, amount, Amount(med));

        private static Profile TakeUsed(Profile profile, string key, string slot, Func<string, bool> fits, int used, int perItem)
        {
            if (used <= 0)
            {
                return profile;
            }

            var have = Carried(profile).Concat(new[] { profile.Loadout.Get(slot)?.ItemId }).Count(fits);
            var gone = Opened(profile, key) + used;
            var empty = Math.Min(have, gone / perItem);
            var opened = profile.Opened.ToDictionary(pair => pair.Key, pair => pair.Value);
            opened[key] = empty < have ? gone % perItem : 0;
            return Take(profile, slot, fits, empty).With(opened: opened);
        }

        /// <summary>Removes up to that many items: the spares first, so that what is worn stays worn while it can.</summary>
        private static Profile Take(Profile profile, string slot, Func<string, bool> fits, int count)
        {
            StashGrid From(StashGrid grid)
            {
                var gone = new HashSet<string>(grid.Stash.Where(item => fits(item.ItemId)).Take(count).Select(item => item.InstanceId));
                count -= gone.Count;
                return gone.Count == 0 ? grid : grid.With(grid.Stash.Where(item => !gone.Contains(item.InstanceId)));
            }

            if (count <= 0)
            {
                return profile;
            }

            var backpack = From(profile.Backpack);
            var rig = From(profile.Rig);
            var worn = profile.Loadout.Get(slot);
            var loadout = count > 0 && worn != null && fits(worn.ItemId)
                ? new Loadout(profile.Loadout.Items.Where(item => item != worn))
                : profile.Loadout;
            return profile.With(rig: rig, backpack: backpack, loadout: loadout);
        }
    }
}
