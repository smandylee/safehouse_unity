using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests.EditMode
{
    /// <summary>What the arts do at the GM's table.</summary>
    public sealed class GmArtsTests
    {
        private static int _next = 1;
        private static string NewId() => (0xB0000 + _next++).ToString("x32");
        private static GundogFightNumbers _rules;
        private static GundogFightNumbers Rules => _rules ?? (_rules = CombatLoader.Load().Rulebook);
        private static GundogSheet NoSheet(SessionToken token) => null;

        private static SessionToken Hero(string weapon = "assault-rifle") =>
            GmRules.Npc(NewId(), "Hero", 3, weapon, weapon == null ? null : "Caliber556x45NATO", 0, 60, 0, 0, SessionToken.Party);

        private static SessionToken Friend() => GmRules.Npc(NewId(), "Friend", 3, null, null, 0, 60, 1, 0, SessionToken.Party);

        private static SessionToken Foe(int x = 8, int armor = 0) => GmRules.Npc(NewId(), "Foe", 3, null, null, armor, 900, x, 0);

        private static GmSession Table(int round, params SessionToken[] tokens) =>
            GmSession.Create(NewId(), "Arts").With(tokens: tokens, round: round);

        private static GmSession Art(GmSession session, SessionToken by, string artId, SessionToken on = null, string choice = "") =>
            GmArts.Play(session, by.TokenId, new GundogArtPick(artId, choice), on?.TokenId, PythonRandom.Seed(1));

        /// <summary>A seed whose next dual roll (and the one after) at this rate is what the test needs.</summary>
        private static int Seed(int rate, Func<DualRoll, bool> wanted, Func<DualRoll, bool> then = null) =>
            Enumerable.Range(1, 4000).First(seed =>
            {
                var random = PythonRandom.Seed(seed);
                return wanted(DualRoll.Roll(rate, 0, random)) && (then == null || then(DualRoll.Roll(rate, 0, random)));
            });

        private static (GmSession Session, DualRoll Roll) Roll(GmSession session, SessionToken by, string skill, int rate, int seed) =>
            GmArts.Roll(session, by.TokenId, skill, rate, 0, PythonRandom.Seed(seed), new List<string>());

        private static bool Plain(DualRoll roll) => roll.Success && !roll.Critical;
        private static bool Miss(DualRoll roll) => !roll.Success && !roll.Fumble;

        [Test]
        public void EveryArtIsPlayedByTheTableOrLeftToTheGmAndNoneTwice()
        {
            var manual = new List<string>();
            foreach (var art in Gundog.AllArts)
            {
                var hero = Hero();
                var friend = Friend();
                if (GmArts.IsPassive(art.ArtId))
                {
                    Assert.Throws<ValidationException>(() => Art(Table(1, hero, friend), hero, art.ArtId), art.Name);
                    continue;
                }

                if (!GmArts.Automatic(art.ArtId))
                {
                    manual.Add(art.ArtId);
                }

                var choice = art.ArtId == "common-9" ? "assault-rifle" : art.ArtId == "common-10" ? "tactics" : "";
                var on = art.ArtId == "medic-8" ? friend.With(dead: true, durability: -1) : friend;
                var self = art.ArtId == "common-1" ? hero.With(dazed: true) : hero;
                var table = Table(1, self, on).With(order: new[] { on.TokenId, self.TokenId });
                var played = Art(table, hero, art.ArtId, on, choice);
                Assert.AreEqual(1, played.Token(hero.TokenId).ArtsUsed.Count, art.Name);
                StringAssert.Contains(art.Name, played.Log.Last());
                Assert.Throws<ValidationException>(() => Art(played, hero, art.ArtId, on, choice), art.Name + " again");
                var kept = GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(played));
                CollectionAssert.AreEqual(played.Tokens.SelectMany(token => token.Effects).Select(effect => effect.Kind + effect.Amount + effect.Round),
                    kept.Tokens.SelectMany(token => token.Effects).Select(effect => effect.Kind + effect.Amount + effect.Round), art.Name);
            }

            CollectionAssert.AreEquivalent(new[]
            {
                "sniper-7", "medic-4", "mechanic-3", "mechanic-7", "scout-8", "grappler-3", "grappler-4", "common-8",
            }, manual, "what the table has no rules for");
        }

        [Test]
        public void ARoundBonusLastsTheRoundAndOutOfAFightOneRoll()
        {
            var hero = Hero();
            var sharp = Art(Table(1, hero), hero, "assault-5");
            var token = sharp.Token(hero.TokenId);
            Assert.AreEqual((20, 0, 0), (GmArts.Bonus(token, "rifle"), GmArts.Bonus(token, "sniping"), GmArts.Bonus(token, "tactics")));
            Assert.AreEqual(1, GmArts.Done(sharp, hero.TokenId, "rifle").Token(hero.TokenId).Effects.Count, "every shot this round");
            Assert.IsEmpty(GmRules.NextRound(sharp, NoSheet, Rules, PythonRandom.Seed(1)).Token(hero.TokenId).Effects);
            Assert.Throws<ValidationException>(() => Art(sharp, hero, "sniper-1"), "the two do not add up");

            var calm = Art(Table(0, hero), hero, "assault-5");
            Assert.AreEqual(1, GmArts.Done(calm, hero.TokenId, "tactics").Token(hero.TokenId).Effects.Count);
            Assert.IsEmpty(GmArts.Done(calm, hero.TokenId, "rifle").Token(hero.TokenId).Effects);

            var friend = Friend();
            var told = Art(Table(1, hero, friend), hero, "operator-1", friend);
            Assert.AreEqual(20, GmArts.Bonus(told.Token(friend.TokenId), "medicine"));
            Assert.AreEqual(0, GmArts.Bonus(GmArts.Done(told, friend.TokenId, "medicine").Token(friend.TokenId), "medicine"), "one check");
            Assert.Throws<ValidationException>(() => Art(Table(1, hero, friend), hero, "operator-1"), "it needs someone");
        }

        [Test]
        public void CardsWaitForTheRollTheyChange()
        {
            var hero = Hero();
            var table = Table(1, hero);
            int Left(GmSession session) => session.Token(hero.TokenId).Effects.Count;

            var low = Seed(60, roll => Plain(roll) && roll.Achievement < 10);
            var better = Art(table, hero, "assault-8");
            Assert.AreEqual(1, Left(Roll(better, hero, "tactics", 60, low).Session), "not its skill");
            Assert.AreEqual(1, Left(Roll(better, hero, "rifle", 60, Seed(60, Miss)).Session), "nor a miss");
            var plain = Roll(table, hero, "rifle", 60, low);
            var raised = Roll(better, hero, "rifle", 60, low);
            Assert.AreEqual((plain.Roll.Achievement + 7, 0), (raised.Roll.Achievement, Left(raised.Session)));
            var high = Roll(better, hero, "rifle", 99, Seed(99, roll => Plain(roll) && roll.Achievement >= 13));
            Assert.IsTrue(high.Roll.Critical, "20 is a critical");

            var missThenHit = Seed(50, Miss, roll => roll.Success);
            var again = Art(table, hero, "common-9", null, "assault-rifle");
            Assert.IsFalse(Roll(table, hero, "rifle", 50, missThenHit).Roll.Success);
            Assert.IsTrue(Roll(again, hero, "rifle", 50, missThenHit).Roll.Success, "rolled again");
            Assert.Throws<ValidationException>(() => Art(table, hero, "common-9", null, "pistol"), "not the weapon in hand");
        }

        [Test]
        public void CardsOnOthersRerollSpoilSteadyAndShift()
        {
            var hero = Hero();
            var friend = Friend();
            var table = Table(1, hero, friend);
            var missThenHit = Seed(50, Miss, roll => roll.Success);
            Assert.IsTrue(Roll(Art(table, hero, "commander-8", friend), friend, "medicine", 50, missThenHit).Roll.Success, "Pep Talk");
            var hitThenMiss = Seed(50, Plain, Miss);
            Assert.IsFalse(Roll(Art(table, hero, "medic-3", friend), friend, "medicine", 50, hitThenMiss).Roll.Success, "Counter Plot");
            var fumble = Roll(Art(table, hero, "commander-7", friend), friend, "medicine", 50, Seed(50, roll => roll.Fumble));
            Assert.IsFalse(fumble.Roll.Fumble, "Front Action");
            var seed = Seed(60, roll => Plain(roll) && roll.Achievement >= 5);
            var usual = Roll(table, friend, "medicine", 60, seed).Roll.Achievement;
            Assert.AreEqual(usual + 3, Roll(Art(table, hero, "mechanic-2", friend), friend, "medicine", 60, seed).Roll.Achievement);
            Assert.AreEqual(usual - 3, Roll(Art(table, hero, "mechanic-1", friend), friend, "medicine", 60, seed).Roll.Achievement);
            Assert.AreEqual(-20, GmArts.Bonus(Art(table, hero, "operator-7", friend).Token(friend.TokenId), "medicine"));
        }

        [Test]
        public void FormationsAndDefencesShiftAttacks()
        {
            var hero = Hero();
            var friend = Friend();
            var foe = Foe();
            var table = Table(1, hero, friend, foe);
            int Shift(GmSession at, SessionToken by, SessionToken on) => GmArts.AttackBonus(at.Token(by.TokenId), at.Token(on.TokenId));
            Assert.AreEqual(10, Shift(Art(table, hero, "commander-2"), friend, foe));
            Assert.AreEqual(-10, Shift(Art(table, hero, "commander-3"), foe, friend));
            Assert.AreEqual(-20, Shift(Art(table, hero, "grappler-6"), foe, hero));
            Assert.AreEqual(0, Shift(Art(table, hero, "grappler-6"), foe, friend));

            var tired = hero.With(seriousWound: 30, moving: GmRules.Full);
            Assert.AreEqual((30, 60), (tired.ConditionMinus, GmRules.MovePenalty(tired)));
            var up = Art(Art(Table(1, tired), tired, "common-3"), tired, "scout-7").Token(tired.TokenId);
            Assert.AreEqual((0, 0), (up.ConditionMinus, GmRules.MovePenalty(up)));
        }

        [Test]
        public void ShotsUseTheirCards()
        {
            var hero = Hero();
            GmSession Fire(GmSession at, SessionToken on, int seed) =>
                GmRules.Attack(at, hero.TokenId, on.TokenId, NoSheet, Rules, PythonRandom.Seed(seed), 200);

            var plated = Foe(8, 5);
            var pinhole = Fire(Art(Table(1, hero, plated), hero, "sniper-5"), plated, 3);
            Assert.IsTrue(pinhole.Log.Any(line => line.Contains("[Pinhole Shot]")));
            Assert.IsEmpty(pinhole.Token(hero.TokenId).Effects);

            var maimed = Enumerable.Range(1, 30).Select(seed => Fire(Art(Table(1, hero, plated), hero, "sniper-2"), plated, seed)).ToList();
            Assert.IsTrue(maimed.Any(after => after.Log.Any(line => line.Contains("[Serious Wounds]"))));
            Assert.IsTrue(maimed.All(after => after.Log.Any(line => line.Contains("[Serious Wounds]")) == (after.Token(hero.TokenId).Effects.Count == 0)),
                "kept until it counts");

            var tough = Foe();
            var soft = Enumerable.Range(1, 20).Select(seed => Fire(Art(Table(1, hero, tough), tough, "assault-7"), tough, seed)).ToList();
            Assert.IsTrue(soft.Any(after => after.Log.Any(line => line.Contains("[Nine Lives]"))));
            Assert.IsTrue(soft.All(after => after.Log.Any(line => line.Contains("[Nine Lives]")) == (after.Token(tough.TokenId).Effects.Count == 0)));

            var sheet = new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 8), "grappler", "sniper",
                new[] { new GundogArtPick("grappler-8", "assault-rifle") }, new Dictionary<string, int>(),
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");
            Assert.That(GmArts.Masters(hero, sheet, PythonRandom.Seed(1)), Is.InRange(1, 6));
            Assert.AreEqual(0, GmArts.Masters(Hero(null), sheet, PythonRandom.Seed(1)));
        }

        [Test]
        public void ExtraActionsAreOnlyForWhatTheyName()
        {
            var hero = Hero();
            var foe = Foe();
            var own = new HashSet<string> { hero.TokenId };
            GmSession Play(GmSession at, string kind, string label = null) => GmTable.Play(at,
                new TableCommand(kind, hero.TokenId, label: label, targetId: foe.TokenId), own, NoSheet, Rules, PythonRandom.Seed(2));

            var table = Art(Table(1, hero, foe), hero, "assault-1");
            var once = Play(table, TableCommand.Attack);
            Assert.AreEqual((0, 1), (once.Token(hero.TokenId).ActionsLeft, once.Token(hero.TokenId).Effects.Count), "the action goes first");
            Assert.Throws<ValidationException>(() => Play(once, TableCommand.Check, "Tactics"));
            var twice = Play(once, TableCommand.Attack);
            Assert.IsEmpty(twice.Token(hero.TokenId).Effects);
            Assert.Throws<ValidationException>(() => Play(twice, TableCommand.Attack));

            var ordered = Table(1, hero, foe).With(order: new[] { foe.TokenId, hero.TokenId });
            CollectionAssert.AreEqual(new[] { hero.TokenId, foe.TokenId }, Art(ordered, hero, "assault-2").Order);
            Assert.Throws<ValidationException>(() => Art(Table(1, hero, foe), hero, "assault-2"), "no order yet");
        }

        [Test]
        public void GettingUpRevivingAndWhatComesBackAfterAFight()
        {
            var hero = Hero();
            var friend = Friend();
            Assert.IsFalse(Art(Table(1, hero.With(dazed: true)), hero, "common-1").Token(hero.TokenId).Dazed);
            Assert.IsFalse(Art(Table(1, hero.With(unconscious: true)), hero, "common-1").Token(hero.TokenId).Unconscious);
            Assert.Throws<ValidationException>(() => Art(Table(1, hero.With(unconscious: true, durability: 0)), hero, "common-1"));
            Assert.Throws<ValidationException>(() => Art(Table(1, hero.With(unconscious: true)), hero, "assault-5"), "out cold");

            var dead = friend.With(dead: true, unconscious: true, durability: -1);
            var tried = Enumerable.Range(1, 40).Select(seed => GmArts.Play(Table(1, hero, dead), hero.TokenId,
                new GundogArtPick("medic-8"), dead.TokenId, PythonRandom.Seed(seed)).Token(dead.TokenId)).ToList();
            Assert.IsTrue(tried.Any(token => !token.Dead && token.Unconscious && token.LethalPassed));
            Assert.Throws<ValidationException>(() => Art(Table(1, hero, friend.With(dead: true)), hero, "medic-8", friend), "killed outright");

            var waiting = Art(Art(Table(1, hero, friend), hero, "commander-8", friend), hero, "assault-6");
            var over = GmTable.EndFight(waiting);
            CollectionAssert.AreEqual(new[] { "assault-6" }, over.Token(hero.TokenId).ArtsUsed, "the unused card comes back, the spent round does not");
            Assert.IsTrue(over.Tokens.All(token => token.Effects.Count == 0));
        }

        [Test]
        public void FirstAidAndKnowledgeChangeTheAction()
        {
            var medic = Hero().With(meds: new[] { new TokenMed("salewa-first-aid-kit", 4, 0, 4, true, 1) });
            var hurt = Friend().With(bleeds: new[] { "5D6" });
            var own = new HashSet<string> { medic.TokenId };
            GmSession Treat(GmSession at) => GmTable.Play(at, new TableCommand(TableCommand.Aid, medic.TokenId, targetId: hurt.TokenId,
                artKey: "salewa-first-aid-kit"), own, NoSheet, Rules, PythonRandom.Seed(5));
            var table = Treat(Treat(Art(Table(1, medic, hurt), medic, "medic-5")));
            Assert.AreEqual(2, table.Token(medic.TokenId).Meds.Single().Left, "twice in one round");
            Assert.Throws<ValidationException>(() => Treat(table));

            var sheet = new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => stat.StatId == Gundog.Intellect ? 10 : 3),
                "operator", "commander", null, new Dictionary<string, int> { ["knowledge"] = 3 },
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");
            var hero = Hero();
            var entry = GmRules.Palette(hero, sheet, Rules).First(item => item.Label == "Athletics");
            var known = GmArts.Check(Art(Table(0, hero), hero, "operator-2"), hero.TokenId, entry, 0, sheet, Rules, PythonRandom.Seed(1));
            StringAssert.Contains("Athletics by Knowledge", known.Session.Log.Last());
            StringAssert.Contains($"{sheet.SkillValue("knowledge")}%", known.Session.Log.Last());
            Assert.IsEmpty(known.Session.Token(hero.TokenId).Effects);
        }
    }
}
