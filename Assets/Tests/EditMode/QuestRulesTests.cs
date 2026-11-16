using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>
    /// Quest availability, objective checks and turning a quest in. Unity-only content - see <see cref="QuestRules"/>.
    /// </summary>
    public sealed class QuestRulesTests
    {
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());

        private static int _next;
        private static string NewId() => (++_next).ToString("x32");
        private const string ProfileId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        private static Profile Bare() => Profile.CreateNew(ProfileId, "Ana");

        private static Profile WithBandages(int count) => Bare().With(
            stash: new StashGrid(10, 20, Enumerable.Range(0, count)
                .Select(i => ItemInstance.Create(NewId(), "army-bandage", i, 0))));

        private static QuestDefinition DeliverBandages(string questId = "q1", string requires = null, int count = 3) =>
            new QuestDefinition(questId, "prapor", "Debut", "", requires,
                new[] { new QuestObjective(QuestObjectiveKinds.DeliverItem, itemId: "army-bandage", count: count) },
                5000, 10, new string[0]);

        [Test]
        public void AQuestWithNoPrerequisiteIsAvailableFromTheStart()
        {
            Assert.IsTrue(QuestRules.IsAvailable(Bare(), DeliverBandages()));
        }

        [Test]
        public void AQuestIsNotAvailableUntilItsPrerequisiteIsCompleted()
        {
            var locked = DeliverBandages("q2", requires: "q1");
            var profile = Bare();

            Assert.IsFalse(QuestRules.IsAvailable(profile, locked));
            Assert.IsTrue(QuestRules.IsAvailable(profile.With(quests: profile.Quests.WithCompleted("q1")), locked));
        }

        [Test]
        public void ACompletedQuestIsNoLongerAvailable()
        {
            var quest = DeliverBandages();
            var profile = Bare();

            Assert.IsTrue(QuestRules.IsAvailable(profile, quest));
            Assert.IsFalse(QuestRules.IsAvailable(profile.With(quests: profile.Quests.WithCompleted("q1")), quest));
        }

        [Test]
        public void DeliverItemObjectiveNeedsAtLeastTheRequiredCountInTheStash()
        {
            var objective = new QuestObjective(QuestObjectiveKinds.DeliverItem, itemId: "army-bandage", count: 3);

            Assert.IsFalse(QuestRules.ObjectiveMet(WithBandages(2), objective));
            Assert.IsTrue(QuestRules.ObjectiveMet(WithBandages(3), objective));
            Assert.IsTrue(QuestRules.ObjectiveMet(WithBandages(4), objective), "more than enough still counts");
        }

        [Test]
        public void ExtractFromMapObjectiveReadsTheProfilesExtractedMaps()
        {
            var objective = new QuestObjective(QuestObjectiveKinds.ExtractFromMap, mapId: "customs");
            var profile = Bare();

            Assert.IsFalse(QuestRules.ObjectiveMet(profile, objective));
            Assert.IsTrue(QuestRules.ObjectiveMet(
                profile.With(quests: profile.Quests.WithExtractedMap("customs")), objective));
        }

        [Test]
        public void SpendAndStandingObjectivesReadTheTradersState()
        {
            var spend = new QuestObjective(QuestObjectiveKinds.SpendWithTrader, traderId: "prapor", minSpent: 1000);
            var standing = new QuestObjective(QuestObjectiveKinds.ReachStanding, traderId: "prapor", minStanding: 20);
            var profile = Bare();

            Assert.IsFalse(QuestRules.ObjectiveMet(profile, spend));
            Assert.IsFalse(QuestRules.ObjectiveMet(profile, standing));

            var state = new TraderState("prapor", 1000, 20, null);
            var funded = TradingRules.WithState(profile, state);

            Assert.IsTrue(QuestRules.ObjectiveMet(funded, spend));
            Assert.IsTrue(QuestRules.ObjectiveMet(funded, standing));
        }

        [Test]
        public void TurningInRemovesDeliveredItemsPaysOutAndRaisesStandingAndMarksItComplete()
        {
            var quest = DeliverBandages();
            var profile = WithBandages(4).With(
                traders: new[] { new TraderState("prapor", 0, 5, null) });

            var done = QuestRules.TurnIn(profile, quest, Catalog);

            Assert.AreEqual(1, done.Stash.Stash.Count(item => item.ItemId == "army-bandage"), "3 of 4 delivered");
            Assert.AreEqual(profile.Money + 5000, done.Money);
            Assert.AreEqual(15, TradingRules.StateOf(done, "prapor").Standing, "5 + the quest's 10");
            CollectionAssert.Contains(done.Quests.CompletedQuestIds, "q1");
        }

        [Test]
        public void TurningInGivesTheRewardItemsASpotInTheStash()
        {
            var quest = new QuestDefinition("q1", "prapor", "Gift", "", null,
                new[] { new QuestObjective(QuestObjectiveKinds.ExtractFromMap, mapId: "customs") },
                0, 0, new[] { "duct-tape" });
            var profile = Bare();
            profile = profile.With(quests: profile.Quests.WithExtractedMap("customs"));

            var done = QuestRules.TurnIn(profile, quest, Catalog);

            Assert.IsTrue(done.Stash.Stash.Any(item => item.ItemId == "duct-tape"));
        }

        [Test]
        public void TurningInRefusesAndChangesNothingWhenAnObjectiveIsNotMet()
        {
            var quest = DeliverBandages();
            var profile = WithBandages(2);

            var error = Assert.Throws<ValidationException>(() => QuestRules.TurnIn(profile, quest, Catalog));

            StringAssert.Contains("not yet met", error.Message);
            Assert.AreEqual(2, profile.Stash.Stash.Count);
        }

        [Test]
        public void TurningInTwiceRefusesTheSecondTimeBecauseItIsAlreadyComplete()
        {
            var quest = DeliverBandages();
            var done = QuestRules.TurnIn(WithBandages(3), quest, Catalog);

            var error = Assert.Throws<ValidationException>(() => QuestRules.TurnIn(done, quest, Catalog));

            StringAssert.Contains("not available", error.Message);
        }
    }
}
