using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>
    /// The Gundog sheet's pull on an expedition fight (gundog_combat.json), kill tracking on expeditions, and
    /// quest kill objectives. All Unity-only: a blank sheet must still fight exactly as the Python rules do.
    /// </summary>
    public sealed class GundogCombatTests
    {
        private static int _next = 1;
        private static string NewId() => (0x70000 + _next++).ToString("x32");

        private static GundogCombatNumbers Tuning() => CombatLoader.Load().Gundog;

        private static GundogSheet Sheet(string main, string sub, int finesse = 5, int build = 5, int muscle = 5) =>
            new GundogSheet(
                Gundog.Abilities.ToDictionary(stat => stat.StatId, stat =>
                    stat.StatId == "finesse" ? finesse : stat.StatId == "build" ? build
                    : stat.StatId == "muscle" ? muscle : Gundog.AbilityDefault),
                main, sub, null, Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, 0, 0, "", "", "", "");

        // ---- the sheet's percents ----

        [Test]
        public void TheShippedTuningLoads()
        {
            Assert.IsNotNull(Tuning(), "gundog_combat.json is part of CombatLoader.Load()");
        }

        [Test]
        public void ABlankSheetChangesNothing()
        {
            var tuning = Tuning();
            var blank = GundogSheet.Blank;

            Assert.AreEqual(100, GundogCombatRules.FirepowerPercent(blank, true, tuning));
            Assert.AreEqual(100, GundogCombatRules.FirepowerPercent(blank, false, tuning));
            Assert.AreEqual(100, GundogCombatRules.DamageTakenPercent(blank, tuning));
            Assert.AreEqual(100, GundogCombatRules.HealPercent(blank, tuning));
            CollectionAssert.IsEmpty(GundogCombatRules.Describe(blank, tuning));
        }

        [Test]
        public void ShootingSkillAndFinesseRaiseArmedFirepower()
        {
            // assault main 30 shooting + scout sub 10 = 40 skill points: +20%; finesse 8 is 3 over: +9%.
            var sheet = Sheet("assault", "scout", finesse: 8);

            Assert.AreEqual(129, GundogCombatRules.FirepowerPercent(sheet, true, Tuning()));
        }

        [Test]
        public void BareHandsUseMeleeSkillAndMuscleInstead()
        {
            // grappler main 30 melee + assault sub 15 = 45: +22%; muscle 3 is 2 under: -6%.
            var sheet = Sheet("grappler", "assault", muscle: 3);

            Assert.AreEqual(116, GundogCombatRules.FirepowerPercent(sheet, false, Tuning()));
        }

        [Test]
        public void AHeavierBuildTakesLessDamageAndALighterOneMore()
        {
            Assert.AreEqual(88, GundogCombatRules.DamageTakenPercent(Sheet("assault", "scout", build: 9), Tuning()));
            Assert.AreEqual(109, GundogCombatRules.DamageTakenPercent(Sheet("assault", "scout", build: 2), Tuning()));
        }

        [Test]
        public void TechniqueSkillStretchesMeds()
        {
            // medic main 30 technique + mechanic sub 20 = 50: +50%.
            Assert.AreEqual(150, GundogCombatRules.HealPercent(Sheet("medic", "mechanic"), Tuning()));
        }

        [Test]
        public void EveryPercentStaysInsideTheTunedBounds()
        {
            var tight = new GundogCombatNumbers(1, 20, 20, 1, 90, 110);
            var extreme = Sheet("assault", "sniper", finesse: 10, build: 1);

            Assert.AreEqual(110, GundogCombatRules.FirepowerPercent(extreme, true, tight));
            Assert.AreEqual(110, GundogCombatRules.DamageTakenPercent(extreme, tight));
        }

        [Test]
        public void BuildFighterCarriesTheSheetOnlyWhenTuningIsGiven()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var trained = Profile.CreateNew(NewId(), "Trained").With(gundog: Sheet("grappler", "assault", build: 9));

            var plain = ExpeditionRules.BuildFighter(trained, gear);
            var tuned = ExpeditionRules.BuildFighter(trained, gear, CombatLoader.Load());

            Assert.AreEqual(100, plain.FirepowerPercent);
            Assert.AreEqual(100, plain.DamageTakenPercent);
            Assert.Greater(tuned.FirepowerPercent, 100, "bare-handed grappler");
            Assert.AreEqual(88, tuned.DamageTakenPercent);
            Assert.AreEqual(tuned.FirepowerPercent, tuned.Copy().FirepowerPercent, "a copy keeps the sheet");
        }

        [Test]
        public void ABlankSheetPlaysASimulatedZoneExactlyAsBefore()
        {
            var world = World();
            var profile = Profile.CreateNew(NewId(), "Blank");
            for (var seed = 1; seed <= 5; seed++)
            {
                var without = Resolve(world, ExpeditionRules.BuildFighter(profile, world.Gear), profile, seed);
                var with = Resolve(world, ExpeditionRules.BuildFighter(profile, world.Gear, world.Combat), profile, seed);
                CollectionAssert.AreEqual(without.Log, with.Log, $"seed {seed}");
            }
        }

        [Test]
        public void AStrongerFighterDealsMoreFirepower()
        {
            var gear = GearLoader.Load(CatalogLoader.Load());
            var combat = CombatLoader.Load();
            var blank = Profile.CreateNew(NewId(), "Blank");
            var trained = blank.With(gundog: Sheet("grappler", "assault", muscle: 9));

            var weak = CombatRules.Firepower(ExpeditionRules.BuildFighter(blank, gear, combat), "medium", 0, combat);
            var strong = CombatRules.Firepower(ExpeditionRules.BuildFighter(trained, gear, combat), "medium", 0, combat);

            Assert.Greater(strong, weak);
        }

        // ---- kills on an expedition ----

        [Test]
        public void EveryBeatenEnemyIsAKillForTheStandingFighter()
        {
            var world = World();
            var profile = Profile.CreateNew(NewId(), "Ace");
            var ace = Unbeatable(ExpeditionRules.BuildFighter(profile, world.Gear));
            var totalKills = 0;
            for (var seed = 1; seed <= 6; seed++)
            {
                var expedition = Resolve(world, ace, profile, seed);
                var beaten = expedition.Log.Count(line => line.Contains(" beaten in "));
                var kills = expedition.Kills.TryGetValue(profile.ProfileId, out var counts) ? counts.Values.Sum() : 0;
                Assert.AreEqual(beaten, kills, $"seed {seed}");
                if (counts != null)
                {
                    Assert.IsTrue(counts.Keys.All(id => id == Enemy.ScavId || world.Gear.Mobs.ContainsKey(id)));
                }

                totalKills += kills;
            }

            Assert.Greater(totalKills, 0, "some seed rolled at least one encounter");
        }

        [Test]
        public void KillsSurviveAWriteAndARead()
        {
            var member = NewId();
            var expedition = ExpeditionRules.Create("customs", false, new[] { member }, 1_000,
                ExpeditionModes.Simulation, null, PythonRandom.Seed(1));
            var withKills = expedition.With(kills: new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                [member] = new Dictionary<string, int> { [Enemy.ScavId] = 3, ["bossBully"] = 1 },
            });

            var back = ExpeditionSerializer.FromJson(ExpeditionSerializer.ToJson(withKills));

            Assert.AreEqual(3, back.Kills[member][Enemy.ScavId]);
            Assert.AreEqual(1, back.Kills[member]["bossBully"]);
        }

        [Test]
        public void ASchemaFourExpeditionFileLoadsWithNoKills()
        {
            var member = NewId();
            var json = ExpeditionSerializer.ToJson(ExpeditionRules.Create("customs", false, new[] { member }, 1_000,
                ExpeditionModes.Simulation, null, PythonRandom.Seed(1)));
            json["schema_version"] = 4;
            json.Remove("kills");

            CollectionAssert.IsEmpty(ExpeditionSerializer.FromJson(json).Kills);
        }

        [Test]
        public void KillsForSomeoneOutsideThePartyAreRefused()
        {
            var expedition = ExpeditionRules.Create("customs", false, new[] { NewId() }, 1_000,
                ExpeditionModes.Simulation, null, PythonRandom.Seed(1));

            Assert.Throws<ValidationException>(() => expedition.With(kills: new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                [NewId()] = new Dictionary<string, int> { [Enemy.ScavId] = 1 },
            }));
        }

        // ---- quest kill objectives ----

        private static QuestDefinition KillQuest(string questId, string enemy, int count, string mapId = null,
            string requires = null) =>
            new QuestDefinition(questId, "jaeger", questId, "", requires,
                new[] { new QuestObjective(QuestObjectiveKinds.Kill, enemy: enemy, count: count, mapId: mapId) },
                1000, 5, new string[0]);

        [Test]
        public void KillsCountTowardAnAvailableQuestAndCapAtItsTarget()
        {
            var quest = KillQuest("cull", Enemy.ScavId, 5);
            var profile = Profile.CreateNew(NewId(), "Ana");

            var after = QuestRules.CreditKills(profile, new[] { quest }, "woods",
                new Dictionary<string, int> { [Enemy.ScavId] = 3, ["bossBully"] = 1 });
            Assert.AreEqual(3, after.Quests.KillsFor("cull", 0));
            Assert.IsFalse(QuestRules.ObjectiveMet(after, quest, 0));
            StringAssert.Contains("objective not yet met", QuestRules.TurnInError(after, quest));

            var done = QuestRules.CreditKills(after, new[] { quest }, "woods", new Dictionary<string, int> { [Enemy.ScavId] = 9 });
            Assert.AreEqual(5, done.Quests.KillsFor("cull", 0), "capped at the target");
            Assert.IsTrue(QuestRules.ObjectiveMet(done, quest, 0));
            Assert.IsNull(QuestRules.TurnInError(done, quest));
        }

        [Test]
        public void KillsOnTheWrongMapOrOfTheWrongEnemyDoNotCount()
        {
            var quest = KillQuest("reshala", "bossBully", 1, mapId: "customs");
            var profile = Profile.CreateNew(NewId(), "Ana");

            var wrongMap = QuestRules.CreditKills(profile, new[] { quest }, "woods", new Dictionary<string, int> { ["bossBully"] = 1 });
            var wrongEnemy = QuestRules.CreditKills(profile, new[] { quest }, "customs", new Dictionary<string, int> { [Enemy.ScavId] = 4 });
            var right = QuestRules.CreditKills(profile, new[] { quest }, "customs", new Dictionary<string, int> { ["bossBully"] = 1 });

            Assert.AreEqual(0, wrongMap.Quests.KillsFor("reshala", 0));
            Assert.AreEqual(0, wrongEnemy.Quests.KillsFor("reshala", 0));
            Assert.AreEqual(1, right.Quests.KillsFor("reshala", 0));
        }

        [Test]
        public void AnyEnemyCountsEverything()
        {
            var quest = KillQuest("brawl", QuestObjectiveKinds.AnyEnemy, 10);
            var after = QuestRules.CreditKills(Profile.CreateNew(NewId(), "Ana"), new[] { quest }, "woods",
                new Dictionary<string, int> { [Enemy.ScavId] = 2, ["bossBully"] = 1 });

            Assert.AreEqual(3, after.Quests.KillsFor("brawl", 0));
        }

        [Test]
        public void KillsMadeBeforeAQuestOpensDoNotCountTowardIt()
        {
            var locked = KillQuest("later", Enemy.ScavId, 2, requires: "first");
            var profile = Profile.CreateNew(NewId(), "Ana");

            var after = QuestRules.CreditKills(profile, new[] { locked }, "woods", new Dictionary<string, int> { [Enemy.ScavId] = 5 });

            Assert.AreEqual(0, after.Quests.KillsFor("later", 0));
        }

        [Test]
        public void TurningInAKillQuestPaysOutAndMarksItDone()
        {
            var quest = KillQuest("cull", Enemy.ScavId, 2);
            var ready = QuestRules.CreditKills(Profile.CreateNew(NewId(), "Ana"), new[] { quest }, "woods",
                new Dictionary<string, int> { [Enemy.ScavId] = 2 });

            var after = QuestRules.TurnIn(ready, quest, CatalogLoader.Load());

            Assert.AreEqual(ready.Money + 1000, after.Money);
            CollectionAssert.Contains(after.Quests.CompletedQuestIds, "cull");
        }

        [Test]
        public void KillProgressSurvivesASaveAndOlderProfilesStartAtZero()
        {
            var profile = Profile.CreateNew(NewId(), "Ana");
            var progressed = profile.With(quests: profile.Quests.WithKills("cull", 0, 4));

            var back = ProfileSerializer.FromJson(ProfileSerializer.ToJson(progressed));
            Assert.AreEqual(4, back.Quests.KillsFor("cull", 0));

            var old = ProfileSerializer.ToJson(profile);
            old["schema_version"] = 10;
            ((JObject)old["quests"]).Remove("kill_progress");
            var upgraded = ProfileMigrations.Upgrade(old);
            Assert.AreEqual(Profile.SchemaVersion, upgraded["schema_version"].Value<int>());
            CollectionAssert.IsEmpty(ProfileSerializer.FromJson(upgraded).Quests.KillProgress);
        }

        [Test]
        public void TheLoaderRefusesAnUnknownEnemyOrMapInAKillObjective()
        {
            var catalog = CatalogLoader.Load();
            var traders = TraderLoader.Load(catalog);
            var maps = MapLoader.LoadMaps(catalog);
            var mobs = GearLoader.Load(catalog).Mobs.Keys.ToList();
            JObject Document(string objective) => JObject.Parse(@"{""schema_version"":1,""quests"":[{""quest_id"":""q1"",
                ""trader_id"":""jaeger"",""name"":""N"",""requires_quest_id"":null,""objectives"":[" + objective + @"],
                ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}]}");

            var unknownEnemy = Assert.Throws<GameDataException>(() => QuestLoader.Parse(
                Document(@"{""type"":""kill"",""enemy"":""bossNobody"",""count"":1}"), catalog, traders, maps, mobs));
            StringAssert.Contains("bossNobody", unknownEnemy.Message);
            var unknownMap = Assert.Throws<GameDataException>(() => QuestLoader.Parse(
                Document(@"{""type"":""kill"",""enemy"":""scav"",""count"":1,""map_id"":""atlantis""}"), catalog, traders, maps, mobs));
            StringAssert.Contains("atlantis", unknownMap.Message);

            var fine = QuestLoader.Parse(Document(@"{""type"":""kill"",""enemy"":""bossBully"",""count"":1,""map_id"":""customs""}"),
                catalog, traders, maps, mobs).Single().Objectives.Single();
            Assert.AreEqual("bossBully", fine.Enemy);
            Assert.AreEqual("customs", fine.MapId);
        }

        [Test]
        public void ExtractingCountsTheTripsKillsTowardQuests()
        {
            var folder = Path.Combine(Path.GetTempPath(), "safehouse-kills-" + Path.GetRandomFileName());
            Directory.CreateDirectory(folder);
            try
            {
                var catalog = CatalogLoader.Load();
                var profiles = new ProfileRepository(folder, catalog);
                var accounts = new AccountRepository(folder);
                accounts.Save(Account.CreateNew());
                var character = profiles.Create("Raider");
                var quests = new[] { KillQuest("cull", Enemy.ScavId, 5) };
                var expeditions = new ExpeditionRepository(folder);
                var session = new ExpeditionSession(expeditions, profiles, accounts,
                    MapLoader.LoadMaps(catalog), MapLoader.LoadContainers(catalog), GearLoader.Load(catalog),
                    CombatLoader.Load(), RaidLoader.Load(), catalog, quests);
                var launched = session.Launch("factory", false, new[] { character }, 5_000, ExpeditionModes.Simulation);
                var waiting = launched.With(status: ExpeditionStatus.AwaitingChoice,
                    kills: new Dictionary<string, IReadOnlyDictionary<string, int>>
                    {
                        [character.ProfileId] = new Dictionary<string, int> { [Enemy.ScavId] = 3 },
                    });
                expeditions.Save(waiting);

                session.ChooseExtract(waiting);

                Assert.AreEqual(3, profiles.Load(character.ProfileId).Quests.KillsFor("cull", 0));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        // ---- helpers ----

        /// <summary>A fighter whose firepower ends any fight in an instant, so every encounter is a win.</summary>
        private static Fighter Unbeatable(Fighter fighter) =>
            new Fighter(fighter.CharacterId, fighter.Name, fighter.BodyParts, fighter.MaxBodyParts, fighter.Conditions,
                fighter.Weapon, fighter.Ammo, fighter.ArmorClasses, fighter.HealPool,
                fighter.StopsLightBleed, fighter.StopsHeavyBleed, fighter.TreatsFracture, firepowerPercent: 1_000_000);

        private static Expedition Resolve(LoadedWorld world, Fighter fighter, Profile profile, int seed)
        {
            var expedition = ExpeditionRules.Create(world.Map.MapId, false, new[] { profile.ProfileId }, 100,
                ExpeditionModes.Simulation, null, PythonRandom.Seed(seed)).With(zoneStartedAt: 0);
            var fighters = new Dictionary<string, Fighter> { [profile.ProfileId] = fighter };
            var limits = new Dictionary<string, int> { [profile.ProfileId] = ExpeditionRules.CarryLimit(profile, world.Gear) };
            return ExpeditionRules.ResolveZone(expedition, world.Map, world.Catalog, world.Tables, world.Gear, world.Combat,
                fighters, limits).Expedition;
        }

        private static LoadedWorld World()
        {
            var catalog = CatalogLoader.Load();
            return new LoadedWorld
            {
                Catalog = catalog,
                Map = MapLoader.LoadMaps(catalog)["customs"],
                Gear = GearLoader.Load(catalog),
                Combat = CombatLoader.Load(),
                Tables = new LootTables(catalog, MapLoader.LoadContainers(catalog)),
            };
        }

        private sealed class LoadedWorld
        {
            public Dictionary<string, ItemDefinition> Catalog;
            public MapDefinition Map;
            public GearData Gear;
            public CombatNumbers Combat;
            public LootTables Tables;
        }
    }
}
