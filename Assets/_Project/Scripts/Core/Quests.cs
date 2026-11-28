using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>Bounds on quest data.</summary>
    public static class QuestLimits
    {
        public const int MaxQuests = 2000;
        public const int MaxObjectives = 20;
        public const int MaxNameLength = 80;
        public const int MaxDescriptionLength = 500;
        public const int MaxDeliverCount = 1000;
        public const int MaxRewardItems = 20;
        public const int MaxKillCount = 1000;
    }

    /// <summary>What a quest objective checks.</summary>
    public static class QuestObjectiveKinds
    {
        public const string DeliverItem = "deliver_item";
        public const string ExtractFromMap = "extract_from_map";
        public const string SpendWithTrader = "spend_with_trader";
        public const string ReachStanding = "reach_standing";
        public const string Kill = "kill";

        /// <summary>A <see cref="Kill"/> target meaning any enemy at all.</summary>
        public const string AnyEnemy = "any";

        public static readonly IReadOnlyList<string> All = new[]
        {
            DeliverItem, ExtractFromMap, SpendWithTrader, ReachStanding, Kill,
        };
    }

    /// <summary>
    /// One condition a quest needs met. Only the fields its <see cref="Kind"/> uses are set - the same
    /// discriminated-by-kind shape as <see cref="RouteNode"/>.
    /// </summary>
    public sealed class QuestObjective
    {
        public QuestObjective(string kind, string itemId = null, int? count = null, string mapId = null,
            string traderId = null, long? minSpent = null, int? minStanding = null, string enemy = null)
        {
            if (!QuestObjectiveKinds.All.Contains(kind))
            {
                throw new ValidationException($"Unknown quest objective type: {kind}.");
            }

            Kind = kind;
            switch (kind)
            {
                case QuestObjectiveKinds.DeliverItem:
                    ItemId = Validate.Identifier(itemId, "objective item_id");
                    Count = Validate.Integer(count ?? 0, "objective count", 1, QuestLimits.MaxDeliverCount);
                    break;
                case QuestObjectiveKinds.ExtractFromMap:
                    MapId = Validate.Identifier(mapId, "objective map_id");
                    break;
                case QuestObjectiveKinds.SpendWithTrader:
                    TraderId = Validate.Identifier(traderId, "objective trader_id");
                    if (minSpent == null || minSpent < 0 || minSpent > CharacterSheet.MaxSpent)
                    {
                        throw new ValidationException("objective min_spent is out of range.");
                    }

                    MinSpent = minSpent.Value;
                    break;
                case QuestObjectiveKinds.ReachStanding:
                    TraderId = Validate.Identifier(traderId, "objective trader_id");
                    MinStanding = Validate.Integer(minStanding ?? 0, "objective min_standing",
                        -CharacterSheet.MaxStanding, CharacterSheet.MaxStanding);
                    break;
                case QuestObjectiveKinds.Kill:
                    // Mob ids are gear.json's own (bossBully, ...), so text rather than a lowercase identifier.
                    Enemy = Validate.Text(enemy, "objective enemy", 60);
                    Count = Validate.Integer(count ?? 0, "objective count", 1, QuestLimits.MaxKillCount);
                    MapId = string.IsNullOrEmpty(mapId) ? null : Validate.Identifier(mapId, "objective map_id");
                    break;
            }
        }

        public string Kind { get; }
        public string ItemId { get; }
        public int Count { get; }
        public string MapId { get; }
        public string TraderId { get; }
        public long MinSpent { get; }
        public int MinStanding { get; }

        /// <summary>
        /// For <see cref="QuestObjectiveKinds.Kill"/>: <see cref="QuestObjectiveKinds.AnyEnemy"/>,
        /// <see cref="Core.Enemy.ScavId"/>, or a gear.json mob id. <see cref="MapId"/> is null for "on any map".
        /// </summary>
        public string Enemy { get; }

        /// <summary>Whether a kill of <paramref name="enemyId"/> on <paramref name="mapId"/> counts toward this objective.</summary>
        public bool CountsKill(string enemyId, string mapId) =>
            Kind == QuestObjectiveKinds.Kill
            && (Enemy == QuestObjectiveKinds.AnyEnemy || Enemy == enemyId)
            && (MapId == null || MapId == mapId);
    }

    /// <summary>
    /// One quest a trader offers: what proves it done, and what it pays. Needs no separate "accept" step - it is
    /// available once its prerequisite (if any) is complete, and turned in once every objective is met. Unity-only
    /// content, the same precedent as <see cref="LocationGraph"/>: the Python build has no quest system to port.
    /// </summary>
    public sealed class QuestDefinition
    {
        public QuestDefinition(string questId, string traderId, string name, string description,
            string requiresQuestId, IEnumerable<QuestObjective> objectives,
            int rewardMoney, int rewardStanding, IEnumerable<string> rewardItemIds)
        {
            QuestId = Validate.Identifier(questId, "quest_id");
            TraderId = Validate.Identifier(traderId, "trader_id");
            Name = Validate.Text(name, "Quest name", QuestLimits.MaxNameLength);
            Description = Validate.Text(description ?? "", "Quest description",
                QuestLimits.MaxDescriptionLength, allowEmpty: true);
            RequiresQuestId = string.IsNullOrEmpty(requiresQuestId)
                ? null
                : Validate.Identifier(requiresQuestId, "requires_quest_id");

            Objectives = (objectives ?? Enumerable.Empty<QuestObjective>()).ToList();
            if (Objectives.Count < 1 || Objectives.Count > QuestLimits.MaxObjectives)
            {
                throw new ValidationException($"{Name} needs 1 to {QuestLimits.MaxObjectives} objectives.");
            }

            RewardMoney = Validate.Integer(rewardMoney, "reward_money", 0, CoreLimits.MaxMoney);
            RewardStanding = Validate.Integer(rewardStanding, "reward_standing",
                -CharacterSheet.MaxStanding, CharacterSheet.MaxStanding);
            RewardItemIds = (rewardItemIds ?? Enumerable.Empty<string>())
                .Select(id => Validate.Identifier(id, "reward item_id")).ToList();
            if (RewardItemIds.Count > QuestLimits.MaxRewardItems)
            {
                throw new ValidationException($"{Name} may reward at most {QuestLimits.MaxRewardItems} items.");
            }
        }

        public string QuestId { get; }
        public string TraderId { get; }
        public string Name { get; }
        public string Description { get; }

        /// <summary>Another quest's id that must be completed first, or null if this one is open from the start.</summary>
        public string RequiresQuestId { get; }

        public IReadOnlyList<QuestObjective> Objectives { get; }
        public int RewardMoney { get; }
        public int RewardStanding { get; }
        public IReadOnlyList<string> RewardItemIds { get; }
    }
}
