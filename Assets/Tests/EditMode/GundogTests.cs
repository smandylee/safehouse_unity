using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    public sealed class GundogTests
    {
        // ---- the rulebook's vocabulary ----

        [Test]
        public void TheBookHasEightAbilitiesSevenFamiliesThirtySkillsAndSeventyFourArts()
        {
            CollectionAssert.AreEqual(new[] { "STR", "DEX", "AGI", "INT", "SEN", "CHA", "BLD", "LKS" },
                Gundog.Abilities.Select(stat => stat.Short).ToArray());
            CollectionAssert.AreEqual(
                new[] { "Shooting", "Melee", "Athletics", "Perception", "Negotiation", "Education", "Technique" },
                Gundog.Families.Select(family => family.Name).ToArray());
            Assert.AreEqual(30, Gundog.Skills.Count);
            CollectionAssert.AreEqual(new[] { 5, 4, 3, 3, 3, 6, 6 },
                Gundog.Families.Select(family => Gundog.Skills.Count(skill => skill.FamilyId == family.FamilyId)).ToArray());
            Assert.IsTrue(Gundog.Classes.All(entry => entry.Arts.Count == 8));
            Assert.AreEqual(10, Gundog.CommonArts.Count);
            Assert.AreEqual(74, Gundog.AllArts.Select(art => art.ArtId).Distinct().Count());
        }

        [Test]
        public void SpecialtySkillsBelongToTheirClasses()
        {
            var specialty = Gundog.Skills.Where(skill => skill.IsSpecialty)
                .ToDictionary(skill => skill.SkillId, skill => skill.SpecialtyClass);

            CollectionAssert.AreEquivalent(new Dictionary<string, string>
            {
                ["info_processing"] = "operator", ["comms"] = "operator",
                ["mechanics"] = "mechanic", ["explosives"] = "mechanic", ["medicine"] = "medic",
            }, specialty);
        }

        [Test]
        public void BuildMustSitInsideStrengthsBand()
        {
            Assert.AreEqual((1, 3), Gundog.BuildRange(1));
            Assert.AreEqual((3, 7), Gundog.BuildRange(5));
            Assert.AreEqual((8, 10), Gundog.BuildRange(10));
            Assert.Throws<ValidationException>(() => Sheet(abilities: Abilities(muscle: 5, build: 8)));
            Assert.DoesNotThrow(() => Sheet(abilities: Abilities(muscle: 7, build: 9)));
        }

        // ---- skill values ----

        [Test]
        public void ClassModifiersAddTheMainRowToTheSubRow()
        {
            var sheet = Sheet("assault", "scout");

            Assert.AreEqual(40, sheet.ClassModifiers()["shooting"]);
            Assert.AreEqual(35, sheet.ClassModifiers()["athletics"]);
            Assert.AreEqual(30, sheet.ClassModifiers()["perception"]);
            Assert.AreEqual(0, GundogSheet.Blank.ClassModifiers()["shooting"]);
            Assert.AreEqual(50, Sheet("assault", "assault").ClassModifiers()["shooting"]);
        }

        [Test]
        public void ASkillIsClassModifiersPlusTheAbilityFormulaPlusTenPerLevel()
        {
            // 사격계 = 근력 + 재주 + 지력 + 감각 = 7 + 8 + 5 + 6 = 26; assault/scout 40 → base 66; LV 2 → 86.
            var abilities = Abilities(muscle: 7, finesse: 8, sense: 6);
            var sheet = Sheet("assault", "scout", abilities: abilities, levels: new Dictionary<string, int> { ["rifle"] = 2 });

            Assert.AreEqual(26, sheet.BaseModifier("shooting"));
            Assert.AreEqual(66, sheet.BasePercent("shooting"));
            Assert.AreEqual(86, sheet.SkillValue("rifle"));
            Assert.AreEqual(66, sheet.SkillValue("handgun"), "an unlearned skill rolls at the base percent");
            // 격투계 = 근력 × 3 + 민첩 = 21 + 5; assault 20 + scout 10.
            Assert.AreEqual(56, sheet.SkillValue("martial_arts"));
        }

        [Test]
        public void SpecialtySkillsCostFiftyWithoutTheClassAndTwentyWithApprentice()
        {
            var outsider = Sheet("assault", "scout");
            var medic = Sheet("medic", "scout");
            var apprentice = Sheet("assault", "scout", new GundogArtPick("common-2", "medicine"));

            Assert.AreEqual(outsider.BasePercent("technique") - 50, outsider.SkillValue("medicine"));
            Assert.AreEqual(medic.BasePercent("technique"), medic.SkillValue("medicine"));
            Assert.AreEqual(apprentice.BasePercent("technique") - 20, apprentice.SkillValue("medicine"));
            Assert.AreEqual(apprentice.BasePercent("technique") - 50, apprentice.SkillValue("comms"));
        }

        [Test]
        public void SkillLevelsStopAtFiveOrTheLowestFormulaAbility()
        {
            var lowSense = Abilities(sense: 3);

            Assert.AreEqual(3, Sheet(abilities: lowSense).SkillLevelCap("rifle"));
            Assert.AreEqual(5, Sheet(abilities: lowSense).SkillLevelCap("martial_arts"));
            Assert.Throws<ValidationException>(() =>
                Sheet(abilities: lowSense, levels: new Dictionary<string, int> { ["rifle"] = 4 }));
            Assert.Throws<ValidationException>(() =>
                Sheet(levels: new Dictionary<string, int> { ["rifle"] = 6 }));
            Assert.Throws<ValidationException>(() =>
                Sheet(levels: new Dictionary<string, int> { ["laser"] = 1 }));
        }

        // ---- derived stats ----

        [Test]
        public void DurabilityAndMovementAreDerived()
        {
            var sheet = Sheet("assault", "scout", new[] { new GundogArtPick("common-7") },
                Abilities(muscle: 7, build: 6, agility: 8), new Dictionary<string, int> { ["athletics"] = 2 });

            Assert.AreEqual((7 + 6) * 3 + 5, sheet.Durability);
            Assert.AreEqual(8 + 2, sheet.Movement);
            Assert.AreEqual(30, GundogSheet.Blank.Durability);
            Assert.AreEqual(5, GundogSheet.Blank.Movement);
        }

        // ---- arts ----

        [Test]
        public void ANewCharacterTakesThreeMainArtsAndTwoSubArts()
        {
            Assert.DoesNotThrow(() => Sheet("assault", "scout",
                Picks("assault-1", "assault-5", "assault-8", "scout-1", "scout-7")));
            Assert.Throws<ValidationException>(() => Sheet("assault", "scout",
                Picks("assault-1", "assault-5", "assault-8", "assault-2")));
            Assert.Throws<ValidationException>(() => Sheet("assault", "scout",
                Picks("scout-1", "scout-2", "scout-3")));
            Assert.Throws<ValidationException>(() => Sheet("assault", "scout",
                Picks("assault-1", "assault-2", "common-1", "common-3", "common-4", "common-6")));
        }

        [Test]
        public void CommonArtsFillEitherSlot()
        {
            var sheet = Sheet("assault", "scout", Picks("assault-1", "common-1", "common-3", "common-4", "scout-1"));

            Assert.AreEqual((1, 1, 3), sheet.ArtSlots());
        }

        [Test]
        public void TheSameClassCanBeBothMainAndSub()
        {
            Assert.DoesNotThrow(() => Sheet("assault", "assault",
                Picks("assault-1", "assault-2", "assault-3", "assault-4", "assault-5")));
            Assert.Throws<ValidationException>(() => Sheet("assault", "assault", Picks("medic-1")));
        }

        [Test]
        public void AnArtRepeatsOnlyWithADifferentChoice()
        {
            Assert.DoesNotThrow(() => Sheet("grappler", "scout",
                new GundogArtPick("grappler-8", "나이프"), new GundogArtPick("grappler-8", "격투(타)")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout",
                new GundogArtPick("grappler-8", "나이프"), new GundogArtPick("grappler-8", "나이프")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", Picks("grappler-1", "grappler-1")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", Picks("common-5", "common-5")));
        }

        [Test]
        public void ChoiceArtsNeedTheRightKindOfChoice()
        {
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", Picks("grappler-8")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", new GundogArtPick("common-2", "rifle")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", new GundogArtPick("common-10", "laser")));
            Assert.Throws<ValidationException>(() => Sheet("grappler", "scout", new GundogArtPick("grappler-1", "x")));
            Assert.DoesNotThrow(() => Sheet("grappler", "scout", new GundogArtPick("common-10", "rifle")));
        }

        // ---- the save ----

        [Test]
        public void ASheetRoundTripsThroughTheSave()
        {
            var sheet = new GundogSheet(Abilities(muscle: 8, build: 7), "sniper", "operator",
                new[] { new GundogArtPick("sniper-1"), new GundogArtPick("common-10", "sniping") },
                new Dictionary<string, int> { ["sniping"] = 3, ["athletics"] = 1 },
                new[] { "군 경력", "", "", "", "" }, 4, "상병", "한국어", "저격수", "");
            var profile = Profile.CreateNew("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "이승무", bio: EmptyBio(), gundog: sheet);

            var back = ProfileSerializer.FromJson(ProfileSerializer.Parse(
                System.Text.Encoding.UTF8.GetString(ProfileSerializer.Serialize(profile))));

            Assert.AreEqual(8, back.Gundog.Abilities["muscle"]);
            Assert.AreEqual("sniper", back.Gundog.MainClass);
            Assert.AreEqual("operator", back.Gundog.SubClass);
            CollectionAssert.AreEqual(sheet.Arts.ToArray(), back.Gundog.Arts.ToArray());
            Assert.AreEqual(3, back.Gundog.SkillLevels["sniping"]);
            Assert.AreEqual(0, back.Gundog.SkillLevels["rifle"]);
            Assert.AreEqual(4, back.Gundog.RewardPoints);
            Assert.AreEqual(sheet.Durability, back.Gundog.Durability);
            Assert.AreEqual("상병", back.Gundog.Rank);
            Assert.AreEqual("저격수", back.Gundog.Occupation);
        }

        [Test]
        public void ASchemaElevenSheetMovesToTheRulebookAbilitiesAndArtSlots()
        {
            var profile = Profile.CreateNew("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Old", bio: EmptyBio());
            var raw = JObject.Parse(System.Text.Encoding.UTF8.GetString(ProfileSerializer.Serialize(profile)));
            raw["schema_version"] = 11;
            raw["gundog"] = new JObject
            {
                ["abilities"] = new JObject
                {
                    ["muscle"] = 4, ["finesse"] = 6, ["agility"] = 5, ["sense"] = 5, ["perception"] = 8,
                    ["charm"] = 5, ["build"] = 9, ["humanity"] = 3,
                },
                ["main_class"] = "assault",
                ["sub_class"] = "scout",
                ["arts"] = new JArray("assault-1", "assault-2", "assault-3", "assault-4", "scout-1", "scout-2", "scout-3"),
                ["career"] = new JArray("", "", "", "", ""),
                ["reward_points"] = 2,
                ["movement"] = 9,
                ["durability"] = 48,
                ["rank"] = "",
                ["language"] = "",
                ["occupation"] = "",
                ["era"] = "",
            };

            var back = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(raw));

            Assert.AreEqual(8, back.Gundog.Abilities["intellect"], "지각 becomes 지력");
            Assert.AreEqual(3, back.Gundog.Abilities["looks"], "인간 becomes 외견");
            Assert.AreEqual(6, back.Gundog.Abilities["build"], "체격 9 is pulled into 근력 4's band 2-6");
            CollectionAssert.AreEqual(Picks("assault-1", "assault-2", "assault-3", "scout-1", "scout-2"),
                back.Gundog.Arts.ToArray());
            Assert.AreEqual((4 + 6) * 3, back.Gundog.Durability);
        }

        private static GundogArtPick[] Picks(params string[] ids) => ids.Select(id => new GundogArtPick(id)).ToArray();

        private static Dictionary<string, int> Abilities(int muscle = 5, int finesse = 5, int agility = 5,
            int sense = 5, int build = 5) =>
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat =>
                stat.StatId == "muscle" ? muscle : stat.StatId == "finesse" ? finesse
                : stat.StatId == "agility" ? agility : stat.StatId == "sense" ? sense
                : stat.StatId == "build" ? build : Gundog.AbilityDefault);

        private static GundogSheet Sheet(string main, string sub, params GundogArtPick[] arts) =>
            Sheet(main, sub, arts, null, null);

        private static GundogSheet Sheet(string main = "", string sub = "", IEnumerable<GundogArtPick> arts = null,
            Dictionary<string, int> abilities = null, Dictionary<string, int> levels = null) =>
            new GundogSheet(abilities ?? Abilities(), main, sub, arts, levels,
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");

        private static Dictionary<string, string> EmptyBio() =>
            CharacterSheet.BioFields.ToDictionary(field => field, field => "");
    }
}
