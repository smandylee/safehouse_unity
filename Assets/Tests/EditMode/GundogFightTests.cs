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
    /// The Gundog Revised rulebook fight (gundog_fight.json), kill tracking on expeditions, and quest kill
    /// objectives. All Unity-only: a party without a classed sheet still fights exactly as the Python rules do.
    /// </summary>
    public sealed class GundogFightTests
    {
        private static int _next = 1;
        private static string NewId() => (0x70000 + _next++).ToString("x32");

        // ---- dice ----

        [Test]
        public void ADualRollReadsOneD100TwiceForSuccessAndAchievement()
        {
            var plain = DualRoll.FromDigits(3, 4, 50, 2);
            Assert.IsTrue(plain.Success);
            Assert.AreEqual(3 + 4 + 2, plain.Achievement);

            var critical = DualRoll.FromDigits(4, 0, 50, 1);
            Assert.IsTrue(critical.Critical);
            Assert.AreEqual(21, critical.Achievement);

            Assert.IsFalse(DualRoll.FromDigits(6, 0, 50, 1).Success, "60 is over 50");
            var fumble = DualRoll.FromDigits(0, 0, 500, 3);
            Assert.IsTrue(fumble.Fumble);
            Assert.IsFalse(fumble.Success, "00 fails even above 100%");
            var barely = DualRoll.FromDigits(0, 1, -40, 2);
            Assert.IsTrue(barely.Success, "01 succeeds even below 0%");
            Assert.AreEqual(3, barely.Achievement);
            Assert.IsFalse(barely.Critical);
        }

        [Test]
        public void DiceExpressionsParse()
        {
            var dice = GundogDice.Parse("2D6+3");
            Assert.AreEqual(2, dice.Count);
            Assert.AreEqual(3, dice.Plus);
            Assert.AreEqual(-1, GundogDice.Parse("2d6-1").Plus);
            Assert.AreEqual(0, GundogDice.Parse("").Count);
            Assert.Throws<ValidationException>(() => GundogDice.Parse("2D8"));

            var random = PythonRandom.Seed(3);
            for (var i = 0; i < 50; i++)
            {
                Assert.That(dice.Roll(random), Is.InRange(5, 15));
            }
        }

        // ---- the shipped numbers ----

        [Test]
        public void TheShippedRulebookCoversEveryWeaponClassAndBothPenaltyTables()
        {
            var rules = CombatLoader.Load().Rulebook;
            Assert.IsNotNull(rules, "gundog_fight.json is part of CombatLoader.Load()");
            Assert.IsNull(CombatLoader.LoadPython().Rulebook);

            var gear = GearLoader.Load(CatalogLoader.Load());
            foreach (var weapon in gear.Weapons.Values)
            {
                Assert.IsTrue(rules.WeaponClasses.ContainsKey(weapon.WeaponClass), weapon.WeaponClass);
                Assert.IsTrue(rules.Calibers.ContainsKey(weapon.Caliber), weapon.Caliber);
            }

            for (var roll = 1; roll < GundogFightNumbers.PenaltyNone; roll++)
            {
                Assert.IsTrue(rules.ShootingPenalty.ContainsKey(roll), "shooting " + roll);
                Assert.IsTrue(rules.MeleePenalty.ContainsKey(roll), "melee " + roll);
            }

            Assert.AreEqual(rules.ScavLevel, rules.EnemyLevel(Enemy.Scav(CombatLoader.Load())));
            Assert.AreEqual(rules.BossLevel, rules.EnemyLevel(Enemy.FromMob(gear.Mobs["bossBully"])));
            Assert.AreEqual(rules.MobLevel, rules.EnemyLevel(Enemy.FromMob(gear.Mobs["followerBully"])));
        }

        // ---- who fights by which rules ----

        [Test]
        public void APartyWithoutAClassedSheetFightsByThePythonRules()
        {
            var world = World();
            var profile = Profile.CreateNew(NewId(), "Blank");
            var fighter = ExpeditionRules.BuildFighter(profile, world.Gear, world.Combat);
            Assert.IsFalse(CombatRules.UsesRulebook(new[] { fighter }, world.Combat));

            for (var seed = 1; seed <= 5; seed++)
            {
                var python = Resolve(world, ExpeditionRules.BuildFighter(profile, world.Gear), profile, seed);
                var blank = Resolve(world, fighter, profile, seed);
                CollectionAssert.AreEqual(python.Log, blank.Log, $"seed {seed}");
            }
        }

        [Test]
        public void AClassedSheetFightsByTheRulebookInFiveSecondRounds()
        {
            var combat = CombatLoader.Load();
            var gear = GearLoader.Load(CatalogLoader.Load());
            var fighter = Armed(gear, Trained());
            Assert.IsTrue(CombatRules.UsesRulebook(new[] { fighter }, combat));
            Assert.IsFalse(CombatRules.UsesRulebook(new[] { fighter }, CombatLoader.LoadPython()));

            var first = Fight(fighter, Enemy.Scav(combat), combat, 11);
            var again = Fight(fighter, Enemy.Scav(combat), combat, 11);
            Assert.AreEqual(0, first.Result.Seconds % combat.Rulebook.RoundSeconds);
            Assert.AreEqual(first.Result.Summary(), again.Result.Summary(), "the same seed fights the same fight");
        }

        // ---- the sheet and the gear matter ----

        [Test]
        public void ABetterShooterWinsMoreAndBleedsLess()
        {
            var combat = CombatLoader.Load();
            var gear = GearLoader.Load(CatalogLoader.Load());
            var strong = Tally(Armed(gear, Trained()), combat);
            var weak = Tally(Armed(gear, Untrained()), combat);

            Assert.Greater(strong.Wins, weak.Wins);
            Assert.Less(strong.Damage, weak.Damage);
        }

        [Test]
        public void BodyArmorTurnsShotsAway()
        {
            var combat = CombatLoader.Load();
            var gear = GearLoader.Load(CatalogLoader.Load());
            var bare = Tally(Armed(gear, Untrained()), combat);
            var plated = Tally(Armed(gear, Untrained(), armorClass: 6), combat);

            Assert.Less(plated.Damage, bare.Damage);
        }

        [Test]
        public void ADownedFighterHasNoThoraxLeftAndAStandingOneKeepsHeadAndThorax()
        {
            var combat = CombatLoader.Load();
            var gear = GearLoader.Load(CatalogLoader.Load());
            var boss = Enemy.FromMob(gear.Mobs["bossKnight"]);
            var sawDown = false;
            for (var seed = 1; seed <= 60; seed++)
            {
                var after = Fight(Armed(gear, Untrained()), boss, combat, seed).Party.Single();
                if (after.Standing)
                {
                    Assert.Greater(after.BodyParts["head"], 0);
                    Assert.Greater(after.BodyParts["thorax"], 0);
                }
                else
                {
                    sawDown = true;
                    Assert.AreEqual(0, after.BodyParts["thorax"]);
                }
            }

            Assert.IsTrue(sawDown, "a boss downs a weak fighter sometimes");
        }

        [Test]
        public void AMedicWithMedsPatchesThePartyUpAfterTheFight()
        {
            var combat = CombatLoader.Load();
            var gear = GearLoader.Load(CatalogLoader.Load());
            var healedAny = false;
            for (var seed = 1; seed <= 40 && !healedAny; seed++)
            {
                var result = Fight(Armed(gear, Medic(), healPool: 300), Enemy.Scav(combat), combat, seed).Result;
                healedAny = result.Healed.Values.Any(amount => amount > 0);
            }

            Assert.IsTrue(healedAny, "〈의료〉 heals after some fight");
        }

        // ---- kills on an expedition ----

        [Test]
        public void EveryBeatenEnemyIsAKillForTheStandingFighter()
        {
            var world = World();
            var profile = Profile.CreateNew(NewId(), "Ace");
            var ace = Unbeatable(ExpeditionRules.BuildFighter(profile, world.Gear), world.Gear);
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

        /// <summary>A Python-rules fighter whose ammo ends any fight in an instant, so every encounter is a win.</summary>
        private static Fighter Unbeatable(Fighter fighter, GearData gear)
        {
            var weapon = gear.Weapons.Values.First(entry => entry.WeaponClass == "assault-rifle");
            return new Fighter(fighter.CharacterId, fighter.Name, fighter.BodyParts, fighter.MaxBodyParts, fighter.Conditions,
                weapon, new AmmoStats("test-round", weapon.Caliber, 1_000_000, 100), fighter.ArmorClasses, fighter.HealPool,
                fighter.StopsLightBleed, fighter.StopsHeavyBleed, fighter.TreatsFracture);
        }

        private static GundogSheet Sheet(string main, string sub, IReadOnlyDictionary<string, int> abilities,
            IReadOnlyDictionary<string, int> levels) =>
            new GundogSheet(abilities, main, sub, null, levels, Enumerable.Repeat("", Gundog.CareerLines).ToList(),
                0, "", "", "", "");

        private static Dictionary<string, int> Abilities(int value) =>
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => value);

        /// <summary>Assault/sniper, every ability 8, 〈라이플〉 5 and a solid 〈전술〉/〈강인함〉.</summary>
        private static GundogSheet Trained() => Sheet("assault", "sniper", Abilities(8),
            new Dictionary<string, int> { ["rifle"] = 5, ["tactics"] = 3, ["toughness"] = 3 });

        /// <summary>Medic/operator, every ability 3, nothing learned: a poor shot.</summary>
        private static GundogSheet Untrained() => Sheet("medic", "operator", Abilities(3), null);

        private static GundogSheet Medic() => Sheet("medic", "assault", Abilities(6),
            new Dictionary<string, int> { ["medicine"] = 5, ["rifle"] = 2 });

        private static Fighter Armed(GearData gear, GundogSheet sheet, int armorClass = 0, int healPool = 0)
        {
            var weapon = gear.Weapons.Values.First(entry => entry.WeaponClass == "assault-rifle"
                && gear.Ammo.Values.Any(ammo => ammo.Caliber == entry.Caliber));
            var round = gear.Ammo.Values.First(ammo => ammo.Caliber == weapon.Caliber);
            var parts = CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value);
            var armor = parts.Keys.Where(part => part == "thorax" || part == "stomach")
                .ToDictionary(part => part, part => armorClass);
            return new Fighter(NewId(), "Tester", parts, parts, new Dictionary<string, string[]>(), weapon, round,
                armor, healPool, false, false, false, sheet);
        }

        private static (List<Fighter> Party, EncounterResult Result) Fight(Fighter fighter, Enemy enemy,
            CombatNumbers combat, int seed) =>
            CombatRules.ResolveEncounter(new[] { fighter }, enemy, "medium", PythonRandom.Seed(seed), combat);

        private static (int Wins, int Damage) Tally(Fighter fighter, CombatNumbers combat)
        {
            int wins = 0, damage = 0;
            for (var seed = 1; seed <= 60; seed++)
            {
                var result = Fight(fighter, Enemy.Scav(combat), combat, seed).Result;
                wins += result.Won ? 1 : 0;
                damage += result.Damage.Values.Sum();
            }

            return (wins, damage);
        }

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
