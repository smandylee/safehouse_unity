using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// Experience (rulebook p192): what an expedition awards, and what XP buys. Every spend returns a new sheet
    /// (validated like any other) or throws and changes nothing. The CHARACTER screen also keeps free editing,
    /// so this is the by-the-book way to grow rather than the only one.
    /// </summary>
    public static class GundogGrowth
    {
        /// <summary>Main objective achieved: getting out alive with the haul.</summary>
        public const int ExtractXp = 2;

        /// <summary>Survived the mission.</summary>
        public const int SurvivedXp = 1;

        public const int AbilityCost = 5;
        public const int ArtCost = 3;

        /// <summary>XP for raising a skill to <paramref name="newLevel"/>: the new level itself.</summary>
        public static int SkillCost(int newLevel) => newLevel;

        /// <summary>What an extraction is worth to a character who walked out standing.</summary>
        public static int ExtractionAward => ExtractXp + SurvivedXp;

        public static GundogSheet Award(GundogSheet sheet, int xp)
        {
            if (xp < 0)
            {
                throw new ValidationException("An XP award cannot be negative.");
            }

            return sheet.With(experience: Math.Min(Gundog.MaxExperience, sheet.Experience + xp));
        }

        /// <summary>One ability +1 (max 10) for 5 XP. 체격 stays inside 근력's band, so raise 체격 first if 근력 would leave it behind.</summary>
        public static GundogSheet RaiseAbility(GundogSheet sheet, string statId)
        {
            RequireClass(sheet);
            Pay(sheet, AbilityCost);
            var current = sheet.Abilities.TryGetValue(statId ?? "", out var value)
                ? value
                : throw new ValidationException("Unknown ability: " + statId);
            if (current >= Gundog.AbilityMax)
            {
                throw new ValidationException($"{Gundog.AbilityName(statId)} is already {Gundog.AbilityMax}.");
            }

            var abilities = sheet.Abilities.ToDictionary(pair => pair.Key, pair => pair.Value);
            abilities[statId] = current + 1;
            var band = Gundog.BuildRange(abilities[Gundog.Strength]);
            if (abilities[Gundog.Build] < band.Min || abilities[Gundog.Build] > band.Max)
            {
                throw new ValidationException(statId == Gundog.Build
                    ? $"Build can be at most Strength + 2 ({band.Max})."
                    : $"Strength {abilities[Gundog.Strength]} needs Build {band.Min}+; raise Build first.");
            }

            return sheet.With(abilities: abilities, experience: sheet.Experience - AbilityCost);
        }

        /// <summary>One skill +1 level, for XP equal to the new level (max 5, or the family's lowest ability).</summary>
        public static GundogSheet RaiseSkill(GundogSheet sheet, string skillId)
        {
            RequireClass(sheet);
            var skill = Gundog.FindSkill(skillId ?? "") ?? throw new ValidationException("Unknown skill: " + skillId);
            var next = sheet.SkillLevels[skill.SkillId] + 1;
            if (next > sheet.SkillLevelCap(skill.SkillId))
            {
                throw new ValidationException($"{skill.Name} is at its cap ({sheet.SkillLevelCap(skill.SkillId)}).");
            }

            Pay(sheet, SkillCost(next));
            var levels = sheet.SkillLevels.ToDictionary(pair => pair.Key, pair => pair.Value);
            levels[skill.SkillId] = next;
            return sheet.With(skillLevels: levels, experience: sheet.Experience - SkillCost(next));
        }

        /// <summary>
        /// Learns one art for 3 XP: main, sub or common, on top of the 3 + 2 from creation. The art is picked and
        /// validated like any other, so a choice art needs its choice.
        /// </summary>
        public static GundogSheet LearnArt(GundogSheet sheet, GundogArtPick pick)
        {
            RequireClass(sheet);
            Pay(sheet, ArtCost);
            return sheet.With(arts: sheet.Arts.Concat(new[] { pick }), extraArts: sheet.ExtraArts + 1,
                experience: sheet.Experience - ArtCost);
        }

        private static void RequireClass(GundogSheet sheet)
        {
            if (!sheet.HasClass)
            {
                throw new ValidationException("Choose a main and sub class before spending XP.");
            }
        }

        private static void Pay(GundogSheet sheet, int cost)
        {
            if (sheet.Experience < cost)
            {
                throw new ValidationException($"Needs {cost} XP; {sheet.Experience} unspent.");
            }
        }
    }

    /// <summary>
    /// The CP frame (rulebook p122-123) laid over the Tarkov-style grids: what a character carries (rig and
    /// backpack contents, plus the weapon, ammo and meds in hand - worn armor, helmet, rig and backpack are
    /// off-frame) is counted in CP, and every <see cref="CpPerStep"/> CP past the 근력 × 체격 frame costs
    /// 〈사격계〉, 〈격투계〉 and 〈운동계〉 10% (the book's simple weight rule). Unity-only.
    /// </summary>
    public static class GundogCarry
    {
        /// <summary>Tarkov grid cells per CP: a 5×2 rifle is 5 CP.</summary>
        public const int CellsPerCp = 2;

        public const int CpPerStep = 5;
        public const int PenaltyPerStep = 10;

        private static readonly string[] InHand = { LoadoutSlots.Primary, LoadoutSlots.Ammo, LoadoutSlots.Meds };

        /// <summary>Frame rows from 근력: 1→1, 2-4→2, 5-6→3, 7-8→4, 9-10→5.</summary>
        public static int Rows(int strength) =>
            strength <= 1 ? 1 : strength <= 4 ? 2 : strength <= 6 ? 3 : strength <= 8 ? 4 : 5;

        /// <summary>Frame columns from 체격: 1-6 as is, 7-8→7, 9-10→8.</summary>
        public static int Columns(int build) => build <= 6 ? Math.Max(1, build) : build <= 8 ? 7 : 8;

        /// <summary>The frame's rows and columns for this sheet; 《캐퍼시티 업》 adds one of each.</summary>
        public static (int Rows, int Columns) Shape(GundogSheet sheet)
        {
            var extra = sheet.Arts.Any(pick => pick.ArtId == CapacityUpArt) ? 1 : 0;
            return (Rows(sheet.Abilities[Gundog.Strength]) + extra, Columns(sheet.Abilities[Gundog.Build]) + extra);
        }

        public const string CapacityUpArt = "common-5";

        /// <summary>CP carried free of any minus: rows × columns.</summary>
        public static int Frame(GundogSheet sheet)
        {
            var shape = Shape(sheet);
            return shape.Rows * shape.Columns;
        }

        /// <summary>The book's limit, two rows and two columns past the frame. Past it the minus keeps growing.</summary>
        public static int Limit(GundogSheet sheet)
        {
            var shape = Shape(sheet);
            return (shape.Rows + 2) * (shape.Columns + 2);
        }

        /// <summary>CP the character is carrying, rounded up.</summary>
        public static int Load(Profile profile, IReadOnlyDictionary<string, ItemDefinition> catalog)
        {
            var cells = profile.Rig.Stash.Concat(profile.Backpack.Stash).Sum(item => Cells(catalog, item.ItemId))
                + profile.Loadout.Items.Where(worn => InHand.Contains(worn.Slot)).Sum(worn => Cells(catalog, worn.ItemId));
            return (cells + CellsPerCp - 1) / CellsPerCp;
        }

        /// <summary>The skill minus for carrying <paramref name="load"/> CP: 10% per 5 CP (or part) past the frame.</summary>
        public static int Penalty(GundogSheet sheet, int load)
        {
            var over = load - Frame(sheet);
            return over <= 0 ? 0 : (over + CpPerStep - 1) / CpPerStep * PenaltyPerStep;
        }

        /// <summary>Zero for a sheet without a class: the Python rules have no CP frame.</summary>
        public static int Penalty(Profile profile, IReadOnlyDictionary<string, ItemDefinition> catalog) =>
            profile.Gundog.HasClass && catalog != null ? Penalty(profile.Gundog, Load(profile, catalog)) : 0;

        private static int Cells(IReadOnlyDictionary<string, ItemDefinition> catalog, string itemId) =>
            catalog.TryGetValue(itemId, out var item) ? item.Width * item.Height : 0;
    }

    public enum AcquisitionStatus
    {
        /// <summary>입수치 10 or less (or a sheet without a class): buy as usual.</summary>
        Free,

        /// <summary>A 〈조달〉 check has opened this offer for good.</summary>
        Secured,

        /// <summary>Needs a 〈조달〉 check before it can be bought.</summary>
        Needed,

        /// <summary>The check failed; try again after the offer restocks.</summary>
        Locked,
    }

    /// <summary>
    /// Acquisition (rulebook p196): an offer's 입수치 comes from its trader loyalty level; 10 or less is bought
    /// freely, 11+ needs a 〈조달〉 check whose achievement reaches the 입수치. Success opens that offer to the
    /// character for good (a supply line); failure locks it until the offer's next restock. Loyalty still
    /// applies on top. Characters without a classed sheet buy as before. Unity-only.
    /// </summary>
    public static class GundogAcquisition
    {
        public const int FreeLimit = 10;
        public const string Skill = "procurement";

        /// <summary>입수치 by loyalty level 1-4 (higher levels reuse the last).</summary>
        public static readonly IReadOnlyList<int> ValueByLoyalty = new[] { 8, 11, 13, 15 };

        /// <summary>
        /// The 〈조달〉 rate for a check: +20% with 《컨피던스》 or 《파운트 오브 널리지》 (they do not stack). Checks
        /// happen between missions, so these arts count as fresh for every one.
        /// </summary>
        public static int Rate(GundogSheet sheet) =>
            sheet.SkillValue(Skill) + (sheet.Arts.Any(pick => pick.ArtId == "commander-5" || pick.ArtId == "operator-6") ? 20 : 0);

        /// <summary>《킬링 익스프레션》: +7 achievement, played only when it turns a short success into enough.</summary>
        public static int AchievementBonus(GundogSheet sheet, DualRoll roll, int needed) =>
            roll.Success && roll.Achievement < needed && roll.Achievement + 7 >= needed
                && sheet.Arts.Any(pick => pick.ArtId == "commander-4")
                ? 7
                : 0;

        public static int Value(Offer offer) =>
            ValueByLoyalty[Math.Min(offer.LoyaltyLevel, ValueByLoyalty.Count) - 1];

        public static AcquisitionStatus Status(Profile profile, TraderDefinition trader, Offer offer, double now)
        {
            if (!profile.Gundog.HasClass || Value(offer) <= FreeLimit)
            {
                return AcquisitionStatus.Free;
            }

            var record = TradingRules.StateOf(profile, trader.TraderId).Acquisitions
                .FirstOrDefault(entry => entry.OfferId == offer.OfferId);
            if (record == null)
            {
                return AcquisitionStatus.Needed;
            }

            if (record.Success)
            {
                return AcquisitionStatus.Secured;
            }

            return record.Window == TradingRules.RestockWindow(offer, now)
                ? AcquisitionStatus.Locked
                : AcquisitionStatus.Needed;
        }

        /// <summary>Why the offer cannot be bought yet, or null.</summary>
        public static string BuyBlock(Profile profile, TraderDefinition trader, Offer offer, double now)
        {
            switch (Status(profile, trader, offer, now))
            {
                case AcquisitionStatus.Needed:
                    return $"Availability {Value(offer)}: needs a Procurement check first.";
                case AcquisitionStatus.Locked:
                    return $"The Procurement check failed. Try again in {TradingRules.FormatCountdown(TradingRules.SecondsUntilRestock(offer, now))}.";
                default:
                    return null;
            }
        }

        /// <summary>
        /// Rolls 〈조달〉 for the offer and records the result with the trader. Throws, changing nothing, if the
        /// offer needs no check or is locked.
        /// </summary>
        public static (Profile Profile, DualRoll Roll, bool Secured) Attempt(Profile profile, TraderDefinition trader,
            string offerId, double now, PythonRandom random)
        {
            var offer = trader.GetOffer(offerId);
            var status = Status(profile, trader, offer, now);
            if (status != AcquisitionStatus.Needed)
            {
                throw new ValidationException(status == AcquisitionStatus.Locked
                    ? BuyBlock(profile, trader, offer, now)
                    : "This offer needs no Procurement check.");
            }

            var sheet = profile.Gundog;
            var roll = DualRoll.Roll(Rate(sheet), sheet.SkillLevels[Skill], random);
            var secured = roll.Success && roll.Achievement + AchievementBonus(sheet, roll, Value(offer)) >= Value(offer);
            var state = TradingRules.StateOf(profile, trader.TraderId);
            var records = state.Acquisitions.Where(entry => entry.OfferId != offer.OfferId).ToList();
            records.Add(new OfferAcquisition(offer.OfferId, TradingRules.RestockWindow(offer, now), secured));
            var updated = new TraderState(state.TraderId, state.Spent, state.Standing, state.Purchases, records);
            return (TradingRules.WithState(profile, updated), roll, secured);
        }
    }
}
