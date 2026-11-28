using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// Turns quests.json into quest definitions, checking every item_id, trader_id and map_id it names against
    /// the catalog, the traders and the maps, plus the requires_quest_id chain (unknown ids and cycles are
    /// refused). A kill objective's enemy must be "any", "scav", or one of <c>enemyIds</c> (gear.json mob ids) when
    /// those are given. Unity-only content, the same precedent as <see cref="LocationLoader"/>.
    /// </summary>
    public static class QuestLoader
    {
        public static IReadOnlyList<QuestDefinition> Parse(JObject document,
            IReadOnlyDictionary<string, ItemDefinition> catalog, IReadOnlyList<TraderDefinition> traders,
            IReadOnlyDictionary<string, MapDefinition> maps, IReadOnlyCollection<string> enemyIds = null)
        {
            if (!(document["quests"] is JArray rows))
            {
                throw new GameDataException("Quest database must contain a quests list.");
            }

            var traderIds = new HashSet<string>(traders.Select(trader => trader.TraderId));
            var quests = new List<QuestDefinition>();
            try
            {
                foreach (var row in rows)
                {
                    var quest = ReadQuest(row, catalog, traderIds, maps, enemyIds);
                    if (quests.Any(existing => existing.QuestId == quest.QuestId))
                    {
                        throw new ValidationException($"Duplicate quest_id: {quest.QuestId}.");
                    }

                    quests.Add(quest);
                }

                if (quests.Count > QuestLimits.MaxQuests)
                {
                    throw new ValidationException($"At most {QuestLimits.MaxQuests} quests are supported.");
                }

                CheckChain(quests);
            }
            catch (ValidationException error)
            {
                throw new GameDataException($"Cannot load the quest database:\n{error.Message}", error);
            }

            return quests;
        }

        public static IReadOnlyList<QuestDefinition> Load(IReadOnlyDictionary<string, ItemDefinition> catalog,
            IReadOnlyList<TraderDefinition> traders, IReadOnlyDictionary<string, MapDefinition> maps) =>
            Parse(GameDataLoader.Load(GameDataFile.Quests), catalog, traders, maps,
                GearLoader.Load(catalog).Mobs.Keys.ToList());

        private static QuestDefinition ReadQuest(JToken token, IReadOnlyDictionary<string, ItemDefinition> catalog,
            HashSet<string> traderIds, IReadOnlyDictionary<string, MapDefinition> maps,
            IReadOnlyCollection<string> enemyIds)
        {
            var quest = Obj(token, "Each quest");
            var id = Str(quest["quest_id"], "quest_id");
            try
            {
                var traderId = Str(quest["trader_id"], "trader_id");
                if (!traderIds.Contains(traderId))
                {
                    throw new ValidationException($"unknown trader_id {traderId}.");
                }

                var requires = quest["requires_quest_id"] == null || quest["requires_quest_id"].Type == JTokenType.Null
                    ? null
                    : Str(quest["requires_quest_id"], "requires_quest_id");

                var objectives = Arr(quest["objectives"], "objectives")
                    .Select(entry => ReadObjective(entry, catalog, traderIds, maps, enemyIds)).ToList();

                var rewardItemIds = quest["reward_item_ids"] == null
                    ? new List<string>()
                    : Arr(quest["reward_item_ids"], "reward_item_ids").Select(entry => Str(entry, "reward item_id")).ToList();
                foreach (var itemId in rewardItemIds)
                {
                    if (!catalog.ContainsKey(itemId))
                    {
                        throw new ValidationException($"reward_item_ids names unknown item {itemId}.");
                    }
                }

                return new QuestDefinition(id, traderId, Str(quest["name"], "name"),
                    quest["description"] == null ? "" : Str(quest["description"], "description"),
                    requires, objectives,
                    quest["reward_money"] == null ? 0 : Int(quest["reward_money"], "reward_money"),
                    quest["reward_standing"] == null ? 0 : Int(quest["reward_standing"], "reward_standing"),
                    rewardItemIds);
            }
            catch (ValidationException error)
            {
                throw new ValidationException($"{id}: {error.Message}");
            }
        }

        private static QuestObjective ReadObjective(JToken token, IReadOnlyDictionary<string, ItemDefinition> catalog,
            HashSet<string> traderIds, IReadOnlyDictionary<string, MapDefinition> maps,
            IReadOnlyCollection<string> enemyIds)
        {
            var row = Obj(token, "Each objective");
            var kind = Str(row["type"], "objective type");
            switch (kind)
            {
                case QuestObjectiveKinds.DeliverItem:
                {
                    var itemId = Str(row["item_id"], "objective item_id");
                    if (!catalog.ContainsKey(itemId))
                    {
                        throw new ValidationException($"deliver_item names unknown item {itemId}.");
                    }

                    return new QuestObjective(kind, itemId: itemId, count: Int(row["count"], "objective count"));
                }

                case QuestObjectiveKinds.ExtractFromMap:
                {
                    var mapId = Str(row["map_id"], "objective map_id");
                    if (!maps.ContainsKey(mapId))
                    {
                        throw new ValidationException($"extract_from_map names unknown map {mapId}.");
                    }

                    return new QuestObjective(kind, mapId: mapId);
                }

                case QuestObjectiveKinds.SpendWithTrader:
                {
                    var traderId = Str(row["trader_id"], "objective trader_id");
                    if (!traderIds.Contains(traderId))
                    {
                        throw new ValidationException($"spend_with_trader names unknown trader {traderId}.");
                    }

                    return new QuestObjective(kind, traderId: traderId,
                        minSpent: Long(row["min_spent"], "objective min_spent"));
                }

                case QuestObjectiveKinds.ReachStanding:
                {
                    var traderId = Str(row["trader_id"], "objective trader_id");
                    if (!traderIds.Contains(traderId))
                    {
                        throw new ValidationException($"reach_standing names unknown trader {traderId}.");
                    }

                    return new QuestObjective(kind, traderId: traderId,
                        minStanding: Int(row["min_standing"], "objective min_standing"));
                }

                case QuestObjectiveKinds.Kill:
                {
                    var enemy = Str(row["enemy"], "objective enemy");
                    if (enemy != QuestObjectiveKinds.AnyEnemy && enemy != Enemy.ScavId
                        && enemyIds != null && !enemyIds.Contains(enemy))
                    {
                        throw new ValidationException($"kill names unknown enemy {enemy}.");
                    }

                    string mapId = null;
                    if (row["map_id"] != null && row["map_id"].Type != JTokenType.Null)
                    {
                        mapId = Str(row["map_id"], "objective map_id");
                        if (!maps.ContainsKey(mapId))
                        {
                            throw new ValidationException($"kill names unknown map {mapId}.");
                        }
                    }

                    return new QuestObjective(kind, enemy: enemy, count: Int(row["count"], "objective count"), mapId: mapId);
                }

                default:
                    throw new ValidationException($"Unknown objective type: {kind}.");
            }
        }

        /// <summary>Refuses a requires_quest_id chain that could never finish: an unknown id, or a cycle.</summary>
        private static void CheckChain(IReadOnlyList<QuestDefinition> quests)
        {
            var byId = quests.ToDictionary(quest => quest.QuestId);
            foreach (var quest in quests)
            {
                var seen = new HashSet<string> { quest.QuestId };
                var current = quest.RequiresQuestId;
                while (current != null)
                {
                    if (!byId.TryGetValue(current, out var next))
                    {
                        throw new ValidationException($"{quest.QuestId}: requires_quest_id names unknown quest {current}.");
                    }

                    if (!seen.Add(current))
                    {
                        throw new ValidationException($"{quest.QuestId}: requires_quest_id forms a cycle.");
                    }

                    current = next.RequiresQuestId;
                }
            }
        }

        // ---- strict readers ----

        private static JObject Obj(JToken token, string label) =>
            token as JObject ?? throw new ValidationException($"{label} must be an object.");

        private static JArray Arr(JToken token, string label) =>
            token as JArray ?? throw new ValidationException($"{label} must be a list.");

        private static string Str(JToken token, string label) =>
            token != null && token.Type == JTokenType.String
                ? token.Value<string>()
                : throw new ValidationException($"{label} must be text.");

        private static long Long(JToken token, string label)
        {
            if (token == null || token.Type != JTokenType.Integer)
            {
                throw new ValidationException($"{label} must be an integer.");
            }

            try
            {
                return token.Value<long>();
            }
            catch (OverflowException)
            {
                throw new ValidationException($"{label} is out of range.");
            }
        }

        private static int Int(JToken token, string label)
        {
            var value = Long(token, label);
            if (value < int.MinValue || value > int.MaxValue)
            {
                throw new ValidationException($"{label} is out of range.");
            }

            return (int)value;
        }
    }
}
