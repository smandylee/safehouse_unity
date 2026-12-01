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
        public void WallsBlockTheLineAndCoverInFrontCounts()
        {
            var shooter = Shooter(0, 0);
            var target = Dummy(6, 0);
            var walled = Table(shooter, target).With(terrain: new Dictionary<string, CellTerrain>
            {
                [GmRules.Key(3, 0)] = CellTerrain.Wall,
            });
            Assert.IsFalse(GmRules.LineOfSight(walled, shooter, target));
            Assert.Throws<ValidationException>(() =>
                GmRules.Attack(walled, shooter.TokenId, target.TokenId, NoSheet, Rules, PythonRandom.Seed(1)));

            var crate = Table(shooter, target).With(terrain: new Dictionary<string, CellTerrain>
            {
                [GmRules.Key(5, 0)] = CellTerrain.Cover,
            });
            Assert.IsTrue(GmRules.LineOfSight(crate, shooter, target));
            Assert.IsTrue(GmRules.InCover(crate, shooter, target), "the crate right in front of the target");
            var farCrate = Table(shooter, target).With(terrain: new Dictionary<string, CellTerrain>
            {
                [GmRules.Key(1, 0)] = CellTerrain.Cover,
            });
            Assert.IsFalse(GmRules.InCover(farCrate, shooter, target), "a crate by the shooter covers nobody");
        }

        [Test]
        public void TokensArePlacedFreelyBeforeTheFightAndMoveByMethodAfter()
        {
            var runner = Dummy(0, 0);
            var table = Table(runner);
            var placed = GmRules.MoveToken(table, runner.TokenId, 20, 10, 8);
            Assert.AreEqual(GmRules.Still, placed.Token(runner.TokenId).Moving, "round 0 is setting the table");

            var fighting = placed.With(round: 1);
            var careful = GmRules.MoveToken(fighting, runner.TokenId, 18, 10, 8);
            Assert.AreEqual(GmRules.Careful, careful.Token(runner.TokenId).Moving);
            var normal = GmRules.MoveToken(fighting, runner.TokenId, 16, 10, 8);
            Assert.AreEqual(GmRules.Normal, normal.Token(runner.TokenId).Moving);
            var full = GmRules.MoveToken(fighting, runner.TokenId, 2, 10, 8);
            Assert.AreEqual(GmRules.Full, full.Token(runner.TokenId).Moving, "36 m is a full move at move power 8");
            Assert.Throws<ValidationException>(() => GmRules.MoveToken(fighting, runner.TokenId, 0, 0, 8), "past a full move");

            Assert.AreEqual(20, GmRules.MovePenalty(normal.Token(runner.TokenId)));
            Assert.AreEqual(60, GmRules.MovePenalty(full.Token(runner.TokenId)));
            Assert.AreEqual(20, GmRules.MovingTargetPenalty(full.Token(runner.TokenId)));
            var next = GmRules.NextRound(full, NoSheet, Rules, PythonRandom.Seed(1));
            Assert.AreEqual(GmRules.Still, next.Token(runner.TokenId).Moving, "a new round starts standing still");
        }

        [Test]
        public void MovingAndArtsSurviveASaveAndSchemaOneFilesStillLoad()
        {
            var token = Dummy(2, 2).With(moving: GmRules.Full, artsUsed: new[] { "assault-5" });
            var table = Table(token);
            var json = GmSessionSerializer.ToJson(table);
            var back = GmSessionSerializer.FromJson(json).Token(token.TokenId);
            Assert.AreEqual(GmRules.Full, back.Moving);
            CollectionAssert.AreEqual(new[] { "assault-5" }, back.ArtsUsed);

            json["schema_version"] = 1;
            foreach (var entry in (Newtonsoft.Json.Linq.JArray)json["tokens"])
            {
                ((Newtonsoft.Json.Linq.JObject)entry).Remove("moving");
                ((Newtonsoft.Json.Linq.JObject)entry).Remove("arts_used");
            }

            var old = GmSessionSerializer.FromJson(json).Token(token.TokenId);
            Assert.AreEqual(GmRules.Still, old.Moving);
            Assert.AreEqual(0, old.ArtsUsed.Count);
        }

        [Test]
        public void SettlingCanHandOutItemsAndABackgroundMapIsKept()
        {
            var catalog = CatalogLoader.Load();
            var gear = GearLoader.Load(catalog);
            var profile = Profile.CreateNew(NewId(), "Looter");
            var token = GmRules.FromProfile(profile, gear, Rules, NewId(), 0, 0);
            var itemId = catalog.Values.First(item => item.Width == 1 && item.Height == 1).ItemId;

            var paid = GmRules.Settle(profile, token, CharacterSheet.Active, 0, 0, new[] { itemId, itemId }, catalog);
            Assert.AreEqual(profile.Stash.Stash.Count + 2, paid.Stash.Stash.Count);
            Assert.Throws<ValidationException>(() =>
                GmRules.Settle(profile, token, CharacterSheet.Active, 0, 0, new[] { "no-such-item" }, catalog));

            var mapId = MapLoader.LoadMaps(catalog).Keys.First();
            var table = Table(token).With(background: mapId);
            Assert.AreEqual(mapId, GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(table)).Background);
            Assert.IsNull(table.With(background: "").Background, "an empty background clears it");
        }

        [Test]
        public void ATrsMovesRunnersByAchievementAndStopsThemOnAFailure()
        {
            Assert.AreEqual(1, TrsRules.Steps(5));
            Assert.AreEqual(2, TrsRules.Steps(6));
            Assert.AreEqual(3, TrsRules.Steps(12));
            Assert.AreEqual(4, TrsRules.Steps(18));

            var runner = GmRules.Npc(NewId(), "Runner", 3, null, null, 0, 20, 0, 0, SessionToken.Party);
            var ranges = new[] { new TrsRange("athletics", 0, 4), new TrsRange("detect", 0, 4) };
            var table = TrsRules.Start(Table(runner, Dummy(5, 5)), "Escape", ranges, 3);
            Assert.AreEqual(1, table.Trs.Runners.Count, "only the party runs");

            bool sawMove = false, sawStop = false;
            for (var seed = 1; seed <= 60 && !(sawMove && sawStop); seed++)
            {
                var after = TrsRules.Roll(table, runner.TokenId, NoSheet, Rules, PythonRandom.Seed(seed));
                var moved = after.Trs.Runners.Single();
                Assert.AreEqual(1, moved.Rolls);
                if (moved.Stopped)
                {
                    sawStop = true;
                    Assert.Throws<ValidationException>(() =>
                        TrsRules.Roll(after, runner.TokenId, NoSheet, Rules, PythonRandom.Seed(seed)), "stopped for this limit");
                    var next = TrsRules.NextLimit(after);
                    Assert.IsFalse(next.Trs.Runners.Single().Stopped, "a new limit lets them roll again");
                    Assert.AreEqual(1, next.Trs.Elapsed);
                }
                else if (moved.Cell > 0 || moved.Range > 0)
                {
                    sawMove = true;
                }
            }

            Assert.IsTrue(sawMove && sawStop);

            var saved = GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(table));
            Assert.AreEqual("Escape", saved.Trs.Title);
            Assert.AreEqual(2, saved.Trs.Ranges.Count);
            Assert.IsNull(TrsRules.End(table).Trs);
        }

        [Test]
        public void DoorsAndWindowsShapeSightCoverAndMovement()
        {
            var shooter = Shooter(0, 0);
            var target = Dummy(6, 0);
            GmSession With(CellTerrain terrain) => Table(shooter, target).With(terrain: new Dictionary<string, CellTerrain>
            {
                [GmRules.Key(5, 0)] = terrain,
            });

            Assert.IsFalse(GmRules.LineOfSight(With(CellTerrain.Door), shooter, target), "a closed door blocks sight");
            Assert.IsTrue(GmRules.LineOfSight(With(CellTerrain.OpenDoor), shooter, target));
            Assert.IsFalse(GmRules.InCover(With(CellTerrain.OpenDoor), shooter, target));
            Assert.IsTrue(GmRules.LineOfSight(With(CellTerrain.Window), shooter, target), "a window can be shot through");
            Assert.IsTrue(GmRules.InCover(With(CellTerrain.Window), shooter, target), "and covers whoever is behind it");

            Assert.Throws<ValidationException>(() => GmRules.MoveToken(With(CellTerrain.Door), shooter.TokenId, 5, 0, 8));
            Assert.Throws<ValidationException>(() => GmRules.MoveToken(With(CellTerrain.Window), shooter.TokenId, 5, 0, 8));
            Assert.DoesNotThrow(() => GmRules.MoveToken(With(CellTerrain.OpenDoor), shooter.TokenId, 5, 0, 8));

            var saved = GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(With(CellTerrain.Window).With(notes: "Two guards.\nA locked gate.")));
            Assert.AreEqual(CellTerrain.Window, saved.TerrainAt(5, 0));
            Assert.AreEqual("Two guards.\nA locked gate.", saved.Notes);
        }

        [Test]
        public void AnAreaMapMovesFreelyAndDetectionGivesADistance()
        {
            Assert.AreEqual(0, AreaRules.DetectionBand(1, 0));
            Assert.AreEqual(1, AreaRules.DetectionBand(3, 0));
            Assert.AreEqual(2, AreaRules.DetectionBand(6, 0));
            Assert.AreEqual(3, AreaRules.DetectionBand(7, 0));
            Assert.AreEqual(1, AreaRules.DetectionBand(6, 1), "dense ground: one band closer");
            Assert.AreEqual(3, AreaRules.DetectionBand(6, -1), "open ground: one band farther");

            var scout = GmRules.Npc(NewId(), "Scout", 3, null, null, 0, 20, 0, 0, SessionToken.Party);
            var patrol = Dummy(4, 4);
            var area = new GmSession(NewId(), "Valley", 8, 8, GmSession.AreaScale, null, new[] { scout, patrol }, 1, null, false);
            Assert.IsTrue(area.IsArea);
            var moved = GmRules.MoveToken(area, scout.TokenId, 7, 7, 8);
            Assert.AreEqual(GmRules.Still, moved.Token(scout.TokenId).Moving, "area moves are free");
            StringAssert.Contains("1400 m", moved.Log.Last());

            var detected = AreaRules.Detect(area, new AreaConditions(false, 2, 1, -1), NoSheet, Rules, PythonRandom.Seed(3));
            Assert.Greater(detected.Log.Count, area.Log.Count + 4);
            StringAssert.Contains("Detection: MOONLIGHT, DENSE ground, enemy UNAWARE", string.Join("\n", detected.Log));
        }

        [Test]
        public void ChatLinesAreSpokenAndCommandsAreRolled()
        {
            var talker = GmRules.Npc(NewId(), "Talker", 3, "assault-rifle", "Caliber556x45NATO", 0, 20, 0, 0, SessionToken.Party);
            var table = Table(talker);
            var random = PythonRandom.Seed(5);

            Assert.AreEqual("Talker: Moving up.", GmChat.Say(table, talker.TokenId, "Moving up.", NoSheet, Rules, random).Log.Last());
            Assert.AreEqual("GM: A shot rings out.", GmChat.Say(table, null, "A shot rings out.", NoSheet, Rules, random).Log.Last());
            StringAssert.StartsWith("Dice: 2D6+3", GmChat.Say(table, null, "2d6+3", NoSheet, Rules, random).Log.Last());
            StringAssert.StartsWith("SDPT+5:", GmChat.Say(table, null, "SDPT+5", NoSheet, Rules, random).Log.Last());
            StringAssert.StartsWith("Talker: Tactics", GmChat.Say(table, talker.TokenId, "tactics+10", NoSheet, Rules, random).Log.Last());
            StringAssert.StartsWith(GmChat.SecretMark, GmChat.Say(table, null, "S1D100<=50", NoSheet, Rules, random).Log.Last());
            Assert.AreEqual("Talker: Sniping is hard.", GmChat.Say(table, talker.TokenId, "Sniping is hard.", NoSheet, Rules, random).Log.Last(),
                "a sentence that starts with S is still just talk");

            var pictured = table.Replace(talker.With(image: "talker.png"));
            Assert.AreEqual("talker.png", GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(pictured)).Token(talker.TokenId).Image);
        }

        [Test]
        public void PlayersSeeNoSecretsAndActOnlyWithTheirOwnTokens()
        {
            var mine = GmRules.Npc(NewId(), "Mine", 3, "assault-rifle", "Caliber556x45NATO", 0, 20, 0, 0, SessionToken.Party);
            var theirs = GmRules.Npc(NewId(), "Theirs", 3, null, null, 0, 20, 0, 0, SessionToken.Enemy).With(x: 6, y: 0);
            var table = GmChat.Say(Table(mine, theirs), null, "S1D100<=50", NoSheet, Rules, PythonRandom.Seed(1)).With(notes: "the vault code is 1234");
            var own = new HashSet<string> { mine.TokenId };
            var random = PythonRandom.Seed(2);

            var seen = GmTable.ForPlayers(table);
            Assert.IsTrue(table.Log.Any(line => line.StartsWith(GmChat.SecretMark)));
            Assert.IsFalse(seen.Log.Any(line => line.StartsWith(GmChat.SecretMark)), "no secret rolls");
            Assert.AreEqual("", seen.Notes, "no GM notes");

            var moved = GmTable.Play(table, new TableCommand(TableCommand.Move, mine.TokenId, x: 2, y: 0), own, NoSheet, Rules, random);
            Assert.AreEqual(2, moved.Token(mine.TokenId).X);
            Assert.AreEqual("Mine: Ready.", GmTable.Play(table, new TableCommand(TableCommand.Say, mine.TokenId, text: "Ready."),
                own, NoSheet, Rules, random).Log.Last());
            Assert.Greater(GmTable.Play(table, new TableCommand(TableCommand.Attack, mine.TokenId, targetId: theirs.TokenId),
                own, NoSheet, Rules, random).Log.Count, table.Log.Count);

            Assert.Throws<ValidationException>(() => GmTable.Play(table,
                new TableCommand(TableCommand.Move, theirs.TokenId, x: 5, y: 5), own, NoSheet, Rules, random), "someone else's token");
            Assert.Throws<ValidationException>(() => GmTable.Play(table,
                new TableCommand(TableCommand.Check, mine.TokenId, label: "No such skill"), own, NoSheet, Rules, random));
            Assert.Throws<ValidationException>(() => GmTable.Play(table.With(closed: true),
                new TableCommand(TableCommand.Say, mine.TokenId, text: "hi"), own, NoSheet, Rules, random), "a settled table");
        }

        [Test]
        public void APlayerHasOneActionARoundAndNoSayInTheOdds()
        {
            var mine = Shooter(0, 0);
            var foe = Dummy(8, 0, 400);
            var own = new HashSet<string> { mine.TokenId };
            var random = PythonRandom.Seed(3);
            GmSession Play(GmSession at, string kind, string text = null, string label = null, int x = 0, int modifier = 0) =>
                GmTable.Play(at, new TableCommand(kind, mine.TokenId, text, x, 0, label, modifier, foe.TokenId), own, NoSheet, Rules, random);
            void Refused(GmSession at, string kind, string text = null, string label = null, int x = 0) =>
                Assert.Throws<ValidationException>(() => Play(at, kind, text, label, x));

            var setting = Table(mine, foe);
            Assert.AreEqual(1, Play(Play(setting, TableCommand.Attack), TableCommand.Attack).Token(mine.TokenId).ActionsLeft,
                "before the first round nothing is counted");

            var round = setting.With(round: 1);
            var shot = Play(round, TableCommand.Attack);
            Assert.AreEqual(0, shot.Token(mine.TokenId).ActionsLeft);
            Refused(shot, TableCommand.Attack);
            Refused(shot, TableCommand.Check, label: "Tactics");
            Refused(shot, TableCommand.Say, text: "Tactics");
            Refused(shot, TableCommand.Move, x: 1);
            Assert.AreEqual("Shooter: Covering!", Play(shot, TableCommand.Say, text: "Covering!").Log.Last(), "talk is free");
            StringAssert.Contains("Toughness", Play(shot, TableCommand.Check, label: "Toughness").Log.Last(), "and so is resisting");
            Assert.DoesNotThrow(() => Play(GmTable.Refresh(shot, mine.TokenId), TableCommand.Attack));
            Assert.DoesNotThrow(() => Play(GmRules.NextRound(shot, NoSheet, Rules, random), TableCommand.Attack));
            Assert.DoesNotThrow(() => Play(shot.Replace(shot.Token(mine.TokenId).With(actionsLeft: 1)), TableCommand.Attack), "+1 ACTION");

            StringAssert.DoesNotContain("mod", Play(round, TableCommand.Check, label: "Tactics", modifier: 90).Log.Last());
            Refused(round, TableCommand.Say, text: "Tactics+90");
            Assert.IsFalse(Play(round, TableCommand.Say, text: "S1D100<=50").Log.Last().StartsWith(GmChat.SecretMark), "players hide nothing");
            var helped = Play(round.Replace(mine.With(gmModifier: 20)), TableCommand.Check, label: "Tactics");
            StringAssert.Contains("(mod +20)", helped.Log.Last(), "the GM's modifier counts");
            Assert.AreEqual(0, helped.Token(mine.TokenId).GmModifier, "once");

            var dazed = round.Replace(mine.With(dazed: true));
            Refused(dazed, TableCommand.Attack);
            Assert.DoesNotThrow(() => Play(dazed, TableCommand.Check, label: "Toughness"));
        }

        [Test]
        public void MovesInARoundAddUpAndAnUsedArtStaysUsed()
        {
            var runner = Dummy(0, 0);
            var round = Table(runner).With(round: 1);
            // move power 8 on 2 m squares: careful 2, normal 4, full 18
            var once = GmRules.MoveToken(round, runner.TokenId, 2, 0, 8);
            Assert.AreEqual(GmRules.Careful, once.Token(runner.TokenId).Moving);
            var twice = GmRules.MoveToken(once, runner.TokenId, 4, 0, 8);
            Assert.AreEqual(GmRules.Normal, twice.Token(runner.TokenId).Moving, "two careful moves make a normal one");
            var far = GmRules.MoveToken(twice, runner.TokenId, 18, 0, 8);
            Assert.AreEqual(GmRules.Full, far.Token(runner.TokenId).Moving);
            Assert.Throws<ValidationException>(() => GmRules.MoveToken(far, runner.TokenId, 17, 0, 8), "and no further, even back");
            Assert.AreEqual(0, GmRules.NextRound(far, NoSheet, Rules, PythonRandom.Seed(1)).Token(runner.TokenId).Moved);

            var sheet = new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 8), "assault", "sniper",
                new[] { "assault-5", "assault-7", "assault-8", "sniper-5", "sniper-2" }.Select(id => new GundogArtPick(id)),
                new Dictionary<string, int> { ["rifle"] = 5 }, Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");
            var own = new HashSet<string> { runner.TokenId };
            var use = new TableCommand(TableCommand.Art, runner.TokenId, artKey: sheet.Arts[0].Key);
            var used = GmTable.Play(Table(runner), use, own, _ => sheet, Rules, PythonRandom.Seed(1));
            CollectionAssert.Contains(used.Token(runner.TokenId).ArtsUsed, sheet.Arts[0].Key);
            Assert.Throws<ValidationException>(() => GmTable.Play(used, use, own, _ => sheet, Rules, PythonRandom.Seed(1)),
                "only the GM gives it back");
        }

        [Test]
        public void InitiativeListsTheWinningSideFirstAndTheRoundEndsIt()
        {
            var slow = GmRules.Npc(NewId(), "Slow", 1, null, null, 0, 20, 0, 0, SessionToken.Party);
            var quick = GmRules.Npc(NewId(), "Quick", 5, null, null, 0, 20, 1, 0, SessionToken.Party);
            var foe = GmRules.Npc(NewId(), "Foe", 3, null, null, 0, 20, 5, 0, SessionToken.Enemy);
            var down = GmRules.Npc(NewId(), "Down", 3, null, null, 0, 20, 6, 0, SessionToken.Enemy).With(unconscious: true);
            for (var seed = 1; seed <= 12; seed++)
            {
                var rolled = GmRules.Initiative(Table(slow, quick, foe, down), NoSheet, Rules, PythonRandom.Seed(seed));
                var order = rolled.Order.ToList();
                Assert.AreEqual(3, order.Count, "the fallen do not act");
                Assert.AreEqual(order.IndexOf(quick.TokenId) + 1, order.IndexOf(slow.TokenId), "a side keeps together, the better tactician first");
                Assert.AreEqual(rolled.Log.Any(line => line.Contains("The enemy acts first")), order[0] == foe.TokenId);
                var kept = GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(
                    rolled.Replace(quick.With(actionsLeft: 0, acted: true, moved: 3, gmModifier: -10))));
                CollectionAssert.AreEqual(order, kept.Order);
                var token = kept.Token(quick.TokenId);
                Assert.AreEqual((0, true, 3, -10), (token.ActionsLeft, token.Acted, token.Moved, token.GmModifier));
                Assert.IsEmpty(GmRules.NextRound(rolled, NoSheet, Rules, PythonRandom.Seed(1)).Order);
            }
        }

        [Test]
        public void ACharacterAtAnOnlineTableIsLockedUntilItIsSettled()
        {
            var seated = Profile.CreateNew(NewId(), "Seated").With(status: CharacterSheet.AtTable);

            Assert.IsNotNull(ProfileRules.StashEditError(seated), "no stash changes, trades or quest hand-ins");
            Assert.IsNotNull(ProfileRules.GearEditError(seated), "no gear changes");
            Assert.AreEqual(CharacterSheet.AtTable,
                ProfileSerializer.FromJson(ProfileSerializer.ToJson(seated)).Status, "the lock survives a save and a load");

            var token = GmRules.FromProfile(seated, GearLoader.Load(CatalogLoader.Load()), Rules, NewId(), 0, 0);
            var settled = GmRules.Settle(seated, token, CharacterSheet.Active, 2, 500);
            Assert.AreEqual(CharacterSheet.Active, settled.Status, "settling ends it");
            Assert.IsNull(ProfileRules.StashEditError(settled));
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
