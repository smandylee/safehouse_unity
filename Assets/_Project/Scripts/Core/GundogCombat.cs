using System;
using System.Collections.Generic;

namespace Safehouse.Core
{
    /// <summary>
    /// How strongly a Gundog sheet shifts an expedition fight - the tunables from gundog_combat.json (Unity-only;
    /// the Python build's fights never read a sheet). Every effect is a percent around 100, and a blank sheet (no
    /// class, every ability at <see cref="Gundog.AbilityDefault"/>) comes out at exactly 100 for all of them, so a
    /// character without a sheet fights precisely as the Python rules do.
    /// </summary>
    public sealed class GundogCombatNumbers
    {
        public GundogCombatNumbers(int skillPointsPerFirepowerPercent, int firepowerPercentPerAbilityPoint,
            int damageTakenPercentPerBuildPoint, int skillPointsPerHealPercent, int minPercent, int maxPercent)
        {
            SkillPointsPerFirepowerPercent = Validate.Integer(skillPointsPerFirepowerPercent,
                "skill_points_per_firepower_percent", 1, 100);
            FirepowerPercentPerAbilityPoint = Validate.Integer(firepowerPercentPerAbilityPoint,
                "firepower_percent_per_ability_point", 0, 20);
            DamageTakenPercentPerBuildPoint = Validate.Integer(damageTakenPercentPerBuildPoint,
                "damage_taken_percent_per_build_point", 0, 20);
            SkillPointsPerHealPercent = Validate.Integer(skillPointsPerHealPercent,
                "skill_points_per_heal_percent", 1, 100);
            MinPercent = Validate.Integer(minPercent, "min_percent", 1, CombatRules.Percent);
            MaxPercent = Validate.Integer(maxPercent, "max_percent", CombatRules.Percent, 1000);
        }

        /// <summary>Class skill points (main + sub modifier) per +1% firepower.</summary>
        public int SkillPointsPerFirepowerPercent { get; }

        /// <summary>Firepower % per ability point away from the default (finesse armed, muscle unarmed).</summary>
        public int FirepowerPercentPerAbilityPoint { get; }

        /// <summary>Damage-taken % removed per build point above the default (added per point below).</summary>
        public int DamageTakenPercentPerBuildPoint { get; }

        /// <summary>Technique skill points per +1% healing from carried meds.</summary>
        public int SkillPointsPerHealPercent { get; }

        public int MinPercent { get; }
        public int MaxPercent { get; }
    }

    /// <summary>Turns a <see cref="GundogSheet"/> into the percents a <see cref="Fighter"/> carries.</summary>
    public static class GundogCombatRules
    {
        /// <summary>
        /// Own firepower: shooting skill and finesse with a gun, melee skill and muscle bare-handed.
        /// </summary>
        public static int FirepowerPercent(GundogSheet sheet, bool armed, GundogCombatNumbers numbers)
        {
            var skills = sheet.SkillModifiers();
            var skill = skills[armed ? "shooting" : "melee"];
            var ability = sheet.Abilities[armed ? "finesse" : "muscle"] - Gundog.AbilityDefault;
            return Clamp(CombatRules.Percent + skill / numbers.SkillPointsPerFirepowerPercent
                + ability * numbers.FirepowerPercentPerAbilityPoint, numbers);
        }

        /// <summary>Damage taken: a heavier build shrugs more of it off.</summary>
        public static int DamageTakenPercent(GundogSheet sheet, GundogCombatNumbers numbers)
        {
            var build = sheet.Abilities["build"] - Gundog.AbilityDefault;
            return Clamp(CombatRules.Percent - build * numbers.DamageTakenPercentPerBuildPoint, numbers);
        }

        /// <summary>How much carried meds heal: technique skill (the medic and mechanic classes' strength).</summary>
        public static int HealPercent(GundogSheet sheet, GundogCombatNumbers numbers)
        {
            var skill = sheet.SkillModifiers()["technique"];
            return Clamp(CombatRules.Percent + skill / numbers.SkillPointsPerHealPercent, numbers);
        }

        /// <summary>One short line per effect that is not 100%, for the CHARACTER screen. Empty for a blank sheet.</summary>
        public static IReadOnlyList<string> Describe(GundogSheet sheet, GundogCombatNumbers numbers)
        {
            var lines = new List<string>();
            Add(lines, "Firepower (armed)", FirepowerPercent(sheet, true, numbers));
            Add(lines, "Firepower (unarmed)", FirepowerPercent(sheet, false, numbers));
            Add(lines, "Damage taken", DamageTakenPercent(sheet, numbers));
            Add(lines, "Meds healing", HealPercent(sheet, numbers));
            return lines;
        }

        private static void Add(List<string> lines, string label, int percent)
        {
            if (percent != CombatRules.Percent)
            {
                var change = percent - CombatRules.Percent;
                lines.Add($"{label} {(change > 0 ? "+" : "")}{change}%");
            }
        }

        private static int Clamp(int percent, GundogCombatNumbers numbers) =>
            Math.Max(numbers.MinPercent, Math.Min(numbers.MaxPercent, percent));
    }
}
