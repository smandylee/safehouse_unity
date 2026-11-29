using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    // ---- dice ----

    /// <summary>A damage expression like "2D6+3": a number of six-sided dice plus a flat amount.</summary>
    public sealed class GundogDice
    {
        public static readonly GundogDice None = new GundogDice(0, 0);

        public GundogDice(int count, int plus)
        {
            Count = Validate.Integer(count, "dice count", 0, 20);
            Plus = plus;
        }

        public int Count { get; }
        public int Plus { get; }

        public static GundogDice Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return None;
            }

            var value = text.Trim().ToUpperInvariant();
            var d = value.IndexOf("D6", StringComparison.Ordinal);
            if (d <= 0 || !int.TryParse(value.Substring(0, d), out var count))
            {
                throw new ValidationException($"Dice must look like 2D6+3: {text}");
            }

            var rest = value.Substring(d + 2);
            var plus = 0;
            if (rest.Length > 0 && !int.TryParse(rest, out plus))
            {
                throw new ValidationException($"Dice must look like 2D6+3: {text}");
            }

            return new GundogDice(count, plus);
        }

        public int Roll(PythonRandom random)
        {
            var total = Plus;
            for (var i = 0; i < Count; i++)
            {
                total += random.RandInt(1, 6);
            }

            return total;
        }

        public override string ToString() =>
            Count == 0 ? Plus.ToString() : $"{Count}D6" + (Plus > 0 ? "+" + Plus : Plus < 0 ? Plus.ToString() : "");
    }

    /// <summary>
    /// One Gundog Dual Roll: a D% read as a percent for success and as the sum of its two digits for achievement.
    /// 00 always fails (fumble), 01 always succeeds; a success ending in 0 is a critical (achievement 20 + LV).
    /// </summary>
    public sealed class DualRoll
    {
        public const int CriticalAchievement = 20;

        private DualRoll(int percent, bool success, bool critical, bool fumble, int achievement)
        {
            Percent = percent;
            Success = success;
            Critical = critical;
            Fumble = fumble;
            Achievement = achievement;
        }

        public int Percent { get; }
        public bool Success { get; }
        public bool Critical { get; }
        public bool Fumble { get; }
        public int Achievement { get; }

        public static DualRoll Roll(int rate, int level, PythonRandom random) =>
            FromDigits(random.RandInt(0, 9), random.RandInt(0, 9), rate, level);

        public static DualRoll FromDigits(int tens, int ones, int rate, int level)
        {
            var percent = tens * 10 + ones;
            if (percent == 0)
            {
                percent = 100;
            }

            var fumble = percent == 100;
            var barely = percent == 1;
            var success = !fumble && (barely || percent <= rate);
            var critical = success && !barely && ones == 0;
            var achievement = !success ? 0 : critical ? CriticalAchievement + level : tens + ones + level;
            return new DualRoll(percent, success, critical, fumble, achievement);
        }

        /// <summary>2D9: two ten-sided dice read 0-9 and summed.</summary>
        public static int TwoD9(PythonRandom random) => random.RandInt(0, 9) + random.RandInt(0, 9);
    }

    // ---- tunables (gundog_fight.json) ----

    public sealed class GundogWeaponClass
    {
        public GundogWeaponClass(string skill, string mode, IReadOnlyDictionary<string, int?> range)
        {
            if (Gundog.FindSkill(skill) == null)
            {
                throw new ValidationException("Unknown weapon skill: " + skill);
            }

            Skill = skill;
            Mode = mode;
            Range = range;
        }

        public string Skill { get; }
        public string Mode { get; }

        /// <summary>Hit modifier per distance band; null means the weapon cannot shoot at that band.</summary>
        public IReadOnlyDictionary<string, int?> Range { get; }
    }

    public sealed class GundogFireMode
    {
        public GundogFireMode(IReadOnlyList<int> shots, IReadOnlyDictionary<int, GundogDice> hitBonus, int penaltyRoll)
        {
            if (shots == null || shots.Count == 0)
            {
                throw new ValidationException("A fire mode needs at least one shot.");
            }

            Shots = shots.ToList();
            HitBonus = hitBonus;
            PenaltyRoll = penaltyRoll;
        }

        /// <summary>The hit modifier of each shot in one action at a single target.</summary>
        public IReadOnlyList<int> Shots { get; }

        /// <summary>Extra damage dice by the number of hits that landed.</summary>
        public IReadOnlyDictionary<int, GundogDice> HitBonus { get; }

        /// <summary>Added to the damage-penalty 2D9 (burst and full auto: -3).</summary>
        public int PenaltyRoll { get; }
    }

    public sealed class GundogCartridge
    {
        public GundogCartridge(int penetration, GundogDice nonPenetrating, GundogDice penetrating)
        {
            Penetration = penetration;
            NonPenetrating = nonPenetrating;
            Penetrating = penetrating;
        }

        public int Penetration { get; }
        public GundogDice NonPenetrating { get; }
        public GundogDice Penetrating { get; }
    }

    public sealed class GundogArmor
    {
        public GundogArmor(int armorValue, int protection, int shootingPenalty, int meleePenalty)
        {
            ArmorValue = armorValue;
            Protection = protection;
            ShootingPenalty = shootingPenalty;
            MeleePenalty = meleePenalty;
        }

        /// <summary>장갑치: final penetration at or above it makes the hit penetrating.</summary>
        public int ArmorValue { get; }

        /// <summary>방어치: subtracted from every damage roll.</summary>
        public int Protection { get; }

        public int ShootingPenalty { get; }
        public int MeleePenalty { get; }
    }

    public sealed class GundogUnarmedTier
    {
        public GundogUnarmedTier(int belowRate, GundogDice nonPenetrating, GundogDice penetrating, int shock)
        {
            BelowRate = belowRate;
            NonPenetrating = nonPenetrating;
            Penetrating = penetrating;
            Shock = shock;
        }

        public int BelowRate { get; }
        public GundogDice NonPenetrating { get; }
        public GundogDice Penetrating { get; }
        public int Shock { get; }
    }

    /// <summary>The skill rates an NPC (or a character with no class) fights with, by NPC level.</summary>
    public sealed class GundogNpc
    {
        public GundogNpc(int skill, int skillLevel, int tactics, int toughness, int toughnessLevel, int medicine,
            int medicineLevel)
        {
            Skill = skill;
            SkillLevel = skillLevel;
            Tactics = tactics;
            Toughness = toughness;
            ToughnessLevel = toughnessLevel;
            Medicine = medicine;
            MedicineLevel = medicineLevel;
        }

        public int Skill { get; }
        public int SkillLevel { get; }
        public int Tactics { get; }
        public int Toughness { get; }
        public int ToughnessLevel { get; }
        public int Medicine { get; }
        public int MedicineLevel { get; }
    }

    /// <summary>One row of a damage-penalty table.</summary>
    public sealed class GundogPenalty
    {
        public GundogPenalty(GundogDice extra, int lightWound, int seriousWound, GundogDice bleed, int daze,
            bool unstable, int shock, bool drop)
        {
            Extra = extra ?? GundogDice.None;
            LightWound = lightWound;
            SeriousWound = seriousWound;
            Bleed = bleed ?? GundogDice.None;
            Daze = daze;
            Unstable = unstable;
            Shock = shock;
            Drop = drop;
        }

        public GundogDice Extra { get; }
        public int LightWound { get; }
        public int SeriousWound { get; }
        public GundogDice Bleed { get; }
        public int Daze { get; }
        public bool Unstable { get; }
        public int Shock { get; }
        public bool Drop { get; }
    }

    public sealed class GundogMobWeapon
    {
        public GundogMobWeapon(int minDamage, int minPenetration, string weaponClass, string caliber)
        {
            MinDamage = minDamage;
            MinPenetration = minPenetration;
            WeaponClass = weaponClass;
            Caliber = caliber;
        }

        public int MinDamage { get; }
        public int MinPenetration { get; }
        public string WeaponClass { get; }
        public string Caliber { get; }
    }

    public sealed class GundogFightNumbers
    {
        public const string DefaultCaliber = "default";

        /// <summary>A damage-penalty roll of this or more has no effect.</summary>
        public const int PenaltyNone = 18;

        public static readonly IReadOnlyList<string> Bands = new[] { "point_blank", "close", "medium", "long" };

        public GundogFightNumbers(int roundSeconds, int closeInRounds, int durabilityPer100Health,
            IReadOnlyDictionary<string, GundogWeaponClass> weaponClasses,
            IReadOnlyDictionary<string, GundogFireMode> fireModes, GundogDice criticalBonus,
            IReadOnlyDictionary<string, GundogCartridge> calibers, IReadOnlyList<GundogArmor> bodyArmor,
            IReadOnlyList<GundogUnarmedTier> unarmed, IReadOnlyDictionary<int, GundogNpc> npcLevels,
            int scavLevel, int bossLevel, int mobLevel, string bossPrefix, int unsheetedLevel,
            GundogMobWeapon scavWeapon, IReadOnlyList<GundogMobWeapon> mobWeapons, int nonPenetratingRoll,
            IReadOnlyDictionary<int, GundogPenalty> shootingPenalty, IReadOnlyDictionary<int, GundogPenalty> meleePenalty)
        {
            RoundSeconds = Validate.Integer(roundSeconds, "round_seconds", 1, 60);
            CloseInRounds = Validate.Integer(closeInRounds, "close_in_rounds", 1, 100);
            DurabilityPer100Health = Validate.Integer(durabilityPer100Health, "durability_per_100_health", 1, 100);
            WeaponClasses = weaponClasses;
            FireModes = fireModes;
            CriticalBonus = criticalBonus;
            Calibers = calibers;
            BodyArmor = bodyArmor;
            Unarmed = unarmed;
            NpcLevels = npcLevels;
            ScavLevel = scavLevel;
            BossLevel = bossLevel;
            MobLevel = mobLevel;
            BossPrefix = bossPrefix ?? "";
            UnsheetedLevel = unsheetedLevel;
            ScavWeapon = scavWeapon;
            MobWeapons = mobWeapons;
            NonPenetratingRoll = nonPenetratingRoll;
            ShootingPenalty = shootingPenalty;
            MeleePenalty = meleePenalty;

            if (!calibers.ContainsKey(DefaultCaliber))
            {
                throw new ValidationException("calibers needs a \"default\" row.");
            }

            if (bodyArmor.Count == 0 || unarmed.Count == 0 || mobWeapons.Count == 0)
            {
                throw new ValidationException("body_armor, unarmed and mob_weapons must not be empty.");
            }

            if (mobWeapons.Last().MinDamage > 0 || mobWeapons.Last().MinPenetration > 0)
            {
                throw new ValidationException("The last mob_weapons row must match every enemy.");
            }

            foreach (var level in new[] { scavLevel, bossLevel, mobLevel, unsheetedLevel })
            {
                if (!npcLevels.ContainsKey(level))
                {
                    throw new ValidationException($"npc_levels has no level {level}.");
                }
            }

            foreach (var weapon in weaponClasses.Values)
            {
                if (!fireModes.ContainsKey(weapon.Mode))
                {
                    throw new ValidationException("Unknown fire mode: " + weapon.Mode);
                }

                if (Bands.Any(band => !weapon.Range.ContainsKey(band)))
                {
                    throw new ValidationException("A weapon class needs a modifier for every band: " + string.Join(", ", Bands));
                }
            }

            foreach (var weapon in mobWeapons.Concat(new[] { scavWeapon }))
            {
                if (!weaponClasses.ContainsKey(weapon.WeaponClass))
                {
                    throw new ValidationException("Unknown enemy weapon class: " + weapon.WeaponClass);
                }
            }
        }

        public int RoundSeconds { get; }

        /// <summary>Every this many rounds the fight closes one distance band, down to point blank.</summary>
        public int CloseInRounds { get; }

        /// <summary>Durability for a body without a Gundog sheet (enemies, classless characters) per 100 health.</summary>
        public int DurabilityPer100Health { get; }

        public IReadOnlyDictionary<string, GundogWeaponClass> WeaponClasses { get; }
        public IReadOnlyDictionary<string, GundogFireMode> FireModes { get; }
        public GundogDice CriticalBonus { get; }
        public IReadOnlyDictionary<string, GundogCartridge> Calibers { get; }

        /// <summary>Body armor by Tarkov armor class (index 0 = none).</summary>
        public IReadOnlyList<GundogArmor> BodyArmor { get; }

        public IReadOnlyList<GundogUnarmedTier> Unarmed { get; }
        public IReadOnlyDictionary<int, GundogNpc> NpcLevels { get; }
        public int ScavLevel { get; }
        public int BossLevel { get; }
        public int MobLevel { get; }
        public string BossPrefix { get; }
        public int UnsheetedLevel { get; }
        public GundogMobWeapon ScavWeapon { get; }
        public IReadOnlyList<GundogMobWeapon> MobWeapons { get; }

        /// <summary>Added to the damage-penalty 2D9 when the damage did not penetrate.</summary>
        public int NonPenetratingRoll { get; }

        public IReadOnlyDictionary<int, GundogPenalty> ShootingPenalty { get; }
        public IReadOnlyDictionary<int, GundogPenalty> MeleePenalty { get; }

        public GundogCartridge Cartridge(string caliber) =>
            Calibers.TryGetValue(caliber ?? "", out var row) ? row : Calibers[DefaultCaliber];

        public GundogArmor Armor(int armorClass) => BodyArmor[Math.Max(0, Math.Min(BodyArmor.Count - 1, armorClass))];

        public int EnemyLevel(Enemy enemy) =>
            enemy.EnemyId == Enemy.ScavId ? ScavLevel
            : BossPrefix.Length > 0 && enemy.EnemyId.StartsWith(BossPrefix, StringComparison.Ordinal) ? BossLevel
            : MobLevel;

        public GundogMobWeapon EnemyWeapon(Enemy enemy) =>
            enemy.EnemyId == Enemy.ScavId
                ? ScavWeapon
                : MobWeapons.First(row => enemy.Damage >= row.MinDamage && enemy.Penetration >= row.MinPenetration);

        public int DurabilityFor(int health) =>
            Math.Max(1, (int)Math.Round(health * DurabilityPer100Health / 100.0, MidpointRounding.ToEven));
    }

    // ---- the fight ----

    /// <summary>
    /// A Gundog Revised fight between a party and one enemy, round by round (book pp.134-147). Damage is tracked as
    /// 내구력 and turned back into body-part health for the rest of the game when the fight ends.
    /// </summary>
    public static class GundogFight
    {
        /// <summary>Unless a called shot, every hit lands on the body.</summary>
        public const string HitPart = "thorax";

        public static (List<Fighter> Party, EncounterResult Result) ResolveEncounter(
            IReadOnlyList<Fighter> party, Enemy enemy, string engagementRange, PythonRandom random, CombatNumbers numbers)
        {
            var rules = numbers.Rulebook;
            var ours = party.Where(fighter => fighter.Standing).Select(fighter => Combatant.ForFighter(fighter, rules)).ToList();
            var them = Combatant.ForEnemy(enemy, rules);
            var band = Math.Max(0, GundogFightNumbers.Bands.ToList().IndexOf(engagementRange));
            var maxRounds = Math.Max(1, numbers.MaxSeconds / rules.RoundSeconds);
            var rounds = 0;
            while (rounds < maxRounds && ours.Count > 0)
            {
                if (rounds > 0 && rounds % rules.CloseInRounds == 0 && band > 0)
                {
                    band--;
                }

                rounds++;
                foreach (var body in ours.Concat(new[] { them }))
                {
                    PenaltyCheck(body, random);
                }

                if (them.Out || ours.All(body => body.Out))
                {
                    break;
                }

                foreach (var actor in Order(ours, them, random))
                {
                    if (!actor.CanAct)
                    {
                        continue;
                    }

                    if (actor.Dropped)
                    {
                        actor.Dropped = false;
                        continue;
                    }

                    var target = actor.IsParty ? them : PickTarget(ours, random);
                    if (target == null || target.Out)
                    {
                        break;
                    }

                    Attack(actor, target, band, rules, random);
                    actor.Shock = 0;
                    actor.LightWound = 0;
                }

                foreach (var body in ours.Concat(new[] { them }))
                {
                    body.Unstable = false;
                }

                if (them.Out || ours.All(body => body.Out))
                {
                    break;
                }
            }

            return Finish(party, ours, enemy, them.Out, rounds * rules.RoundSeconds, random);
        }

        // ---- one round ----

        /// <summary>Lethal checks, recovery checks, then bleeding (book p.135).</summary>
        private static void PenaltyCheck(Combatant body, PythonRandom random)
        {
            if (body.Dead)
            {
                return;
            }

            if (body.Durability <= -1 && !body.LethalPassed)
            {
                if (DualRoll.TwoD9(random) >= -body.Durability)
                {
                    body.LethalPassed = true;
                }
                else
                {
                    body.Dead = true;
                    return;
                }
            }

            if (body.Dazed && !body.Unconscious && DualRoll.Roll(body.Toughness, body.ToughnessLevel, random).Success)
            {
                body.Dazed = false;
            }

            var bled = body.Bleeds.Sum(dice => Math.Max(0, dice.Roll(random)));
            if (bled > 0)
            {
                Hurt(body, bled);
            }
        }

        /// <summary>
        /// The tactics check: each side's best tactician makes an opposed 〈전술〉 roll and the winner's side acts
        /// first, each side in descending 〈전술〉 rate; anyone Unstable acts last.
        /// </summary>
        private static List<Combatant> Order(List<Combatant> ours, Combatant them, PythonRandom random)
        {
            var leader = ours.Where(body => !body.Out).OrderByDescending(body => body.Tactics).FirstOrDefault();
            var partyFirst = true;
            if (leader != null)
            {
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    var a = DualRoll.Roll(leader.Tactics, leader.TacticsLevel, random);
                    var b = DualRoll.Roll(them.Tactics, them.TacticsLevel, random);
                    if (a.Achievement != b.Achievement)
                    {
                        partyFirst = a.Achievement > b.Achievement;
                        break;
                    }
                }
            }

            var party = ours.OrderByDescending(body => body.Tactics).ToList();
            var order = partyFirst ? party.Concat(new[] { them }) : new[] { them }.Concat(party);
            return order.OrderBy(body => body.Unstable ? 1 : 0).ToList();
        }

        private static Combatant PickTarget(List<Combatant> ours, PythonRandom random)
        {
            var open = ours.Where(body => !body.Out).ToList();
            return open.Count == 0 ? null : random.Choice(open);
        }

        private static void Attack(Combatant actor, Combatant target, int band, GundogFightNumbers rules,
            PythonRandom random)
        {
            if (actor.Weapon == null)
            {
                Strike(actor, target, band, rules, random);
                return;
            }

            var range = actor.Weapon.Range[GundogFightNumbers.Bands[band]];
            if (range == null)
            {
                return;
            }

            var mode = rules.FireModes[actor.Weapon.Mode];
            var hits = 0;
            var crits = 0;
            var penetrated = false;
            foreach (var shot in mode.Shots)
            {
                var roll = DualRoll.Roll(actor.Rate + range.Value + shot - actor.ConditionMinus, actor.Level, random);
                if (roll.Fumble)
                {
                    break;
                }

                if (!roll.Success)
                {
                    continue;
                }

                hits++;
                if (roll.Critical)
                {
                    crits++;
                    penetrated = true;
                }
                else if (actor.Cartridge.Penetration + actor.Level + roll.Achievement >= target.Armor.ArmorValue)
                {
                    penetrated = true;
                }
            }

            if (hits == 0)
            {
                return;
            }

            var damage = (penetrated ? actor.Cartridge.Penetrating : actor.Cartridge.NonPenetrating).Roll(random)
                + (mode.HitBonus.TryGetValue(hits, out var bonus) ? bonus.Roll(random) : 0);
            for (var i = 0; i < crits; i++)
            {
                damage += rules.CriticalBonus.Roll(random);
            }

            Land(target, damage, penetrated, mode.PenaltyRoll, 0, rules.ShootingPenalty, rules, random);
        }

        /// <summary>A bare-handed 〈격투〉 strike: point blank only, damage by the 〈격투〉 rate (book p.156).</summary>
        private static void Strike(Combatant actor, Combatant target, int band, GundogFightNumbers rules,
            PythonRandom random)
        {
            if (band != 0)
            {
                return;
            }

            var roll = DualRoll.Roll(actor.StrikeRate - actor.ConditionMinus, actor.StrikeLevel, random);
            if (!roll.Success)
            {
                return;
            }

            var tier = rules.Unarmed.FirstOrDefault(row => actor.StrikeRate < row.BelowRate) ?? rules.Unarmed.Last();
            var penetrated = roll.Critical || actor.StrikeLevel + roll.Achievement >= target.Armor.ArmorValue;
            var damage = (penetrated ? tier.Penetrating : tier.NonPenetrating).Roll(random) + actor.StrikeLevel;
            if (roll.Critical)
            {
                damage += rules.CriticalBonus.Roll(random);
            }

            Land(target, damage, penetrated, 0, tier.Shock, rules.MeleePenalty, rules, random);
        }

        /// <summary>Protection comes off, the rest comes off 내구력, and 10+ rolls the damage-penalty table.</summary>
        private static void Land(Combatant target, int rolled, bool penetrated, int penaltyRoll, int shock,
            IReadOnlyDictionary<int, GundogPenalty> table, GundogFightNumbers rules, PythonRandom random)
        {
            var damage = rolled - target.Armor.Protection;
            if (damage <= 0)
            {
                return;
            }

            Hurt(target, damage);
            target.Shock = Math.Max(target.Shock, shock);
            if (damage < 10)
            {
                return;
            }

            var roll = DualRoll.TwoD9(random) + (penetrated ? 0 : rules.NonPenetratingRoll) + penaltyRoll;
            ApplyPenalty(target, roll, table, random);
        }

        private static void ApplyPenalty(Combatant target, int roll, IReadOnlyDictionary<int, GundogPenalty> table,
            PythonRandom random)
        {
            if (roll >= GundogFightNumbers.PenaltyNone)
            {
                return;
            }

            if (roll <= 0)
            {
                target.Dead = true;
                return;
            }

            if (!table.TryGetValue(roll, out var row))
            {
                return;
            }

            // Extra damage from the table never triggers another penalty roll.
            var extra = row.Extra.Roll(random);
            if (row.Extra.Count > 0 && extra > 0)
            {
                Hurt(target, extra);
            }

            target.LightWound = Math.Max(target.LightWound, row.LightWound);
            target.SeriousWound = Math.Max(target.SeriousWound, row.SeriousWound);
            target.Shock = Math.Max(target.Shock, row.Shock);
            target.Unstable |= row.Unstable;
            target.Dropped |= row.Drop;
            if (row.Bleed.Count > 0)
            {
                target.Bleeds.Add(row.Bleed);
            }

            if (row.Daze > 0 && !target.Out)
            {
                var check = DualRoll.Roll(target.Toughness, target.ToughnessLevel, random);
                if (check.Fumble)
                {
                    target.Unconscious = true;
                }
                else if (!check.Success || check.Achievement < row.Daze)
                {
                    target.Dazed = true;
                }
            }
        }

        private static void Hurt(Combatant body, int amount)
        {
            body.Durability -= amount;
            body.LethalPassed = false;
            if (body.Durability <= 0)
            {
                body.Unconscious = true;
            }
        }

        // ---- after the fight ----

        private static (List<Fighter> Party, EncounterResult Result) Finish(IReadOnlyList<Fighter> party,
            List<Combatant> ours, Enemy enemy, bool won, int seconds, PythonRandom random)
        {
            // Someone knocked out with 내구력 left comes round once it is over (book: a 〈강인함〉 check every 30 min).
            foreach (var body in ours.Where(body => !body.Dead && body.Durability >= 1))
            {
                body.Unconscious = false;
                body.Dazed = false;
            }

            var healed = FirstAid(ours, random);
            var damage = new Dictionary<string, int>();
            var downed = new List<string>();
            var hitPart = new Dictionary<string, string>();
            var newConditions = new Dictionary<string, string[]>();
            var treatedConditions = new Dictionary<string, string[]>();
            var healedHp = new Dictionary<string, int>();
            var updated = new Dictionary<string, Fighter>();
            foreach (var body in ours)
            {
                var fighter = body.Fighter;
                var perPoint = fighter.MaxHealth / (double)body.MaxDurability;
                var lostHp = (int)Math.Round((body.StartDurability - body.Durability) * perPoint, MidpointRounding.ToEven);
                var parts = new Dictionary<string, int>(fighter.BodyParts);
                var down = body.Dead || body.Durability <= 0;
                if (lostHp > 0)
                {
                    Remove(parts, lostHp, keepVital: !down);
                }
                else if (lostHp < 0)
                {
                    Restore(parts, fighter.MaxBodyParts, -lostHp);
                }

                if (down)
                {
                    parts[HitPart] = 0;
                }

                var conditions = fighter.Conditions.ToDictionary(pair => pair.Key, pair => (string[])pair.Value.Clone());
                var gained = BleedCondition(body, conditions);
                var healPool = Math.Max(0, fighter.HealPool - body.PoolUsed);
                var treated = CombatRules.Treat(CombatRules.WithParts(fighter, parts, conditions, healPool));
                var after = treated.Fighter;
                updated[fighter.CharacterId] = after;

                healed.TryGetValue(body, out var back);
                var dealt = Math.Max(0, fighter.Health - after.Health + back);
                if (dealt > 0)
                {
                    damage[fighter.Name] = dealt;
                    hitPart[fighter.Name] = HitPart;
                }

                if (back > 0)
                {
                    healedHp[fighter.Name] = back;
                }

                if (!after.Standing)
                {
                    downed.Add(fighter.Name);
                }

                if (gained != null)
                {
                    newConditions[fighter.Name] = new[] { $"{HitPart}:{gained}" };
                }

                if (treated.Treated.Length > 0)
                {
                    treatedConditions[fighter.Name] = treated.Treated;
                }
            }

            var result = new EncounterResult(enemy.Name, won, Math.Max(1, seconds), damage, downed.ToArray(), healedHp,
                hitPart, newConditions, treatedConditions, enemy.EnemyId);
            return (party.Select(fighter => updated.TryGetValue(fighter.CharacterId, out var next) ? next : fighter).ToList(),
                result);
        }

        /// <summary>
        /// After the fight, once per patient: the best 〈의료〉 among those carrying meds treats each wounded member
        /// (critical 2D6 + LV, success 1D6 + LV, fumble −1D6), spending that healer's meds. Returns health restored.
        /// </summary>
        private static Dictionary<Combatant, int> FirstAid(List<Combatant> ours, PythonRandom random)
        {
            var restored = new Dictionary<Combatant, int>();
            foreach (var patient in ours.Where(body => !body.Dead && body.Durability < body.MaxDurability))
            {
                var healer = ours.Where(body => !body.Out && body.Fighter.HealPool - body.PoolUsed > 0)
                    .OrderByDescending(body => body.Medicine).FirstOrDefault();
                if (healer == null)
                {
                    break;
                }

                var roll = DualRoll.Roll(healer.Medicine, healer.MedicineLevel, random);
                if (roll.Fumble)
                {
                    patient.Durability -= new GundogDice(1, 0).Roll(random);
                    continue;
                }

                var points = roll.Critical ? new GundogDice(2, healer.MedicineLevel).Roll(random)
                    : roll.Success ? new GundogDice(1, healer.MedicineLevel).Roll(random)
                    : 0;
                points = Math.Min(points, patient.MaxDurability - patient.Durability);
                if (points <= 0)
                {
                    continue;
                }

                var perPoint = patient.Fighter.MaxHealth / (double)patient.MaxDurability;
                var hp = Math.Min(healer.Fighter.HealPool - healer.PoolUsed,
                    (int)Math.Round(points * perPoint, MidpointRounding.ToEven));
                healer.PoolUsed += hp;
                restored[patient] = hp;
                patient.Durability += Math.Min(points, (int)Math.Ceiling(hp / perPoint));
            }

            return restored;
        }

        private static string BleedCondition(Combatant body, Dictionary<string, string[]> conditions)
        {
            if (body.Bleeds.Count == 0 || body.Dead)
            {
                return null;
            }

            var heavy = body.Bleeds.Any(dice => dice.Count >= 2);
            var existing = new HashSet<string>(conditions.TryGetValue(HitPart, out var list) ? list : new string[0]);
            var condition = heavy ? "heavy_bleed" : "light_bleed";
            if (existing.Contains("heavy_bleed") || existing.Contains(condition))
            {
                return null;
            }

            existing.Remove("light_bleed");
            existing.Add(condition);
            conditions[HitPart] = existing.OrderBy(name => name, StringComparer.Ordinal).ToArray();
            return condition;
        }

        /// <summary>Takes health from every part in proportion to what it has (keeping head and thorax at 1+).</summary>
        private static void Remove(Dictionary<string, int> parts, int amount, bool keepVital)
        {
            var total = parts.Values.Sum();
            if (total <= 0)
            {
                return;
            }

            var left = amount;
            for (var pass = 0; pass < 2 && left > 0; pass++)
            {
                foreach (var name in parts.Keys.ToList())
                {
                    var floor = keepVital && (name == "head" || name == HitPart) ? 1 : 0;
                    var want = pass == 0
                        ? (int)Math.Round(amount * parts[name] / (double)total, MidpointRounding.ToEven)
                        : left;
                    var taken = Math.Min(Math.Min(want, left), Math.Max(0, parts[name] - floor));
                    parts[name] -= taken;
                    left -= taken;
                }
            }
        }

        private static void Restore(Dictionary<string, int> parts, IReadOnlyDictionary<string, int> max, int amount)
        {
            var left = amount;
            foreach (var name in parts.Keys.ToList())
            {
                var given = Math.Min(max[name] - parts[name], left);
                parts[name] += given;
                left -= given;
            }
        }

        /// <summary>One side of the fight as it stands round to round.</summary>
        private sealed class Combatant
        {
            public bool IsParty;
            public Fighter Fighter;
            public GundogWeaponClass Weapon;
            public GundogCartridge Cartridge;
            public GundogArmor Armor;
            public int Rate;
            public int Level;
            public int StrikeRate;
            public int StrikeLevel;
            public int Tactics;
            public int TacticsLevel;
            public int Toughness;
            public int ToughnessLevel;
            public int Medicine;
            public int MedicineLevel;
            public int MaxDurability;
            public int StartDurability;
            public int Durability;
            public int LightWound;
            public int SeriousWound;
            public int Shock;
            public bool Unstable;
            public bool Dazed;
            public bool Unconscious;
            public bool Dead;
            public bool Dropped;
            public bool LethalPassed;
            public int PoolUsed;
            public readonly List<GundogDice> Bleeds = new List<GundogDice>();

            public bool Out => Dead || Unconscious;
            public bool CanAct => !Out && !Dazed;

            /// <summary>Only the largest condition minus applies.</summary>
            public int ConditionMinus => Math.Max(LightWound, Math.Max(SeriousWound, Shock));

            public static Combatant ForFighter(Fighter fighter, GundogFightNumbers rules)
            {
                var armorClass = Math.Max(Worn(fighter, HitPart), Worn(fighter, "stomach"));
                var body = new Combatant { IsParty = true, Fighter = fighter, Armor = rules.Armor(armorClass) };
                if (fighter.Weapon != null && fighter.Ammo != null)
                {
                    body.Weapon = rules.WeaponClasses.TryGetValue(fighter.Weapon.WeaponClass ?? "", out var known)
                        ? known
                        : rules.WeaponClasses[rules.ScavWeapon.WeaponClass];
                    body.Cartridge = rules.Cartridge(fighter.Ammo.Caliber);
                }

                var sheet = fighter.Sheet;
                if (sheet != null && sheet.HasClass)
                {
                    var skill = body.Weapon?.Skill ?? "martial_arts";
                    body.Rate = sheet.SkillValue(skill) - body.Armor.ShootingPenalty;
                    body.Level = sheet.SkillLevels[skill];
                    body.StrikeRate = sheet.SkillValue("martial_arts") - body.Armor.MeleePenalty;
                    body.StrikeLevel = sheet.SkillLevels["martial_arts"];
                    body.Tactics = sheet.SkillValue("tactics");
                    body.TacticsLevel = sheet.SkillLevels["tactics"];
                    body.Toughness = sheet.SkillValue("toughness");
                    body.ToughnessLevel = sheet.SkillLevels["toughness"];
                    body.Medicine = sheet.SkillValue("medicine");
                    body.MedicineLevel = sheet.SkillLevels["medicine"];
                    body.MaxDurability = Math.Max(1, sheet.Durability);
                }
                else
                {
                    FromNpc(body, rules.NpcLevels[rules.UnsheetedLevel]);
                    body.Rate -= body.Armor.ShootingPenalty;
                    body.StrikeRate -= body.Armor.MeleePenalty;
                    body.MaxDurability = rules.DurabilityFor(fighter.MaxHealth);
                }

                body.StartDurability = Math.Max(1,
                    (int)Math.Round(body.MaxDurability * fighter.Health / (double)fighter.MaxHealth, MidpointRounding.ToEven));
                body.Durability = body.StartDurability;
                if (fighter.Fractured)
                {
                    body.SeriousWound = 20;
                }

                return body;
            }

            public static Combatant ForEnemy(Enemy enemy, GundogFightNumbers rules)
            {
                var weapon = rules.EnemyWeapon(enemy);
                var body = new Combatant
                {
                    IsParty = false,
                    Armor = rules.Armor(enemy.ArmorClass),
                    Weapon = rules.WeaponClasses[weapon.WeaponClass],
                    Cartridge = rules.Cartridge(weapon.Caliber),
                    MaxDurability = rules.DurabilityFor(enemy.Health),
                };
                FromNpc(body, rules.NpcLevels[rules.EnemyLevel(enemy)]);
                body.Rate -= body.Armor.ShootingPenalty;
                body.StartDurability = body.MaxDurability;
                body.Durability = body.MaxDurability;
                return body;
            }

            private static void FromNpc(Combatant body, GundogNpc npc)
            {
                body.Rate = npc.Skill;
                body.Level = npc.SkillLevel;
                body.StrikeRate = npc.Skill;
                body.StrikeLevel = npc.SkillLevel;
                body.Tactics = npc.Tactics;
                body.TacticsLevel = 0;
                body.Toughness = npc.Toughness;
                body.ToughnessLevel = npc.ToughnessLevel;
                body.Medicine = npc.Medicine;
                body.MedicineLevel = npc.MedicineLevel;
            }

            private static int Worn(Fighter fighter, string part) =>
                fighter.ArmorClasses.TryGetValue(part, out var value) ? value : 0;
        }
    }
}
