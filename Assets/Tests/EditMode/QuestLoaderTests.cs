using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>The shipped quests.json, and what QuestLoader accepts or refuses.</summary>
    public sealed class QuestLoaderTests
    {
        private static (System.Collections.Generic.Dictionary<string, ItemDefinition> Catalog,
            System.Collections.Generic.IReadOnlyList<TraderDefinition> Traders,
            System.Collections.Generic.Dictionary<string, MapDefinition> Maps) World()
        {
            var catalog = CatalogLoader.Load();
            return (catalog, TraderLoader.Load(catalog), MapLoader.LoadMaps(catalog));
        }

        [Test]
        public void TheShippedFileLoadsWithEveryReferenceValid()
        {
            var (catalog, traders, maps) = World();

            var quests = QuestLoader.Load(catalog, traders, maps);

            Assert.AreEqual(5, quests.Count);
            Assert.IsTrue(quests.Any(quest => quest.QuestId == "prapor-debut" && quest.RequiresQuestId == null));
            var chained = quests.Single(quest => quest.QuestId == "prapor-shootout-package");
            Assert.AreEqual("prapor-debut", chained.RequiresQuestId);
            Assert.AreEqual(QuestObjectiveKinds.ExtractFromMap, chained.Objectives.Single().Kind);
            Assert.AreEqual("customs", chained.Objectives.Single().MapId);
        }

        [Test]
        public void AnUnknownTraderIdIsRefusedWithTheQuestId()
        {
            var (catalog, traders, maps) = World();
            var document = Document(@"{""quest_id"":""q1"",""trader_id"":""nobody"",""name"":""N"",
                ""requires_quest_id"":null,
                ""objectives"":[{""type"":""extract_from_map"",""map_id"":""customs""}],
                ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}");

            var error = Assert.Throws<GameDataException>(() => QuestLoader.Parse(document, catalog, traders, maps));

            StringAssert.Contains("q1", error.Message);
            StringAssert.Contains("nobody", error.Message);
        }

        [Test]
        public void AnUnknownItemInADeliverObjectiveIsRefused()
        {
            var (catalog, traders, maps) = World();
            var document = Document(@"{""quest_id"":""q1"",""trader_id"":""prapor"",""name"":""N"",
                ""requires_quest_id"":null,
                ""objectives"":[{""type"":""deliver_item"",""item_id"":""no-such-item"",""count"":1}],
                ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}");

            var error = Assert.Throws<GameDataException>(() => QuestLoader.Parse(document, catalog, traders, maps));

            StringAssert.Contains("no-such-item", error.Message);
        }

        [Test]
        public void AnUnknownMapInAnExtractObjectiveIsRefused()
        {
            var (catalog, traders, maps) = World();
            var document = Document(@"{""quest_id"":""q1"",""trader_id"":""prapor"",""name"":""N"",
                ""requires_quest_id"":null,
                ""objectives"":[{""type"":""extract_from_map"",""map_id"":""nowhere""}],
                ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}");

            var error = Assert.Throws<GameDataException>(() => QuestLoader.Parse(document, catalog, traders, maps));

            StringAssert.Contains("nowhere", error.Message);
        }

        [Test]
        public void AnUnknownRequiresQuestIdIsRefused()
        {
            var (catalog, traders, maps) = World();
            var document = Document(@"{""quest_id"":""q1"",""trader_id"":""prapor"",""name"":""N"",
                ""requires_quest_id"":""ghost"",
                ""objectives"":[{""type"":""extract_from_map"",""map_id"":""customs""}],
                ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}");

            var error = Assert.Throws<GameDataException>(() => QuestLoader.Parse(document, catalog, traders, maps));

            StringAssert.Contains("ghost", error.Message);
        }

        [Test]
        public void ARequiresQuestIdCycleIsRefused()
        {
            var (catalog, traders, maps) = World();
            var document = JObject.Parse(@"{""schema_version"":1,""quests"":[" +
                @"{""quest_id"":""a"",""trader_id"":""prapor"",""name"":""A"",""requires_quest_id"":""b"",
                    ""objectives"":[{""type"":""extract_from_map"",""map_id"":""customs""}],
                    ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}," +
                @"{""quest_id"":""b"",""trader_id"":""prapor"",""name"":""B"",""requires_quest_id"":""a"",
                    ""objectives"":[{""type"":""extract_from_map"",""map_id"":""customs""}],
                    ""reward_money"":0,""reward_standing"":0,""reward_item_ids"":[]}]}");

            var error = Assert.Throws<GameDataException>(() => QuestLoader.Parse(document, catalog, traders, maps));

            StringAssert.Contains("cycle", error.Message);
        }

        [Test]
        public void AMissingQuestsListIsRefused()
        {
            var (catalog, traders, maps) = World();

            Assert.Throws<GameDataException>(
                () => QuestLoader.Parse(JObject.Parse(@"{""schema_version"":1}"), catalog, traders, maps));
        }

        private static JObject Document(string quest) =>
            JObject.Parse(@"{""schema_version"":1,""quests"":[" + quest + "]}");
    }
}
