using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// Which quests a character can see and turn in, and what turning one in changes - as pure functions of a
    /// profile and the quest catalog. The C# side of nothing in particular: this is Unity-only, see
    /// <see cref="QuestDefinition"/>.
    /// </summary>
    public static class QuestRules
    {
        /// <summary>A quest shows once its prerequisite (if any) is complete, until it is completed itself.</summary>
        public static bool IsAvailable(Profile profile, QuestDefinition quest) =>
            !profile.Quests.CompletedQuestIds.Contains(quest.QuestId)
            && (quest.RequiresQuestId == null || profile.Quests.CompletedQuestIds.Contains(quest.RequiresQuestId));

        /// <summary>Whether objective <paramref name="index"/> of <paramref name="quest"/> is currently met.</summary>
        public static bool ObjectiveMet(Profile profile, QuestDefinition quest, int index)
        {
            var objective = quest.Objectives[index];
            return objective.Kind == QuestObjectiveKinds.Kill
                ? profile.Quests.KillsFor(quest.QuestId, index) >= objective.Count
                : ObjectiveMet(profile, objective);
        }

        /// <summary>
        /// Whether one objective is currently met. A kill objective's progress belongs to its quest, so it needs
        /// the <see cref="ObjectiveMet(Profile, QuestDefinition, int)"/> overload; here it is never met.
        /// </summary>
        public static bool ObjectiveMet(Profile profile, QuestObjective objective)
        {
            switch (objective.Kind)
            {
                case QuestObjectiveKinds.DeliverItem:
                    return profile.Stash.Stash.Count(item => item.ItemId == objective.ItemId) >= objective.Count;
                case QuestObjectiveKinds.ExtractFromMap:
                    return profile.Quests.ExtractedMapIds.Contains(objective.MapId);
                case QuestObjectiveKinds.SpendWithTrader:
                    return TradingRules.StateOf(profile, objective.TraderId).Spent >= objective.MinSpent;
                case QuestObjectiveKinds.ReachStanding:
                    return TradingRules.StateOf(profile, objective.TraderId).Standing >= objective.MinStanding;
                default:
                    return false;
            }
        }

        /// <summary>Why <see cref="TurnIn"/> would refuse, or null when every objective is met.</summary>
        public static string TurnInError(Profile profile, QuestDefinition quest)
        {
            if (!IsAvailable(profile, quest))
            {
                return $"{quest.Name} is not available.";
            }

            var missing = Enumerable.Range(0, quest.Objectives.Count).Where(index => !ObjectiveMet(profile, quest, index))
                .Select(index => quest.Objectives[index]).FirstOrDefault();
            return missing == null ? null : $"{quest.Name}: objective not yet met ({Describe(missing)}).";
        }

        /// <summary>
        /// Turns in a quest: items an objective asked to deliver leave the stash, reward items and money are
        /// added, standing with the quest's trader rises by the reward, and the quest is marked complete.
        /// Everything changes together in the one profile that comes back, or nothing does.
        /// </summary>
        public static Profile TurnIn(Profile profile, QuestDefinition quest,
            IReadOnlyDictionary<string, ItemDefinition> catalog, Func<string> newInstanceId = null)
        {
            var error = TurnInError(profile, quest);
            if (error != null)
            {
                throw new ValidationException(error);
            }

            var blocked = ProfileRules.StashEditError(profile);
            if (blocked != null)
            {
                throw new ValidationException(blocked);
            }

            var stash = profile.Stash;
            foreach (var objective in quest.Objectives.Where(o => o.Kind == QuestObjectiveKinds.DeliverItem))
            {
                var remaining = objective.Count;
                var kept = new List<ItemInstance>();
                foreach (var item in stash.Stash)
                {
                    if (remaining > 0 && item.ItemId == objective.ItemId)
                    {
                        remaining--;
                        continue;
                    }

                    kept.Add(item);
                }

                stash = stash.With(kept);
            }

            var makeId = newInstanceId ?? NewInstanceId;
            foreach (var itemId in quest.RewardItemIds)
            {
                var spot = PlacementRules.FirstFit(stash, catalog, itemId)
                    ?? throw new ValidationException($"No space in the stash for the reward: {catalog[itemId].Name}.");
                var item = ItemInstance.Create(makeId(), itemId, spot.X, spot.Y, spot.Rotation);
                stash = stash.With(stash.Stash.Concat(new[] { item }));
            }

            var money = (long)profile.Money + quest.RewardMoney;
            if (money > CoreLimits.MaxMoney)
            {
                throw new ValidationException(
                    $"That reward would exceed the maximum balance of {TradingRules.Roubles(CoreLimits.MaxMoney)}.");
            }

            var state = TradingRules.StateOf(profile, quest.TraderId);
            var standing = Math.Max(-CharacterSheet.MaxStanding,
                Math.Min(CharacterSheet.MaxStanding, state.Standing + quest.RewardStanding));
            var updatedState = TradingRules.WithStanding(state, standing);

            var withChanges = profile.With(stash: stash, money: (int)money,
                quests: profile.Quests.WithCompleted(quest.QuestId));
            return TradingRules.WithState(withChanges, updatedState, profile);
        }

        /// <summary>
        /// Counts one extraction's kills (<see cref="Enemy.EnemyId"/> to count, made on <paramref name="mapId"/>)
        /// toward every kill objective of every quest available right now, each capped at its target.
        /// </summary>
        public static Profile CreditKills(Profile profile, IEnumerable<QuestDefinition> quests, string mapId,
            IReadOnlyDictionary<string, int> kills)
        {
            if (kills == null || kills.Count == 0)
            {
                return profile;
            }

            var progress = profile.Quests;
            foreach (var quest in quests.Where(candidate => IsAvailable(profile, candidate)))
            {
                for (var index = 0; index < quest.Objectives.Count; index++)
                {
                    var objective = quest.Objectives[index];
                    if (objective.Kind != QuestObjectiveKinds.Kill)
                    {
                        continue;
                    }

                    var earned = kills.Where(pair => objective.CountsKill(pair.Key, mapId)).Sum(pair => pair.Value);
                    var before = progress.KillsFor(quest.QuestId, index);
                    var after = Math.Min(objective.Count, before + earned);
                    if (after != before)
                    {
                        progress = progress.WithKills(quest.QuestId, index, after);
                    }
                }
            }

            return progress == profile.Quests ? profile : profile.With(quests: progress);
        }

        private static string Describe(QuestObjective objective)
        {
            switch (objective.Kind)
            {
                case QuestObjectiveKinds.DeliverItem: return $"deliver {objective.Count}x {objective.ItemId}";
                case QuestObjectiveKinds.ExtractFromMap: return $"extract from {objective.MapId}";
                case QuestObjectiveKinds.SpendWithTrader: return $"spend {objective.MinSpent} with {objective.TraderId}";
                case QuestObjectiveKinds.ReachStanding: return $"reach standing {objective.MinStanding} with {objective.TraderId}";
                case QuestObjectiveKinds.Kill:
                    return $"kill {objective.Count}x {objective.Enemy}" + (objective.MapId == null ? "" : $" on {objective.MapId}");
                default: return objective.Kind;
            }
        }

        private static string NewInstanceId() => Guid.NewGuid().ToString("N");
    }
}
