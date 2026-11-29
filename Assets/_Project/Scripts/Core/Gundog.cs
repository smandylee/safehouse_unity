using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// Gundog Revised character-sheet rules: the 8 abilities, 7 skill families with their base-modifier formulas,
    /// the 30 skills, the 8 classes (modifiers and 8 arts each) and the 10 common arts.
    /// Expedition fights read the sheet through <see cref="GundogFight"/>; the arts are described for the player
    /// but the fight does not apply them yet.
    /// </summary>
    public static class Gundog
    {
        public const int AbilityMin = 1;
        public const int AbilityMax = 10;
        public const int AbilityDefault = 5;
        public const int SkillLevelMax = 5;
        public const int SkillLevelPercent = 10;
        public const int CareerLines = 5;
        public const int MaxLineLength = 40;
        public const int MaxReward = 999;
        public const int MaxExperience = 9999;
        public const int MaxExtraArts = 74;

        /// <summary>Arts taken at creation: up to 3 from the main class, 2 from the sub class; common arts fill either.</summary>
        public const int CreationArts = 5;
        public const int CreationMainArts = 3;
        public const int CreationSubArts = 2;

        /// <summary>Rate lost on a class specialty skill by a character without that class.</summary>
        public const int SpecialtyPenalty = 50;

        /// <summary>The specialty penalty on the skill chosen for 《어프렌티스》.</summary>
        public const int ApprenticePenalty = 20;

        public const int DurabilityPerPoint = 3;
        public const int ToughnessDurability = 5;

        public const string Strength = "muscle";
        public const string Dexterity = "finesse";
        public const string Agility = "agility";
        public const string Intellect = "intellect";
        public const string Sense = "sense";
        public const string Charisma = "charm";
        public const string Build = "build";
        public const string Looks = "looks";

        public const string ApprenticeArt = "common-2";
        public const string ToughnessArt = "common-7";
        public const string AthleticsSkill = "athletics";

        /// <summary>The weapon a weapon art (《마스터즈》, 《페이버릿 웨폰》) names when it is bare hands.</summary>
        public const string UnarmedChoice = "unarmed";

        /// <summary>
        /// What a weapon art can name: one of the Tarkov weapon classes the rulebook fight knows, or bare hands.
        /// (Older sheets may hold free text from before; it simply never matches.)
        /// </summary>
        public static readonly IReadOnlyList<(string Id, string Name)> WeaponChoices = new[]
        {
            ("pistol", "Pistol"), ("smg", "SMG"), ("assault-rifle", "Assault rifle"), ("carbine", "Carbine"),
            ("shotgun", "Shotgun"), ("marksman", "Marksman rifle"), ("bolt-action", "Bolt-action rifle"),
            ("machine-gun", "Machine gun"), ("special", "Special weapon"), (UnarmedChoice, "Bare hands"),
        };

        /// <summary>A weapon choice as the player reads it.</summary>
        public static string WeaponChoiceName(string choice) =>
            WeaponChoices.FirstOrDefault(entry => entry.Id == choice).Name ?? choice;

        public static readonly IReadOnlyList<GundogStat> Abilities = new[]
        {
            new GundogStat(Strength, "Strength", "STR"),
            new GundogStat(Dexterity, "Dexterity", "DEX"),
            new GundogStat(Agility, "Agility", "AGI"),
            new GundogStat(Intellect, "Intellect", "INT"),
            new GundogStat(Sense, "Sense", "SEN"),
            new GundogStat(Charisma, "Charisma", "CHA"),
            new GundogStat(Build, "Build", "BLD"),
            new GundogStat(Looks, "Looks", "LKS"),
        };

        /// <summary>Skill families, in the same order as each class's modifier row.</summary>
        public static readonly IReadOnlyList<GundogFamily> Families = new[]
        {
            Family("shooting", "Shooting", (Strength, 1), (Dexterity, 1), (Intellect, 1), (Sense, 1)),
            Family("melee", "Melee", (Strength, 3), (Agility, 1)),
            Family("athletics", "Athletics", (Agility, 3), (Strength, 1)),
            Family("perception", "Perception", (Sense, 3), (Intellect, 1)),
            Family("negotiation", "Negotiation", (Charisma, 3), (Intellect, 1)),
            Family("education", "Education", (Intellect, 3), (Charisma, 1)),
            Family("technique", "Technique", (Dexterity, 3), (Intellect, 1)),
        };

        public static readonly IReadOnlyList<GundogSkill> Skills = new[]
        {
            Skill("handgun", "Handgun", "shooting"),
            Skill("smg", "SMG", "shooting"),
            Skill("rifle", "Rifle", "shooting"),
            Skill("heavy", "Heavy Weapons", "shooting"),
            Skill("sniping", "Sniping", "shooting"),
            Skill("martial_arts", "Martial Arts", "melee"),
            Skill("weapon_combat", "Melee Weapons", "melee"),
            Skill("throwing", "Throwing", "melee"),
            Skill("toughness", "Toughness", "melee"),
            Skill(AthleticsSkill, "Athletics", "athletics"),
            Skill("urban_ops", "Urban Ops", "athletics"),
            Skill("field_ops", "Field Ops", "athletics"),
            Skill("awareness", "Awareness", "perception"),
            Skill("detect", "Detection", "perception"),
            Skill("willpower", "Willpower", "perception"),
            Skill("persuasion", "Persuasion", "negotiation"),
            Skill("psychology", "Psychology", "negotiation"),
            Skill("procurement", "Procurement", "negotiation"),
            Skill("tactics", "Tactics", "education"),
            Skill("info_processing", "Info Processing", "education", "operator"),
            Skill("survival", "Survival", "education"),
            Skill("knowledge", "Knowledge", "education"),
            Skill("language", "Languages", "education"),
            Skill("art", "Art", "education"),
            Skill("sleight", "Sleight of Hand", "technique"),
            Skill("mechanics", "Mechanics", "technique", "mechanic"),
            Skill("explosives", "Explosives", "technique", "mechanic"),
            Skill("medicine", "Medicine", "technique", "medic"),
            Skill("comms", "Comms", "technique", "operator"),
            Skill("piloting", "Piloting", "technique"),
        };

        // Timings, as the art cards print them.
        private const string Passive = "Passive";
        private const string BeforeRoll = "Before roll";
        private const string AfterRoll = "After roll";
        private const string BeforeDamage = "Before damage";
        private const string AfterDamage = "After damage";
        private const string TacticsCheck = "Tactics check";
        private const string ActionCheck = "Action check";
        private const string AnyTime = "Any time";

        public static readonly IReadOnlyList<GundogClass> Classes = new[]
        {
            Class("assault", "Assault", "ASSAULT",
                new[] { 30, 20, 15, 10, 10, 10, 10 }, new[] { 20, 15, 15, 10, 10, 10, 10 },
                Art("Gun Action", ActionCheck, "One more shooting attack, apart from the action."),
                Art("Quick Draw", TacticsCheck, "Act first this round and shoot. No draw penalty."),
                Art("Combat Sense", Passive, "Roll initiative on Awareness. Armor's Awareness penalty is 10 smaller."),
                Art("Combat Move", Passive, "One extra simple action per action check."),
                Art("Sure Shot", BeforeRoll, "Shooting (not Sniping) +20% for one round."),
                Art("Space Perception", AnyTime, "Awareness +20% for one round."),
                Art("Nine Lives", BeforeDamage, "Incoming penetrating damage uses the non-penetrating dice."),
                Art("Fatal Shot", AfterRoll, "Shooting (not Sniping) achievement +7; 20 or more is a critical.")),
            Class("operator", "Operator", "OPERATOR",
                new[] { 10, 10, 10, 10, 15, 30, 20 }, new[] { 10, 10, 10, 10, 10, 20, 20 },
                Art("Advice", BeforeRoll, "Another member's chosen skill +20% for one round."),
                Art("Working Manual", BeforeRoll, "Use Knowledge for any check (no level bonus, no specialty penalty)."),
                Art("Electronics", BeforeRoll, "Comms +20% for one round."),
                Art("Computer Brain", AfterRoll, "Info Processing achievement +7; 20 or more is a critical."),
                Art("Technical Wizard", AfterRoll, "Comms achievement +7; 20 or more is a critical."),
                Art("Fount of Knowledge", BeforeRoll, "Knowledge, Languages and Procurement +20% for one round."),
                Art("Flaw Detection", BeforeRoll, "One target's chosen skill -20% for one round."),
                Art("Mathematical Brain", BeforeRoll, "Info Processing +20% for one round.")),
            Class("commander", "Commander", "COMMANDER",
                new[] { 25, 10, 10, 10, 20, 20, 10 }, new[] { 20, 10, 10, 10, 15, 15, 10 },
                Art("Outgeneral", AfterRoll, "Tactics achievement +7; 20 or more is a critical."),
                Art("Attack Formation", TacticsCheck, "The whole team hits at +10% for one round."),
                Art("Cover Formation", TacticsCheck, "Attacks on the team are -10% for one round."),
                Art("Killing Expression", AfterRoll, "Persuasion or Procurement achievement +7; 20 or more is a critical."),
                Art("Confidence", BeforeRoll, "Persuasion and Procurement +20% for one round."),
                Art("Tactical Sense", BeforeRoll, "Tactics +20% for one round."),
                Art("Front Action", AfterRoll, "An ally's fumble becomes a failure, or a critical a plain success."),
                Art("Pep Talk", AfterRoll, "An ally rerolls a failed check (not a fumble).")),
            Class("scout", "Scout", "SCOUT",
                new[] { 10, 10, 25, 20, 10, 15, 15 }, new[] { 10, 10, 20, 20, 10, 10, 10 },
                Art("Acute Sense", BeforeRoll, "Detection +20% for one round."),
                Art("Acrobatic Feat", BeforeRoll, "Athletics family +20% for one round."),
                Art("Survival Skill", BeforeRoll, "Survival and Sleight of Hand +20% for one round."),
                Art("Sixth Sense", AfterRoll, "Detection achievement +7; 20 or more is a critical."),
                Art("Nimble Finger", AfterRoll, "Survival or Sleight of Hand achievement +7; 20 or more is a critical."),
                Art("Feather Foot", AfterRoll, "Athletics family achievement +7; 20 or more is a critical."),
                Art("Footwork", AnyTime, "Ignore the movement-method penalty for one round."),
                Art("Reflex", AnyTime, "Evade without losing the next action, for one round.")),
            Class("sniper", "Sniper", "SNIPER",
                new[] { 30, 10, 20, 15, 10, 10, 10 }, new[] { 20, 10, 15, 15, 10, 10, 10 },
                Art("Sharp Shooter", BeforeRoll, "Rifle and Sniping +20% for one round (not with Sure Shot)."),
                Art("Serious Wounds", AfterDamage, "Damage-penalty roll -5 for a rifle or sniping hit."),
                Art("Stone Cold", AfterRoll, "Willpower achievement +7; 20 or more is a critical."),
                Art("Tranquility", BeforeRoll, "Willpower +20% for one round."),
                Art("Pinhole Shot", BeforeDamage, "A rifle or sniping hit ignores one armor's protection."),
                Art("Field Craft", BeforeRoll, "Urban Ops and Field Ops +20% for one round."),
                Art("Bull's Eye", BeforeRoll, "Sniping called-shot modifier becomes +0 for one round."),
                Art("One Shot One Kill", AfterRoll, "Shooting achievement +7; 20 or more is a critical.")),
            Class("medic", "Medic", "MEDIC",
                new[] { 10, 10, 10, 10, 20, 15, 30 }, new[] { 10, 10, 10, 10, 15, 15, 20 },
                Art("Asclepius", AfterRoll, "Medicine achievement +7; 20 or more is a critical."),
                Art("Analyze", BeforeRoll, "Persuasion and Psychology +20% for one round."),
                Art("Counter Plot", AnyTime, "Make someone reroll a successful check (not a critical)."),
                Art("Thumbs Up", AnyTime, "Let another member use one spent class art again."),
                Art("First Aid", ActionCheck, "Two medical actions in one action; allowed in combat."),
                Art("Profiling", AfterRoll, "Persuasion or Psychology achievement +7; 20 or more is a critical."),
                Art("Medical Science", BeforeRoll, "Medicine +20% for one round."),
                Art("Revive", ActionCheck, "A dead member retries the lethal check; on a success they live, knocked out.")),
            Class("mechanic", "Mechanic", "MECHANIC",
                new[] { 10, 10, 10, 20, 10, 15, 30 }, new[] { 10, 10, 10, 15, 10, 15, 20 },
                Art("Antidote", AfterRoll, "A target's achievement -3."),
                Art("Customize", AfterRoll, "A target's achievement +3."),
                Art("Evasive Action", AnyTime, "Attacks on your vehicle -20%, its evasion +20%, for one round."),
                Art("Stunt", AfterRoll, "Piloting achievement +7; 20 or more is a critical."),
                Art("Deft Finger", BeforeRoll, "Mechanics and Explosives +20% for one round."),
                Art("Driving Technique", BeforeRoll, "Piloting +20% for one round."),
                Art("Bridge of Gold", BeforeRoll, "Treat restricted terrain as normal for one round."),
                Art("Rule of Thumb", AfterRoll, "Mechanics or Explosives achievement +7; 20 or more is a critical.")),
            Class("grappler", "Grappler", "GRAPPLER",
                new[] { 10, 30, 20, 15, 10, 10, 10 }, new[] { 10, 20, 15, 15, 10, 10, 10 },
                Art("Arcanan", ActionCheck, "One more melee attack, apart from the action."),
                Art("Iai", TacticsCheck, "Act first this round and strike. No draw penalty."),
                Art("Thrust and Parry", AnyTime, "Evade a melee attack without losing the next action, for one round."),
                Art("Knockdown", BeforeDamage, "Instead of melee-weapon damage, the target checks Toughness: knocked out on a failure, dazed on a success."),
                Art("Finish Blow", AfterRoll, "Melee (not Toughness) achievement +7; 20 or more is a critical."),
                Art("Far Seer", AnyTime, "Attacks on you -20% and your evasion +20%, for one round."),
                Art("Martial Arts Mastery", BeforeRoll, "Melee (not Toughness) +20% for one round."),
                Art("Masters", Passive, "+1D6 to both damage dice with the chosen weapon. Can be taken again for other weapons.",
                    GundogArtChoice.Weapon)),
        };

        /// <summary>Common arts: anyone may take them, in place of a main-class or sub-class pick.</summary>
        public static readonly IReadOnlyList<GundogArt> CommonArts = new[]
        {
            Common(1, "Adamancy", AnyTime, "Recover from being knocked out or dazed (not a knockout at 0 durability or below)."),
            Common(2, "Apprentice", Passive, "One chosen class-specialty skill's -50% becomes -20%.", GundogArtChoice.SpecialtySkill),
            Common(3, "Endorphin", AnyTime, "Ignore every condition penalty for one round."),
            Common(4, "Off-hand Training", Passive, "No penalty for using the off hand."),
            Common(5, "Capacity Up", Passive, "The CP frame gains a row and a column. Taken once only.", once: true),
            Common(6, "Shot Burst", Passive, "Full-auto-only guns may fire bursts."),
            Common(7, "Toughness Training", Passive, "Durability +5."),
            Common(8, "Network", AnyTime, "Gain one connection for this mission."),
            Common(9, "Favorite Weapon", AfterRoll, "Reroll a check made with the chosen weapon.", GundogArtChoice.Weapon),
            Common(10, "Middle Name", BeforeRoll, "One chosen skill +10% for one round.", GundogArtChoice.Skill),
        };

        public static IEnumerable<GundogArt> AllArts => Classes.SelectMany(entry => entry.Arts).Concat(CommonArts);

        public static GundogClass FindClass(string classId) =>
            Classes.FirstOrDefault(entry => entry.ClassId == classId);

        public static GundogArt FindArt(string artId) => AllArts.FirstOrDefault(art => art.ArtId == artId);

        public static GundogSkill FindSkill(string skillId) => Skills.FirstOrDefault(skill => skill.SkillId == skillId);

        public static GundogFamily FindFamily(string familyId) =>
            Families.FirstOrDefault(family => family.FamilyId == familyId);

        public static string AbilityName(string abilityId) =>
            Abilities.FirstOrDefault(stat => stat.StatId == abilityId)?.Name ?? abilityId;

        /// <summary>The 체격 band allowed by 근력 (book p.094): 근력 ± 2, inside 1-10.</summary>
        public static (int Min, int Max) BuildRange(int strength) =>
            (Math.Max(AbilityMin, strength - 2), Math.Min(AbilityMax, strength + 2));

        private static GundogFamily Family(string id, string name, params (string Ability, int Weight)[] formula) =>
            new GundogFamily(id, name, formula);

        private static GundogSkill Skill(string id, string name, string family, string specialtyClass = "") =>
            new GundogSkill(id, name, family, specialtyClass);

        private static GundogClass Class(string id, string name, string english, int[] main, int[] sub,
            params Func<string, int, GundogArt>[] arts) =>
            new GundogClass(id, name, english, main, sub,
                arts.Select((make, index) => make(id, index + 1)).ToList());

        private static Func<string, int, GundogArt> Art(string name, string timing, string summary,
            GundogArtChoice choice = GundogArtChoice.None) =>
            (classId, number) => new GundogArt($"{classId}-{number}", name, classId, timing, summary, choice, false);

        private static GundogArt Common(int number, string name, string timing, string summary,
            GundogArtChoice choice = GundogArtChoice.None, bool once = false) =>
            new GundogArt($"common-{number}", name, "", timing, summary, choice, once);
    }

    public sealed class GundogStat
    {
        public GundogStat(string statId, string name, string shortName = null)
        {
            StatId = statId;
            Name = name;
            Short = shortName ?? name;
        }

        public string StatId { get; }
        public string Name { get; }

        /// <summary>Three-letter tag: STR, DEX, ...</summary>
        public string Short { get; }
    }

    /// <summary>A skill family: its class-modifier slot and its base-modifier formula (sum of ability × weight).</summary>
    public sealed class GundogFamily
    {
        public GundogFamily(string familyId, string name, IReadOnlyList<(string Ability, int Weight)> formula)
        {
            FamilyId = familyId;
            Name = name;
            Formula = formula.ToList();
        }

        public string FamilyId { get; }
        public string Name { get; }
        public IReadOnlyList<(string Ability, int Weight)> Formula { get; }
    }

    public sealed class GundogSkill
    {
        public GundogSkill(string skillId, string name, string familyId, string specialtyClass)
        {
            SkillId = skillId;
            Name = name;
            FamilyId = familyId;
            SpecialtyClass = specialtyClass ?? "";
        }

        public string SkillId { get; }
        public string Name { get; }
        public string FamilyId { get; }

        /// <summary>The class this is a specialty skill of, or empty.</summary>
        public string SpecialtyClass { get; }

        public bool IsSpecialty => SpecialtyClass.Length > 0;
    }

    /// <summary>What an art asks the player to designate when it is taken.</summary>
    public enum GundogArtChoice
    {
        None,
        Skill,
        SpecialtySkill,
        Weapon,
    }

    public sealed class GundogArt
    {
        public GundogArt(string artId, string name, string classId, string timing, string summary,
            GundogArtChoice choice, bool once)
        {
            ArtId = artId;
            Name = name;
            ClassId = classId ?? "";
            Timing = timing;
            Summary = summary;
            Choice = choice;
            Once = once;
        }

        public string ArtId { get; }
        public string Name { get; }

        /// <summary>The owning class, or empty for a common art.</summary>
        public string ClassId { get; }

        public bool IsCommon => ClassId.Length == 0;
        public string Timing { get; }
        public string Summary { get; }
        public GundogArtChoice Choice { get; }

        /// <summary>May be taken only once, even with a different choice.</summary>
        public bool Once { get; }
    }

    /// <summary>One art on a sheet, with what it designates (a skill id or a weapon name) when it asks for one.</summary>
    public sealed class GundogArtPick
    {
        public GundogArtPick(string artId, string choice = "")
        {
            ArtId = artId ?? "";
            Choice = choice ?? "";
        }

        public string ArtId { get; }
        public string Choice { get; }

        /// <summary>"art" or "art:choice" - how a pick is recorded as used on an expedition.</summary>
        public string Key => Choice.Length == 0 ? ArtId : ArtId + ":" + Choice;

        public override bool Equals(object obj) =>
            obj is GundogArtPick other && other.ArtId == ArtId && other.Choice == Choice;

        public override int GetHashCode() => (ArtId + "\n" + Choice).GetHashCode();
    }

    public sealed class GundogClass
    {
        public GundogClass(string classId, string name, string english, IReadOnlyList<int> mainModifiers,
            IReadOnlyList<int> subModifiers, IReadOnlyList<GundogArt> arts)
        {
            if (mainModifiers == null || mainModifiers.Count != Gundog.Families.Count
                || subModifiers == null || subModifiers.Count != Gundog.Families.Count)
            {
                throw new ValidationException("A class needs one modifier per skill family.");
            }

            ClassId = classId;
            Name = name;
            English = english;
            MainModifiers = mainModifiers.ToList();
            SubModifiers = subModifiers.ToList();
            Arts = arts.ToList();
        }

        public string ClassId { get; }
        public string Name { get; }
        public string English { get; }
        public IReadOnlyList<int> MainModifiers { get; }
        public IReadOnlyList<int> SubModifiers { get; }
        public IReadOnlyList<GundogArt> Arts { get; }
    }

    /// <summary>
    /// The Gundog sheet stored on a character. Skill values, durability and movement are derived from it the way
    /// the book does: skill = main-class modifier + sub-class modifier + family base modifier + 10 × level.
    /// Older saves have a blank sheet: no class, every ability at 5, no skill levels.
    /// </summary>
    public sealed class GundogSheet
    {
        public GundogSheet(IReadOnlyDictionary<string, int> abilities, string mainClass, string subClass,
            IEnumerable<GundogArtPick> arts, IReadOnlyDictionary<string, int> skillLevels,
            IReadOnlyList<string> career, int rewardPoints, string rank, string language, string occupation,
            string era, int experience = 0, int extraArts = 0)
        {
            Experience = Validate.Integer(experience, "Experience", 0, Gundog.MaxExperience);
            ExtraArts = Validate.Integer(extraArts, "Arts learned with experience", 0, Gundog.MaxExtraArts);
            Abilities = CheckAbilities(abilities);
            MainClass = mainClass ?? "";
            SubClass = subClass ?? "";
            var chosen = (arts ?? Enumerable.Empty<GundogArtPick>()).ToList();
            var hasClass = MainClass.Length > 0 || SubClass.Length > 0;
            if (hasClass && (Gundog.FindClass(MainClass) == null || Gundog.FindClass(SubClass) == null))
            {
                throw new ValidationException("Choose both a main class and a sub class.");
            }

            if (!hasClass && chosen.Count > 0)
            {
                throw new ValidationException("Choose both a main class and a sub class.");
            }

            SkillLevels = CheckSkillLevels(skillLevels);
            Arts = CheckArts(chosen);
            if (career == null || career.Count != Gundog.CareerLines)
            {
                throw new ValidationException($"Career needs exactly {Gundog.CareerLines} lines.");
            }

            Career = career.Select(line => Validate.Text(line ?? "", "Career", Gundog.MaxLineLength, allowEmpty: true)).ToList();
            RewardPoints = Validate.Integer(rewardPoints, "Reward points", 0, Gundog.MaxReward);
            Rank = Validate.Text(rank ?? "", "Rank", Gundog.MaxLineLength, allowEmpty: true);
            Language = Validate.Text(language ?? "", "Language", Gundog.MaxLineLength, allowEmpty: true);
            Occupation = Validate.Text(occupation ?? "", "Occupation", Gundog.MaxLineLength, allowEmpty: true);
            Era = Validate.Text(era ?? "", "Era", Gundog.MaxLineLength, allowEmpty: true);
        }

        public IReadOnlyDictionary<string, int> Abilities { get; }
        public string MainClass { get; }
        public string SubClass { get; }
        public IReadOnlyList<GundogArtPick> Arts { get; }

        /// <summary>Level 0-5 for every one of the 30 skills.</summary>
        public IReadOnlyDictionary<string, int> SkillLevels { get; }

        public IReadOnlyList<string> Career { get; }
        public int RewardPoints { get; }
        public string Rank { get; }
        public string Language { get; }
        public string Occupation { get; }
        public string Era { get; }

        /// <summary>Unspent XP (rulebook p192). Earned on expeditions, spent through <see cref="GundogGrowth"/>.</summary>
        public int Experience { get; }

        /// <summary>Arts bought with XP: each one allows one art past the 3 + 2 taken at creation, from any class or common.</summary>
        public int ExtraArts { get; }

        /// <summary>How many arts the sheet may hold: the 5 from creation plus those bought with XP.</summary>
        public int ArtLimit => Gundog.CreationArts + ExtraArts;

        public bool HasClass => MainClass.Length > 0;

        /// <summary>A copy with some parts replaced; anything left out is kept. Validated like a new sheet.</summary>
        public GundogSheet With(IReadOnlyDictionary<string, int> abilities = null,
            IReadOnlyDictionary<string, int> skillLevels = null, IEnumerable<GundogArtPick> arts = null,
            int? experience = null, int? extraArts = null) =>
            new GundogSheet(abilities ?? Abilities, MainClass, SubClass, arts ?? Arts, skillLevels ?? SkillLevels,
                Career, RewardPoints, Rank, Language, Occupation, Era, experience ?? Experience, extraArts ?? ExtraArts);

        public static GundogSheet Blank { get; } = new GundogSheet(
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => Gundog.AbilityDefault),
            "", "", null, null, Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");

        /// <summary>내구력 = (근력 + 체격) × 3, +5 for each 《터프니스》.</summary>
        public int Durability =>
            (Abilities[Gundog.Strength] + Abilities[Gundog.Build]) * Gundog.DurabilityPerPoint
            + Arts.Count(pick => pick.ArtId == Gundog.ToughnessArt) * Gundog.ToughnessDurability;

        /// <summary>이동력 = 민첩 + 〈운동〉 level.</summary>
        public int Movement => Abilities[Gundog.Agility] + SkillLevels[Gundog.AthleticsSkill];

        /// <summary>Main-class modifier plus sub-class modifier, per skill family. Zero when the sheet has no class.</summary>
        public IReadOnlyDictionary<string, int> ClassModifiers()
        {
            var result = Gundog.Families.ToDictionary(family => family.FamilyId, family => 0);
            if (!HasClass)
            {
                return result;
            }

            var main = Gundog.FindClass(MainClass);
            var sub = Gundog.FindClass(SubClass);
            for (var index = 0; index < Gundog.Families.Count; index++)
            {
                result[Gundog.Families[index].FamilyId] = main.MainModifiers[index] + sub.SubModifiers[index];
            }

            return result;
        }

        /// <summary>The family's 기초수정: its abilities times their weights.</summary>
        public int BaseModifier(string familyId) =>
            Gundog.FindFamily(familyId).Formula.Sum(term => Abilities[term.Ability] * term.Weight);

        /// <summary>The rate an unlearned skill of the family rolls at: class modifiers + base modifier.</summary>
        public int BasePercent(string familyId) => ClassModifiers()[familyId] + BaseModifier(familyId);

        /// <summary>
        /// Highest level a skill may reach: 5, or the lowest ability in its family's formula when that is below 5.
        /// </summary>
        public int SkillLevelCap(string skillId) => LevelCap(Abilities, Gundog.FindSkill(skillId));

        /// <summary>The rate lost on this skill as a specialty of a class the sheet does not have (0 otherwise).</summary>
        public int SpecialtyPenalty(string skillId)
        {
            var skill = Gundog.FindSkill(skillId);
            if (!skill.IsSpecialty || MainClass == skill.SpecialtyClass || SubClass == skill.SpecialtyClass)
            {
                return 0;
            }

            var apprentice = Arts.Any(pick => pick.ArtId == Gundog.ApprenticeArt && pick.Choice == skillId);
            return apprentice ? Gundog.ApprenticePenalty : Gundog.SpecialtyPenalty;
        }

        /// <summary>The skill's success rate: base percent + 10 × level − any specialty penalty.</summary>
        public int SkillValue(string skillId)
        {
            var skill = Gundog.FindSkill(skillId) ?? throw new ValidationException("Unknown skill: " + skillId);
            return BasePercent(skill.FamilyId) + Gundog.SkillLevelPercent * SkillLevels[skillId]
                - SpecialtyPenalty(skillId);
        }

        /// <summary>How many of the arts count toward the main class, the sub class, and the common arts.</summary>
        public (int Main, int Sub, int Common) ArtSlots() => CountSlots(Arts);

        internal static int LevelCap(IReadOnlyDictionary<string, int> abilities, GundogSkill skill)
        {
            var lowest = Gundog.FindFamily(skill.FamilyId).Formula.Min(term => abilities[term.Ability]);
            return Math.Min(Gundog.SkillLevelMax, lowest);
        }

        private (int Main, int Sub, int Common) CountSlots(IEnumerable<GundogArtPick> arts)
        {
            int main = 0, sub = 0, common = 0;
            foreach (var pick in arts)
            {
                var art = Gundog.FindArt(pick.ArtId);
                if (art.IsCommon)
                {
                    common++;
                }
                else if (art.ClassId == MainClass)
                {
                    main++;
                }
                else
                {
                    sub++;
                }
            }

            return (main, sub, common);
        }

        private IReadOnlyList<GundogArtPick> CheckArts(List<GundogArtPick> chosen)
        {
            var seen = new HashSet<GundogArtPick>();
            foreach (var pick in chosen)
            {
                var art = Gundog.FindArt(pick.ArtId) ?? throw new ValidationException("Unknown class art: " + pick.ArtId);
                if (!art.IsCommon && art.ClassId != MainClass && art.ClassId != SubClass)
                {
                    throw new ValidationException("That class art does not belong to the chosen classes.");
                }

                CheckChoice(art, pick.Choice);
                if (!seen.Add(pick) || (art.Once && chosen.Count(other => other.ArtId == art.ArtId) > 1))
                {
                    throw new ValidationException($"{art.Name} is already taken" +
                        (art.Choice == GundogArtChoice.None || art.Once ? "." : " for that choice."));
                }
            }

            if (chosen.Count > ArtLimit)
            {
                throw new ValidationException(ExtraArts == 0
                    ? $"A new character takes at most {Gundog.CreationArts} arts."
                    : $"At most {ArtLimit} arts: {Gundog.CreationArts} from creation and {ExtraArts} learned with XP.");
            }

            // Arts past the 3 main + 2 sub split must each be paid for with an XP-learned slot.
            var slots = CountSlots(chosen);
            var overSplit = MainClass == SubClass
                ? 0
                : Math.Max(0, slots.Main - Gundog.CreationMainArts) + Math.Max(0, slots.Sub - Gundog.CreationSubArts);
            if (overSplit > ExtraArts)
            {
                throw new ValidationException(
                    $"Take at most {Gundog.CreationMainArts} main-class arts and {Gundog.CreationSubArts} sub-class arts" +
                    (ExtraArts > 0 ? $", plus {ExtraArts} learned with XP." : "."));
            }

            return chosen;
        }

        private static void CheckChoice(GundogArt art, string choice)
        {
            switch (art.Choice)
            {
                case GundogArtChoice.None:
                    if (choice.Length > 0)
                    {
                        throw new ValidationException($"{art.Name} does not designate anything.");
                    }

                    break;
                case GundogArtChoice.Skill:
                    if (Gundog.FindSkill(choice) == null)
                    {
                        throw new ValidationException($"{art.Name} needs a skill.");
                    }

                    break;
                case GundogArtChoice.SpecialtySkill:
                    if (Gundog.FindSkill(choice)?.IsSpecialty != true)
                    {
                        throw new ValidationException($"{art.Name} needs a class specialty skill.");
                    }

                    break;
                case GundogArtChoice.Weapon:
                    Validate.Text(choice, $"{art.Name} weapon", Gundog.MaxLineLength);
                    break;
            }
        }

        private IReadOnlyDictionary<string, int> CheckSkillLevels(IReadOnlyDictionary<string, int> levels)
        {
            levels = levels ?? new Dictionary<string, int>();
            foreach (var key in levels.Keys)
            {
                if (Gundog.FindSkill(key) == null)
                {
                    throw new ValidationException("Unknown skill: " + key);
                }
            }

            return Gundog.Skills.ToDictionary(skill => skill.SkillId, skill =>
            {
                var level = levels.TryGetValue(skill.SkillId, out var value) ? value : 0;
                var cap = LevelCap(Abilities, skill);
                if (level < 0 || level > cap)
                {
                    throw new ValidationException($"{skill.Name} level must be 0-{cap}.");
                }

                return level;
            });
        }

        private static IReadOnlyDictionary<string, int> CheckAbilities(IReadOnlyDictionary<string, int> abilities)
        {
            var expected = Gundog.Abilities.Select(stat => stat.StatId);
            if (abilities == null || !new HashSet<string>(abilities.Keys).SetEquals(expected))
            {
                throw new ValidationException("Gundog abilities must be: " + string.Join(", ", expected) + ".");
            }

            var result = Gundog.Abilities.ToDictionary(stat => stat.StatId,
                stat => Validate.Integer(abilities[stat.StatId], stat.Name, Gundog.AbilityMin, Gundog.AbilityMax));
            var band = Gundog.BuildRange(result[Gundog.Strength]);
            if (result[Gundog.Build] < band.Min || result[Gundog.Build] > band.Max)
            {
                throw new ValidationException($"Build must be {band.Min}-{band.Max} with Strength {result[Gundog.Strength]}.");
            }

            return result;
        }
    }
}
