using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>The GM table: point-map distance, attacks by the rulebook, rounds, free dice, settling and saving.</summary>
    public sealed class GmSessionTests
    {
        private static int _next = 1;
        private static string NewId() => (0x90000 + _next++).ToString("x32");

        private static GundogFightNumbers Rules => CombatLoader.Load().Rulebook;

        private static GmSession Table(params SessionToken[] tokens) =>
            GmSession.Create(NewId(), "Test").With(tokens: tokens);

        private static SessionToken Shooter(int x, int y, string side = SessionToken.Party) =>
            GmRules.Npc(NewId(), "Shooter", 4, "assault-rifle", "Caliber556x45NATO", 0, 20, x, y, side);

        private static SessionToken Dummy(int x, int y, int durability = 40) =>
            GmRules.Npc(NewId(), "Dummy", 2, null, null, 0, durability, x, y);

        private static GundogSheet NoSheet(SessionToken token) => null;

        [Test]
        public void DistanceIsCountedInTwoMetreSquaresWithoutDiagonals()
        {
            var a = Dummy(0, 0);
            var b = Dummy(3, 4);
            var table = Table(a, b);
            Assert.AreEqual(7, GmRules.Squares(a, b));
            Assert.AreEqual(14, GmRules.Meters(table, a, b));

            Assert.AreEqual("point_blank", GmRules.Band(4));
            Assert.AreEqual("close", GmRules.Band(6));
            Assert.AreEqual("medium", GmRules.Band(26));
            Assert.AreEqual("long", GmRules.Band(52));
            Assert.IsNull(GmRules.Band(202));

            Assert.AreEqual(4, GmRules.MoveMeters(7, MoveMethod.Careful));
            Assert.AreEqual(7, GmRules.MoveMeters(7, MoveMethod.Normal));
            Assert.AreEqual(34, GmRules.MoveMeters(7, MoveMethod.Full));
        }

        [Test]
        public void AnAttackHurtsTheTargetAndCoverMakesItHarder()
        {
            int open = 0, covered = 0;
            for (var seed = 1; seed <= 200; seed++)
            {
                var shooter = Shooter(0, 0);
                var target = Dummy(10, 0, 99);
                var table = Table(shooter, target);
                var after = GmRules.Attack(table, shooter.TokenId, target.TokenId, NoSheet, Rules, PythonRandom.Seed(seed));
                open += target.Durability - after.Token(target.TokenId).Durability;
                Assert.Greater(after.Log.Count, table.Log.Count, "the attack is written to the log");

                var walled = table.With(terrain: new Dictionary<string, CellTerrain> { [GmRules.Key(10, 0)] = CellTerrain.Cover });
                var behind = GmRules.Attack(walled, shooter.TokenId, target.TokenId, NoSheet, Rules, PythonRandom.Seed(seed));
                covered += target.Durability - behind.Token(target.TokenId).Durability;
            }

            Assert.Greater(open, 0);
            Assert.Less(covered, open, "−20% into cover");
        }

        [Test]
        public void BareHandsReachOnlyTheNextSquareAndRangeHasALimit()
        {
            var fists = GmRules.Npc(NewId(), "Brawler", 3, null, null, 0, 20, 0, 0, SessionToken.Party);
            var far = Dummy(2, 0);
            Assert.Throws<ValidationException>(() =>
                GmRules.Attack(Table(fists, far), fists.TokenId, far.TokenId, NoSheet, Rules, PythonRandom.Seed(1)));

            var near = Dummy(1, 0);
            Assert.DoesNotThrow(() =>
                GmRules.Attack(Table(fists, near), fists.TokenId, near.TokenId, NoSheet, Rules, PythonRandom.Seed(1)));

            var pistol = GmRules.Npc(NewId(), "Pistol", 3, "pistol", "Caliber9x19PARA", 0, 20, 0, 0, SessionToken.Party);
            var distant = Dummy(30, 0);
            Assert.Throws<ValidationException>(() =>
                GmRules.Attack(Table(pistol, distant), pistol.TokenId, distant.TokenId, NoSheet, Rules, PythonRandom.Seed(1)),
                "a pistol cannot reach 60 m (long)");
        }

        [Test]
        public void TheNextRoundBleedsAndRunsTheLethalCheck()
        {
            var bleeding = Dummy(0, 0, 20).With(bleeds: new[] { "1D6" });
            var dying = Dummy(1, 0, 20).With(durability: -30, unconscious: true);
            var table = Table(bleeding, dying);

            var after = GmRules.NextRound(table, NoSheet, Rules, PythonRandom.Seed(4));
            Assert.AreEqual(1, after.Round);
            Assert.Less(after.Token(bleeding.TokenId).Durability, 20);
            Assert.IsTrue(after.Token(dying.TokenId).Dead, "2D9 can never reach 30");
        }

        [Test]
        public void FreeDiceAndPenaltyTablesRoll()
        {
            var random = PythonRandom.Seed(2);
            StringAssert.Contains("= ", GmRules.Roll("2D6+3", random));
            StringAssert.Contains("1D100<=50", GmRules.Roll("1d100<=50", random));
            StringAssert.Contains("Dice: 1D9", GmRules.Roll("1D9", random));
            Assert.Throws<ValidationException>(() => GmRules.Roll("roll some dice", random));
            StringAssert.StartsWith("SDPT+5: ", GmRules.RollPenaltyTable("SDPT", Rules.ShootingPenalty, 5, random));
        }

        [Test]
        public void SettlingBringsADownedCharacterBackAndPaysThem()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var profile = Profile.CreateNew(NewId(), "Casualty");
            var parts = profile.BodyParts.ToDictionary(pair => pair.Key, pair => pair.Value);
            parts["thorax"] = 0;
            var downed = profile.With(status: CharacterSheet.Downed, bodyParts: parts);

            var token = GmRules.FromProfile(downed, gear, Rules, NewId(), 0, 0);
            Assert.AreEqual(0, token.Durability, "a downed character comes to the table down");
            var patched = token.With(durability: token.MaxDurability / 2, unconscious: false);

            var back = GmRules.Settle(downed, patched, CharacterSheet.Active, 2, 15000);
            Assert.AreEqual(CharacterSheet.Active, back.Status);
            Assert.IsTrue(back.BodyParts["head"] > 0 && back.BodyParts["thorax"] > 0);
            Assert.AreEqual(downed.Money + 15000, back.Money);
            Assert.AreEqual(2, back.Gundog.Experience);

            var still = GmRules.Settle(downed, token, CharacterSheet.Downed, 0, 0);
            Assert.AreEqual(CharacterSheet.Downed, still.Status);
            Assert.AreEqual(0, still.BodyParts["thorax"]);
            Assert.Throws<ValidationException>(() => GmRules.Settle(downed, token, CharacterSheet.OnExpedition, 0, 0));
        }

        [Test]
        public void ASessionSurvivesASaveAndALoad()
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "safehouse-gm-" + NewId());
            try
            {
                var table = Table(Shooter(1, 2), Dummy(5, 5).With(bleeds: new[] { "2D6" }, dazed: true))
                    .With(terrain: new Dictionary<string, CellTerrain>
                    {
                        [GmRules.Key(3, 3)] = CellTerrain.Wall,
                        [GmRules.Key(4, 3)] = CellTerrain.Cover,
                    }, round: 3)
                    .Note("A line.");
                var repository = new GmSessionRepository(folder);
                repository.Save(table);

                var back = repository.Load(table.SessionId);
                Assert.AreEqual(table.Title, back.Title);
                Assert.AreEqual(3, back.Round);
                Assert.AreEqual(CellTerrain.Wall, back.TerrainAt(3, 3));
                Assert.AreEqual(CellTerrain.Cover, back.TerrainAt(4, 3));
                Assert.AreEqual(2, back.Tokens.Count);
                var dummy = back.Tokens.Single(token => token.Name == "Dummy");
                CollectionAssert.AreEqual(new[] { "2D6" }, dummy.Bleeds);
                Assert.IsTrue(dummy.Dazed);
                Assert.AreEqual(table.Log, back.Log);
                Assert.AreEqual(1, repository.List().Count);
            }
            finally
            {
                if (System.IO.Directory.Exists(folder))
                {
                    System.IO.Directory.Delete(folder, true);
                }
            }
        }
    }
}
