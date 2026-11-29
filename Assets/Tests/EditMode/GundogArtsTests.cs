using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>Class and common arts in rulebook fights: once per mission, saved for pressing fights, and worth having.</summary>
    public sealed class GundogArtsTests
    {
        private static readonly string Member = new string('2', 32);

        private static readonly string[] ShooterArts = { "assault-5", "assault-7", "assault-8", "sniper-5", "sniper-2" };

        private static GundogSheet Veteran(IEnumerable<string> arts) =>
            new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 8), "assault", "sniper",
                arts?.Select(id => new GundogArtPick(id)),
                new Dictionary<string, int> { ["rifle"] = 5, ["tactics"] = 3, ["toughness"] = 3 },
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");

        private static Fighter Armed(GearData gear, GundogSheet sheet, IEnumerable<string> used = null)
        {
            var weapon = gear.Weapons.Values.First(entry => entry.WeaponClass == "assault-rifle"
                && gear.Ammo.Values.Any(ammo => ammo.Caliber == entry.Caliber));
            var round = gear.Ammo.Values.First(ammo => ammo.Caliber == weapon.Caliber);
            var parts = CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value);
            return new Fighter(Member, "Vet", parts, parts, new Dictionary<string, string[]>(), weapon, round,
                new Dictionary<string, int>(), 0, false, false, false, sheet, 0, used);
        }

        private static (List<Fighter> Party, EncounterResult Result) Fight(Fighter fighter, Enemy enemy, int seed) =>
            CombatRules.ResolveEncounter(new[] { fighter }, enemy, "medium", PythonRandom.Seed(seed), CombatLoader.Load());

        [Test]
        public void ArtsComeOutAgainstABossAndStaySpentForTheRestOfTheMission()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var boss = Enemy.FromMob(gear.Mobs["bossKnight"]);
            var first = Fight(Armed(gear, Veteran(ShooterArts)), boss, 1);

            Assert.IsNotEmpty(first.Result.Arts, "a boss is a pressing fight");
            var spent = first.Party.Single().ArtsUsed;
            Assert.IsNotEmpty(spent);
            StringAssert.Contains("arts:", first.Result.Summary());

            for (var seed = 2; seed <= 20; seed++)
            {
                var again = Fight(Armed(gear, Veteran(ShooterArts), spent), boss, seed);
                foreach (var key in spent)
                {
                    var name = Gundog.FindArt(key).Name;
                    Assert.IsFalse(again.Result.Arts.Any(note => note.Contains(name)), $"{name} is once per mission");
                }
            }
        }

        [Test]
        public void AnEasyScavFightSpendsNothing()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var combat = CombatLoader.Load();
            var clean = 0;
            for (var seed = 1; seed <= 60; seed++)
            {
                var fight = Fight(Armed(gear, Veteran(ShooterArts)), Enemy.Scav(combat), seed);
                if (fight.Result.Damage.Count == 0)
                {
                    clean++;
                    Assert.IsEmpty(fight.Result.Arts, $"seed {seed}: nobody got hurt, so nothing was pressing");
                }
            }

            Assert.Greater(clean, 0);
        }

        [Test]
        public void ArtsWinMoreFightsAgainstABoss()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var boss = Enemy.FromMob(gear.Mobs["bossKnight"]);
            int with = 0, without = 0;
            for (var seed = 1; seed <= 100; seed++)
            {
                with += Fight(Armed(gear, Veteran(ShooterArts)), boss, seed).Result.Won ? 1 : 0;
                without += Fight(Armed(gear, Veteran(null)), boss, seed).Result.Won ? 1 : 0;
            }

            Assert.Greater(with, without);
        }

        [Test]
        public void MastersNamesAWeaponClass()
        {
            var pick = new GundogArtPick("grappler-8", "assault-rifle");
            Assert.AreEqual("grappler-8:assault-rifle", pick.Key);
            Assert.AreEqual("Assault rifle", Gundog.WeaponChoiceName("assault-rifle"));
            Assert.AreEqual("free text", Gundog.WeaponChoiceName("free text"), "older free-text choices still show");
        }

        [Test]
        public void CapacityUpWidensTheCpFrame()
        {
            var plain = Veteran(null);
            var wide = Veteran(new[] { GundogCarry.CapacityUpArt });
            Assert.AreEqual((4, 7), GundogCarry.Shape(plain));
            Assert.AreEqual((5, 8), GundogCarry.Shape(wide));
            Assert.AreEqual(40, GundogCarry.Frame(wide));
        }

        [Test]
        public void ProcurementArtsHelpAcquisition()
        {
            var levels = new Dictionary<string, int> { ["procurement"] = 2 };
            GundogSheet Commander(params string[] arts) =>
                new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 6), "commander", "operator",
                    arts.Select(id => new GundogArtPick(id)), levels,
                    Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");

            var plain = Commander();
            Assert.AreEqual(plain.SkillValue("procurement") + 20, GundogAcquisition.Rate(Commander("commander-5")));
            Assert.AreEqual(plain.SkillValue("procurement") + 20,
                GundogAcquisition.Rate(Commander("commander-5", "operator-6")), "the two +20s do not stack");

            var shortBy2 = DualRoll.FromDigits(4, 3, 90, 2); // achievement 9, needs 11
            Assert.AreEqual(7, GundogAcquisition.AchievementBonus(Commander("commander-4"), shortBy2, 11));
            Assert.AreEqual(0, GundogAcquisition.AchievementBonus(plain, shortBy2, 11));
            Assert.AreEqual(0, GundogAcquisition.AchievementBonus(Commander("commander-4"), shortBy2, 20), "+7 is not enough");
        }

        [Test]
        public void SpentArtsSurviveTheExpeditionFileAndOldFilesHaveNone()
        {
            var route = new Route("n0", new Dictionary<string, RouteNode>
            {
                ["n0"] = new RouteNode("n0", "start", 0, 0.5, new[] { "n1" }, false, null, null),
                ["n1"] = new RouteNode("n1", "exit", 1, 0.5, new string[0], false, null, null),
            });
            var expedition = ExpeditionRules.Create("customs", false, new[] { Member }, 1_000, ExpeditionModes.Direct,
                route, PythonRandom.Seed(1), "outer", null);
            var spent = expedition.With(artsUsed: new Dictionary<string, IReadOnlyList<string>>
            {
                [Member] = new[] { "assault-5", "grappler-8:unarmed" },
            });

            var json = ExpeditionSerializer.ToJson(spent);
            var back = ExpeditionSerializer.FromJson(json);
            CollectionAssert.AreEqual(new[] { "assault-5", "grappler-8:unarmed" }, back.ArtsUsed[Member]);

            json["schema_version"] = 5;
            json.Remove("arts_used");
            Assert.AreEqual(0, ExpeditionSerializer.FromJson(json).ArtsUsed.Count);
        }
    }
}
