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

        /// <summary>The same roll with another achievement; a critical if that reaches 20 and it may become one.</summary>
        public DualRoll Plus(int amount, bool criticalAt20) => !Success ? this
            : new DualRoll(Percent, true, Critical || (criticalAt20 && Achievement + amount >= CriticalAchievement), false,
                Math.Max(0, Achievement + amount));

        /// <summary>The same roll as a plain failure.</summary>
        public DualRoll Failed() => new DualRoll(Percent, false, false, false, 0);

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
    /// Class and common arts the party has (and has not used yet this expedition - each is once per mission) are
    /// played automatically: always-on arts all the time, the one-shot ones only when the fight is pressing (a
    /// guard or boss, or a member down to half 내구력), so they are not spent on the first scav.
    /// </summary>
    public static class GundogFight
    {
        /// <summary>Unless a called shot, every hit lands on the body.</summary>
        public const string HitPart = "thorax";

        public static (List<Fighter> Party, EncounterResult Result) ResolveEncounter(
            IReadOnlyList<Fighter> party, Enemy enemy, string engagementRange, PythonRandom random, CombatNumbers numbers)
        {
            var rules = numbers.Rulebook;
            var fight = new Fight(rules, random,
                party.Where(fighter => fighter.Standing).Select(fighter => Combatant.ForFighter(fighter, rules)).ToList(),
                Combatant.ForEnemy(enemy, rules));
            var band = Math.Max(0, GundogFightNumbers.Bands.ToList().IndexOf(engagementRange));
            var maxRounds = Math.Max(1, numbers.MaxSeconds / rules.RoundSeconds);
            var rounds = 0;
            while (rounds < maxRounds && fight.Ours.Count > 0)
            {
                if (rounds > 0 && rounds % rules.CloseInRounds == 0 && band > 0)
                {
                    band--;
                }

                rounds++;
                foreach (var body in fight.All)
                {
                    body.StartRound();
                    PenaltyCheck(fight, body);
                }

                if (fight.Over)
                {
                    break;
                }

                RoundArts(fight, band);
                foreach (var actor in Order(fight, band))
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

                    var target = actor.IsParty ? fight.Them : PickTarget(fight.Ours, random);
                    if (target == null || target.Out)
                    {
                        break;
                    }

                    Attack(fight, actor, target, band);

                    if (actor.Supplies != null && actor.Weapon != null && actor.Supplies.Left <= 0)
                    {
                        actor.Weapon = null; // the last round is gone: bare hands from here
                        actor.Loaded = 0;
                    }

                    // 《건 액션》 / 《알카난》: one more shot or strike, apart from the action.
                    if (actor.IsParty && !target.Out && fight.Pressing
                        && (actor.Weapon != null ? fight.Use(actor, "assault-1") : band == 0 && fight.Use(actor, "grappler-1")))
                    {
                        Attack(fight, actor, target, band);
                    }

                    actor.Shock = 0;
                    actor.LightWound = 0;
                }

                foreach (var body in fight.All)
                {
                    body.Unstable = false;
                }

                if (fight.Over)
                {
                    break;
                }
            }

            return Finish(party, fight, enemy, rounds * rules.RoundSeconds);
        }

        // ---- one round ----

        /// <summary>Lethal checks, recovery checks, then bleeding (book p.135).</summary>
        private static void PenaltyCheck(Fight fight, Combatant body)
        {
            if (body.Dead)
            {
                return;
            }

            if (body.Durability <= -1 && !body.LethalPassed)
            {
                if (DualRoll.TwoD9(fight.Random) >= -body.Durability)
                {
                    body.LethalPassed = true;
                }
                else if (!Revive(fight, body))
                {
                    body.Dead = true;
                    return;
                }
            }

            // 《아다만시》: shake off a daze, or a knockout while 내구력 is above 0.
            if (body.IsParty && (body.Dazed || (body.Unconscious && body.Durability > 0)) && fight.Use(body, "common-1"))
            {
                body.Dazed = false;
                body.Unconscious = false;
            }

            if (body.Dazed && !body.Unconscious && DualRoll.Roll(body.Toughness, body.ToughnessLevel, fight.Random).Success)
            {
                body.Dazed = false;
            }

            var bled = body.Bleeds.Sum(dice => Math.Max(0, dice.Roll(fight.Random)));
            if (bled > 0)
            {
                Hurt(body, bled);
            }
        }

        /// <summary>《리바이브》: another member redoes a failed lethal check; passing it leaves the target knocked out but alive.</summary>
        private static bool Revive(Fight fight, Combatant body)
        {
            if (!body.IsParty)
            {
                return false;
            }

            var medic = fight.Ours.FirstOrDefault(other => other != body && !other.Out && other.Ready("medic-8") != null);
            if (medic == null || !fight.Use(medic, "medic-8"))
            {
                return false;
            }

            if (DualRoll.TwoD9(fight.Random) < -body.Durability)
            {
                return false;
            }

            body.LethalPassed = true;
            body.Unconscious = true;
            return true;
        }

        /// <summary>Arts that last one round, played at its start when the fight is pressing.</summary>
        private static void RoundArts(Fight fight, int band)
        {
            if (!fight.Pressing)
            {
                return;
            }

            foreach (var body in fight.Ours.Where(body => body.CanAct))
            {
                if (body.Weapon != null)
                {
                    // 《슈어 샷》, or 《샤프 슈터》 with a rifle (the two do not stack).
                    if (fight.Use(body, "assault-5") || (body.IsRifle && fight.Use(body, "sniper-1")))
                    {
                        body.RoundBonus += 20;
                    }
                }
                else if (band == 0 && fight.Use(body, "grappler-7"))
                {
                    body.RoundBonus += 20; // 《마샬 아츠》
                }

                var skill = body.Weapon?.Skill ?? "martial_arts";
                if (fight.Use(body, "common-10", choice => choice == skill))
                {
                    body.RoundBonus += 10; // 《미들 네임》 on the attack skill
                }

                if (body.ConditionMinus >= 20 && fight.Use(body, "common-3"))
                {
                    body.IgnoreConditions = true; // 《엔돌핀》
                }

                if (fight.Use(body, "grappler-6"))
                {
                    body.IncomingMinus += 20; // 《파 시어》
                }
            }

            if (fight.UseAny("commander-2"))
            {
                foreach (var body in fight.Ours)
                {
                    body.RoundBonus += 10; // 《어택 포메이션》
                }
            }

            if (fight.UseAny("commander-3"))
            {
                foreach (var body in fight.Ours)
                {
                    body.IncomingMinus += 10; // 《커버 포메이션》
                }
            }

            if (fight.UseAny("operator-7"))
            {
                fight.Them.RoundBonus -= 20; // 《플로우 디텍션》
            }

            var adviser = fight.Ours.FirstOrDefault(body => body.CanAct && body.Ready("operator-1") != null);
            var advised = fight.Ours.Where(body => body != adviser && body.CanAct).OrderByDescending(body => body.Rate)
                .FirstOrDefault();
            if (adviser != null && advised != null && fight.Use(adviser, "operator-1"))
            {
                advised.RoundBonus += 20; // 《어드바이스》
            }
        }

        /// <summary>
        /// The tactics check: each side's best tactician makes an opposed 〈전술〉 roll and the winner's side acts
        /// first, each side in descending 〈전술〉 rate; anyone Unstable acts last.
        /// </summary>
        private static List<Combatant> Order(Fight fight, int band)
        {
            var ours = fight.Ours;
            var them = fight.Them;
            var random = fight.Random;
            var leader = ours.Where(body => !body.Out).OrderByDescending(body => body.Tactics).FirstOrDefault();
            var partyFirst = true;
            if (leader != null)
            {
                var bonus = 0;
                if (fight.Pressing && fight.Use(leader, "commander-6"))
                {
                    bonus += 20; // 《택티컬 센스》
                }

                if (fight.Pressing && leader.UsesAwareness && fight.Use(leader, "assault-6"))
                {
                    bonus += 20; // 《스페이스 퍼셉션》 on the 〈상황파악〉 that 《컴뱃 센스》 rolls
                }

                for (var attempt = 0; attempt < 5; attempt++)
                {
                    var ourRoll = DualRoll.Roll(leader.Tactics + bonus, leader.TacticsLevel, random).Achievement;
                    var theirRoll = DualRoll.Roll(them.Tactics, them.TacticsLevel, random).Achievement;
                    if (ourRoll < theirRoll && ourRoll + 7 >= theirRoll && fight.Pressing && fight.Use(leader, "commander-1"))
                    {
                        ourRoll += 7; // 《아웃 제너럴》
                    }

                    if (ourRoll != theirRoll)
                    {
                        partyFirst = ourRoll > theirRoll;
                        break;
                    }
                }
            }

            var party = ours.OrderByDescending(body => body.Tactics).ToList();
            IEnumerable<Combatant> order = partyFirst ? party.Concat(new[] { them }) : new[] { them }.Concat(party);
            if (!partyFirst && fight.Pressing)
            {
                // 《퀵 드로우》 (shoot) or 《거합술》 (strike, point blank): act before the enemy anyway.
                var quick = party.FirstOrDefault(body => body.CanAct && body.Weapon != null && fight.Use(body, "assault-2"))
                    ?? party.FirstOrDefault(body => body.CanAct && body.Weapon == null && band == 0
                        && fight.Use(body, "grappler-2"));
                if (quick != null)
                {
                    order = new[] { quick, them }.Concat(party.Where(body => body != quick));
                }
            }

            return order.OrderBy(body => body.Unstable ? 1 : 0).ToList();
        }

        private static Combatant PickTarget(List<Combatant> ours, PythonRandom random)
        {
            var open = ours.Where(body => !body.Out).ToList();
            return open.Count == 0 ? null : random.Choice(open);
        }

        private static void Attack(Fight fight, Combatant actor, Combatant target, int band)
        {
            if (actor.Weapon == null)
            {
                Strike(fight, actor, target, band);
                return;
            }

            var range = actor.Weapon.Range[GundogFightNumbers.Bands[band]];
            if (range == null)
            {
                return;
            }

            var rules = fight.Rules;
            var random = fight.Random;
            var mode = rules.FireModes[actor.Weapon.Mode];
            var shots = mode.Shots.ToList();
            var perShot = 1;
            if (actor.Supplies != null)
            {
                if (actor.Loaded <= 0)
                {
                    actor.Loaded = Math.Min(actor.Supplies.Capacity, actor.Supplies.Left); // reloading is the action
                    return;
                }

                perShot = Math.Max(1, actor.Supplies.PerAction / shots.Count);
                shots = shots.Take((actor.Loaded + perShot - 1) / perShot).ToList();
            }

            var hits = 0;
            var crits = 0;
            var penetrated = false;
            var penetration = actor.Cartridge.Penetration + actor.Level;
            foreach (var shot in shots)
            {
                if (actor.Supplies != null)
                {
                    var spent = Math.Min(perShot, actor.Loaded);
                    actor.Loaded -= spent;
                    actor.Supplies = actor.Supplies.Fire(spent);
                }

                var rate = actor.Rate + range.Value + shot - actor.EffectiveMinus + actor.RoundBonus - target.IncomingMinus;
                var check = Adjust(fight, actor, target, Check.Of(DualRoll.Roll(rate, actor.Level, random)), rate,
                    actor.Level, penetration, shooting: true);
                if (check.Fumble)
                {
                    break;
                }

                if (!check.Success)
                {
                    continue;
                }

                hits++;
                if (check.Critical)
                {
                    crits++;
                    penetrated = true;
                }
                else if (penetration + check.Achievement >= target.Armor.ArmorValue)
                {
                    penetrated = true;
                }
            }

            if (hits == 0)
            {
                return;
            }

            // 《나인 라이브스》: the target takes the non-penetrating dice instead.
            var dice = penetrated && !(target.IsParty && fight.Pressing && fight.Use(target, "assault-7"))
                ? actor.Cartridge.Penetrating
                : actor.Cartridge.NonPenetrating;
            var damage = dice.Roll(random) + (mode.HitBonus.TryGetValue(hits, out var bonus) ? bonus.Roll(random) : 0);
            for (var i = 0; i < crits; i++)
            {
                damage += rules.CriticalBonus.Roll(random);
            }

            damage += Masters(actor, random);
            var protection = target.Armor.Protection;
            if (protection > 0 && actor.IsParty && actor.IsRifle && fight.Pressing && fight.Use(actor, "sniper-5"))
            {
                protection = 0; // 《핀홀 샷》
            }

            Land(fight, actor, target, damage, protection, penetrated, mode.PenaltyRoll, 0, rules.ShootingPenalty);
        }

        /// <summary>A bare-handed 〈격투〉 strike: point blank only, damage by the 〈격투〉 rate (book p.156).</summary>
        private static void Strike(Fight fight, Combatant actor, Combatant target, int band)
        {
            if (band != 0)
            {
                return;
            }

            var rules = fight.Rules;
            var rate = actor.StrikeRate - actor.EffectiveMinus + actor.RoundBonus - target.IncomingMinus;
            var check = Adjust(fight, actor, target, Check.Of(DualRoll.Roll(rate, actor.StrikeLevel, fight.Random)), rate,
                actor.StrikeLevel, actor.StrikeLevel, shooting: false);
            if (!check.Success)
            {
                return;
            }

            var tier = rules.Unarmed.FirstOrDefault(row => actor.StrikeRate < row.BelowRate) ?? rules.Unarmed.Last();
            var penetrated = check.Critical || actor.StrikeLevel + check.Achievement >= target.Armor.ArmorValue;
            var damage = (penetrated ? tier.Penetrating : tier.NonPenetrating).Roll(fight.Random) + actor.StrikeLevel;
            if (check.Critical)
            {
                damage += rules.CriticalBonus.Roll(fight.Random);
            }

            damage += Masters(actor, fight.Random);
            Land(fight, actor, target, damage, target.Armor.Protection, penetrated, 0, tier.Shock, rules.MeleePenalty);
        }

        /// <summary>
        /// Arts that change a roll once it is made. For the party: 《프론트 액션》 turns a fumble into a plain failure,
        /// 《페이버릿 웨폰》 / 《펩 토크》 reroll a failure, 《페이틀 샷》 / 《원 샷 원 킬》 / 《피니시 블로우》 add 7
        /// (20+ is a critical) and 《커스터마이즈》 adds 3 when that makes the shot penetrate. Against the party:
        /// 《카운터 플롯》 rerolls an enemy success and 《앤티도트》 takes 3 off when that stops penetration.
        /// </summary>
        private static Check Adjust(Fight fight, Combatant actor, Combatant target, Check check, int rate, int level,
            int penetration, bool shooting)
        {
            if (!fight.Pressing)
            {
                return check;
            }

            var needed = target.Armor.ArmorValue - penetration;
            if (actor.IsParty)
            {
                if (check.Fumble && fight.UseAny("commander-7"))
                {
                    check = Check.Failure;
                }

                if (!check.Success && !check.Fumble
                    && (fight.Use(actor, "common-9", choice => actor.Wields(choice)) || fight.UseAny("commander-8")))
                {
                    check = Check.Of(DualRoll.Roll(rate, level, fight.Random));
                }

                if (check.Success && !check.Critical)
                {
                    var helps = check.Achievement + 7 >= 20 || (check.Achievement < needed && check.Achievement + 7 >= needed);
                    if (helps && (shooting
                            ? fight.Use(actor, "assault-8") || fight.Use(actor, "sniper-8")
                            : fight.Use(actor, "grappler-5")))
                    {
                        check = check.Plus(7, criticalAt20: true);
                    }

                    if (!check.Critical && check.Achievement < needed && check.Achievement + 3 >= needed
                        && fight.UseAny("mechanic-2"))
                    {
                        check = check.Plus(3, criticalAt20: false);
                    }
                }

                return check;
            }

            if (check.Success && !check.Critical && fight.UseAny("medic-3"))
            {
                check = Check.Of(DualRoll.Roll(rate, level, fight.Random));
            }

            if (check.Success && !check.Critical && check.Achievement >= needed && check.Achievement - 3 < needed
                && fight.UseAny("mechanic-1"))
            {
                check = check.Plus(-3, criticalAt20: false);
            }

            return check;
        }

        /// <summary>《마스터즈》 (always on): +1D6 with the weapon class it names, or bare hands for "unarmed".</summary>
        private static int Masters(Combatant actor, PythonRandom random)
        {
            var bonus = 0;
            foreach (var pick in actor.Picks.Where(pick => pick.ArtId == "grappler-8" && actor.Wields(pick.Choice)))
            {
                bonus += new GundogDice(1, 0).Roll(random);
            }

            return bonus;
        }

        /// <summary>Protection comes off, the rest comes off 내구력, and 10+ rolls the damage-penalty table.</summary>
        private static void Land(Fight fight, Combatant actor, Combatant target, int rolled, int protection,
            bool penetrated, int penaltyRoll, int shock, IReadOnlyDictionary<int, GundogPenalty> table)
        {
            var damage = rolled - protection;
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

            var roll = DualRoll.TwoD9(fight.Random) + (penetrated ? 0 : fight.Rules.NonPenetratingRoll) + penaltyRoll;
            if (actor.IsParty && actor.IsRifle && fight.Pressing && fight.Use(actor, "sniper-2"))
            {
                roll -= 5; // 《시리어스 운즈》
            }

            ApplyPenalty(target, roll, table, fight.Random);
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

        private static (List<Fighter> Party, EncounterResult Result) Finish(IReadOnlyList<Fighter> party, Fight fight,
            Enemy enemy, int seconds)
        {
            var ours = fight.Ours;
            var won = fight.Them.Out;

            // Someone knocked out with 내구력 left comes round once it is over (book: a 〈강인함〉 check every 30 min).
            foreach (var body in ours.Where(body => !body.Dead && body.Durability >= 1))
            {
                body.Unconscious = false;
                body.Dazed = false;
            }

            var healed = FirstAid(fight);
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
                var after = treated.Fighter.WithArtsUsed(body.Used);
                if (body.Supplies != null)
                {
                    after = after.WithSupplies(body.Supplies.Treat(treated.Treated.Length));
                }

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
                hitPart, newConditions, treatedConditions, enemy.EnemyId, fight.Notes.Distinct().ToArray());
            return (party.Select(fighter => updated.TryGetValue(fighter.CharacterId, out var next) ? next : fighter).ToList(),
                result);
        }

        /// <summary>
        /// After the fight, once per patient: the best 〈의료〉 among those carrying meds treats each wounded member
        /// (critical 2D6 + LV, success 1D6 + LV, fumble −1D6), spending that healer's meds. Returns health restored.
        /// With someone at half 내구력 or less, a medic plays 《퍼스트 에이드》 (every patient treated twice),
        /// 《메디컬 사이언스》 (〈의료〉 +20%) and 《아스클레피오스》 (+7, 20+ is a critical).
        /// </summary>
        private static Dictionary<Combatant, int> FirstAid(Fight fight)
        {
            var ours = fight.Ours;
            var random = fight.Random;
            var restored = new Dictionary<Combatant, int>();
            var serious = ours.Any(body => !body.Dead && body.Durability * 2 <= body.MaxDurability);
            var passes = 1;
            if (serious)
            {
                var medics = ours.Where(body => !body.Out && body.Fighter.HealPool - body.PoolUsed > 0).ToList();
                if (medics.Any(body => fight.Use(body, "medic-5")))
                {
                    passes = 2;
                }

                foreach (var body in medics.Where(body => fight.Use(body, "medic-7")).ToList())
                {
                    body.AidBonus = 20;
                }
            }

            for (var pass = 0; pass < passes; pass++)
            {
                foreach (var patient in ours.Where(body => !body.Dead && body.Durability < body.MaxDurability))
                {
                    var healer = ours.Where(body => !body.Out && body.Fighter.HealPool - body.PoolUsed > 0)
                        .OrderByDescending(body => body.Medicine + body.AidBonus).FirstOrDefault();
                    if (healer == null)
                    {
                        break;
                    }

                    var check = Check.Of(DualRoll.Roll(healer.Medicine + healer.AidBonus, healer.MedicineLevel, random));
                    if (check.Fumble)
                    {
                        patient.Durability -= new GundogDice(1, 0).Roll(random);
                        continue;
                    }

                    if (serious && check.Success && !check.Critical && check.Achievement + 7 >= 20
                        && fight.Use(healer, "medic-1"))
                    {
                        check = check.Plus(7, criticalAt20: true);
                    }

                    var points = check.Critical ? new GundogDice(2, healer.MedicineLevel).Roll(random)
                        : check.Success ? new GundogDice(1, healer.MedicineLevel).Roll(random)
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
                    restored[patient] = (restored.TryGetValue(patient, out var before) ? before : 0) + hp;
                    patient.Durability += Math.Min(points, (int)Math.Ceiling(hp / perPoint));
                }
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

        /// <summary>A roll as the arts may leave it: success, critical, fumble and achievement.</summary>
        private readonly struct Check
        {
            private Check(bool success, bool critical, bool fumble, int achievement)
            {
                Success = success;
                Critical = critical;
                Fumble = fumble;
                Achievement = achievement;
            }

            public bool Success { get; }
            public bool Critical { get; }
            public bool Fumble { get; }
            public int Achievement { get; }

            public static Check Failure => new Check(false, false, false, 0);

            public static Check Of(DualRoll roll) => new Check(roll.Success, roll.Critical, roll.Fumble, roll.Achievement);

            public Check Plus(int amount, bool criticalAt20)
            {
                var achievement = Math.Max(0, Achievement + amount);
                return new Check(Success, Critical || (criticalAt20 && achievement >= 20), Fumble, achievement);
            }
        }

        /// <summary>The two sides, the dice, and which arts were played.</summary>
        private sealed class Fight
        {
            public Fight(GundogFightNumbers rules, PythonRandom random, List<Combatant> ours, Combatant them)
            {
                Rules = rules;
                Random = random;
                Ours = ours;
                Them = them;
            }

            public GundogFightNumbers Rules { get; }
            public PythonRandom Random { get; }
            public List<Combatant> Ours { get; }
            public Combatant Them { get; }
            public List<string> Notes { get; } = new List<string>();

            public IEnumerable<Combatant> All => Ours.Concat(new[] { Them });
            public bool Over => Them.Out || Ours.All(body => body.Out);

            /// <summary>When the one-shot arts come out: a tougher enemy than a scav, or a member at half 내구력 or less.</summary>
            public bool Pressing =>
                Them.NpcLevel > Rules.ScavLevel || Ours.Any(body => !body.Dead && body.Durability * 2 <= body.MaxDurability);

            /// <summary>Plays the art if the member has it unused (and its choice fits); records it as used this mission.</summary>
            public bool Use(Combatant body, string artId, Func<string, bool> choice = null)
            {
                var pick = body.Ready(artId, choice);
                if (pick == null)
                {
                    return false;
                }

                body.Used.Add(pick.Key);
                Notes.Add($"{body.Fighter.Name}: {Gundog.FindArt(artId).Name}");
                return true;
            }

            /// <summary>Plays the art from whichever member still able to has it.</summary>
            public bool UseAny(string artId)
            {
                var holder = Ours.FirstOrDefault(body => !body.Out && body.Ready(artId) != null);
                return holder != null && Use(holder, artId);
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
            public int NpcLevel;
            public int Rate;
            public int Level;
            public int StrikeRate;
            public int StrikeLevel;
            public int Tactics;
            public int TacticsLevel;
            public bool UsesAwareness;
            public int Toughness;
            public int ToughnessLevel;
            public int Medicine;
            public int MedicineLevel;
            public int AidBonus;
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

            /// <summary>Rounds in the weapon; only counted for a fighter with <see cref="Fighter.Supplies"/>.</summary>
            public int Loaded;

            public FighterSupplies Supplies;
            public int RoundBonus;
            public int IncomingMinus;
            public bool IgnoreConditions;
            public IReadOnlyList<GundogArtPick> Picks = new GundogArtPick[0];
            public HashSet<string> Used = new HashSet<string>();
            public readonly List<GundogDice> Bleeds = new List<GundogDice>();

            public bool Out => Dead || Unconscious;
            public bool CanAct => !Out && !Dazed;

            /// <summary>Only the largest condition minus applies.</summary>
            public int ConditionMinus => Math.Max(LightWound, Math.Max(SeriousWound, Shock));

            public int EffectiveMinus => IgnoreConditions ? 0 : ConditionMinus;

            /// <summary>〈라이플〉 or 〈저격〉: what 《샤프 슈터》, 《핀홀 샷》 and 《시리어스 운즈》 need.</summary>
            public bool IsRifle => Weapon != null && (Weapon.Skill == "rifle" || Weapon.Skill == "sniping");

            public void StartRound()
            {
                RoundBonus = 0;
                IncomingMinus = 0;
                IgnoreConditions = false;
            }

            /// <summary>An unused pick of the art (whose choice fits, if a test is given), or null.</summary>
            public GundogArtPick Ready(string artId, Func<string, bool> choice = null) =>
                Picks.FirstOrDefault(pick => pick.ArtId == artId && !Used.Contains(pick.Key)
                    && (choice == null || choice(pick.Choice)));

            /// <summary>Whether a weapon art's choice names what this member fights with: the weapon class or item id, or "unarmed".</summary>
            public bool Wields(string choice)
            {
                var weapon = Fighter?.Weapon;
                return Weapon == null
                    ? choice == Gundog.UnarmedChoice
                    : weapon != null && (choice == weapon.WeaponClass || choice == weapon.ItemId);
            }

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

                body.Supplies = fighter.Supplies;
                body.Loaded = fighter.Supplies == null ? 0 : Math.Min(fighter.Supplies.Capacity, fighter.Supplies.Left);

                var sheet = fighter.Sheet;
                if (sheet != null && sheet.HasClass)
                {
                    var skill = body.Weapon?.Skill ?? "martial_arts";
                    body.Rate = sheet.SkillValue(skill) - body.Armor.ShootingPenalty - fighter.CarryPenalty;
                    body.Level = sheet.SkillLevels[skill];
                    body.StrikeRate = sheet.SkillValue("martial_arts") - body.Armor.MeleePenalty - fighter.CarryPenalty;
                    body.StrikeLevel = sheet.SkillLevels["martial_arts"];
                    body.Tactics = sheet.SkillValue("tactics");
                    body.TacticsLevel = sheet.SkillLevels["tactics"];
                    body.Toughness = sheet.SkillValue("toughness");
                    body.ToughnessLevel = sheet.SkillLevels["toughness"];
                    body.Medicine = sheet.SkillValue("medicine");
                    body.MedicineLevel = sheet.SkillLevels["medicine"];
                    body.MaxDurability = Math.Max(1, sheet.Durability);
                    body.Picks = sheet.Arts;
                    body.Used = new HashSet<string>(fighter.ArtsUsed);

                    // 《컴뱃 센스》 (always on): the tactics check is rolled on 〈상황파악〉 when that is better.
                    if (sheet.Arts.Any(pick => pick.ArtId == "assault-3") && sheet.SkillValue("awareness") > body.Tactics)
                    {
                        body.Tactics = sheet.SkillValue("awareness");
                        body.TacticsLevel = sheet.SkillLevels["awareness"];
                        body.UsesAwareness = true;
                    }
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
                    NpcLevel = rules.EnemyLevel(enemy),
                };
                FromNpc(body, rules.NpcLevels[body.NpcLevel]);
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
