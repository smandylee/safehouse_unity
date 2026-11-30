using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// The character-sheet vocabulary a profile is made of: body parts, conditions, bio fields, abilities.
    /// The C# side of the Python config.py constants, in the same order (the order is the JSON key order).
    /// </summary>
    public static class CharacterSheet
    {
        public const int MaxHealth = 440;
        public const int MaxNameLength = 40;
        public const int MaxBioLength = 40;
        public const int MaxCharacters = 10;
        public const int MaxTraderStates = 200;
        public const int MaxOfferPurchases = 1000;
        public const int MaxPurchaseCount = 1_000_000;
        public const long MaxSpent = 1_000_000_000_000;
        public const int MaxStanding = 1000;

        public const string Active = "active";
        public const string OnExpedition = "on_expedition";
        public const string Downed = "downed";

        /// <summary>
        /// Seated at an online GM table: the server set it when the character sat down, and settling the table (or
        /// the GM taking them off it) ends it. Until then the character is the table's - no expeditions, trades,
        /// stash or gear changes - so what the session writes back cannot clash with what was done alone.
        /// </summary>
        public const string AtTable = "at_table";

        public static readonly IReadOnlyList<string> Statuses = new[] { Active, OnExpedition, Downed, AtTable };

        /// <summary>The game's own split of <see cref="MaxHealth"/>.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, int>> BodyPartMaxHealth = new[]
        {
            new KeyValuePair<string, int>("head", 35),
            new KeyValuePair<string, int>("thorax", 85),
            new KeyValuePair<string, int>("stomach", 70),
            new KeyValuePair<string, int>("left_arm", 60),
            new KeyValuePair<string, int>("right_arm", 60),
            new KeyValuePair<string, int>("left_leg", 65),
            new KeyValuePair<string, int>("right_leg", 65),
        };

        public static IEnumerable<string> BodyParts => BodyPartMaxHealth.Select(pair => pair.Key);

        public static readonly IReadOnlyList<string> ConditionNames = new[] { "light_bleed", "heavy_bleed", "fracture" };

        public static readonly IReadOnlyList<string> BioFields = new[]
        {
            "nationality", "affiliation", "gender", "age", "blood_type",
            "height", "weight", "hair_color", "eye_color", "skin_color",
        };

        public static readonly IReadOnlyList<string> Abilities = new[]
        {
            "strength", "dexterity", "agility", "intelligence", "sense", "charisma", "constitution", "looks",
        };

        public const int AbilityBase = 5;
        public const int AbilityBonusPool = 10;
        public static readonly IReadOnlyList<int> AbilityTiers = new[] { 3, 5, 7, 10 };

        /// <summary>Bonus points a tier costs (negative: it gives points back).</summary>
        public static int AbilityCost(int tier)
        {
            switch (tier)
            {
                case 3: return -2;
                case 5: return 0;
                case 7: return 2;
                case 10: return 5;
                default: throw new ValidationException($"Ability scores must be one of {string.Join(", ", AbilityTiers)}.");
            }
        }

        public static int MaxHealthOf(string bodyPart) =>
            BodyPartMaxHealth.First(pair => pair.Key == bodyPart).Value;
    }

    /// <summary>How many of one trader offer were bought in one restock window.</summary>
    public sealed class OfferPurchase
    {
        public OfferPurchase(string offerId, long window, int count)
        {
            OfferId = Validate.Identifier(offerId, "offer_id");
            if (window < 0 || window > CharacterSheet.MaxSpent)
            {
                throw new ValidationException("Purchase window is out of range.");
            }

            Window = window;
            Count = Validate.Integer(count, "Purchase count", 0, CharacterSheet.MaxPurchaseCount);
        }

        public string OfferId { get; }
        public long Window { get; }
        public int Count { get; }
    }

    /// <summary>
    /// The last 〈조달〉 check on one offer (<see cref="GundogAcquisition"/>): a success opens it for good; a failure
    /// locks it for the restock window it was rolled in.
    /// </summary>
    public sealed class OfferAcquisition
    {
        public OfferAcquisition(string offerId, long window, bool success)
        {
            OfferId = Validate.Identifier(offerId, "offer_id");
            if (window < 0 || window > CharacterSheet.MaxSpent)
            {
                throw new ValidationException("Acquisition window is out of range.");
            }

            Window = window;
            Success = success;
        }

        public string OfferId { get; }
        public long Window { get; }
        public bool Success { get; }
    }

    /// <summary>
    /// A character's standing with one trader: spending, standing, this window's purchases, and the 〈조달〉
    /// checks made on their offers.
    /// </summary>
    public sealed class TraderState
    {
        public TraderState(string traderId, long spent, int standing, IEnumerable<OfferPurchase> purchases,
            IEnumerable<OfferAcquisition> acquisitions = null)
        {
            Acquisitions = (acquisitions ?? Enumerable.Empty<OfferAcquisition>()).ToList();
            if (Acquisitions.Count > TradeLimits.MaxOffers)
            {
                throw new ValidationException($"A trader may record at most {TradeLimits.MaxOffers} acquisitions.");
            }

            if (Acquisitions.Select(entry => entry.OfferId).Distinct().Count() != Acquisitions.Count)
            {
                throw new ValidationException("A trader lists an acquisition more than once.");
            }

            TraderId = Validate.Identifier(traderId, "trader_id");
            if (spent < 0 || spent > CharacterSheet.MaxSpent)
            {
                throw new ValidationException("Trader spending is out of range.");
            }

            Spent = spent;
            Standing = Validate.Integer(standing, "Trader standing", -CharacterSheet.MaxStanding, CharacterSheet.MaxStanding);
            Purchases = (purchases ?? Enumerable.Empty<OfferPurchase>()).ToList();
            if (Purchases.Count > CharacterSheet.MaxOfferPurchases)
            {
                throw new ValidationException($"A trader may record at most {CharacterSheet.MaxOfferPurchases} purchases.");
            }

            if (Purchases.Select(purchase => purchase.OfferId).Distinct().Count() != Purchases.Count)
            {
                throw new ValidationException("A trader lists an offer more than once.");
            }
        }

        public string TraderId { get; }
        public long Spent { get; }
        public int Standing { get; }
        public IReadOnlyList<OfferPurchase> Purchases { get; }
        public IReadOnlyList<OfferAcquisition> Acquisitions { get; }
    }

    /// <summary>
    /// A character's progress on the (Unity-only) quest system: which quests are done, and which maps have ever
    /// been extracted from - the one piece of history a quest can ask about that is not already on the profile
    /// (stash contents, trader spend/standing) or computable from it.
    /// </summary>
    public sealed class QuestProgress
    {
        public QuestProgress(IEnumerable<string> completedQuestIds, IEnumerable<string> extractedMapIds,
            IReadOnlyDictionary<string, int> killProgress = null)
        {
            CompletedQuestIds = Distinct(completedQuestIds, "quest id");
            ExtractedMapIds = Distinct(extractedMapIds, "map id");
            var kills = new Dictionary<string, int>();
            foreach (var pair in killProgress ?? new Dictionary<string, int>())
            {
                if (pair.Value < 0)
                {
                    throw new ValidationException("Quest kill progress cannot be negative.");
                }

                kills[Validate.Text(pair.Key, "kill progress key", 120)] = pair.Value;
            }

            KillProgress = kills;
        }

        public IReadOnlyList<string> CompletedQuestIds { get; }
        public IReadOnlyList<string> ExtractedMapIds { get; }

        /// <summary>
        /// Kills counted toward each kill objective (schema 11), keyed by <see cref="KillKey"/>. Only kills made
        /// while the quest was available count, so an old tally never completes a newly opened quest outright.
        /// </summary>
        public IReadOnlyDictionary<string, int> KillProgress { get; }

        public static QuestProgress Blank { get; } = new QuestProgress(null, null);

        /// <summary>The <see cref="KillProgress"/> key for one objective of one quest.</summary>
        public static string KillKey(string questId, int objectiveIndex) => questId + "/" + objectiveIndex;

        public int KillsFor(string questId, int objectiveIndex) =>
            KillProgress.TryGetValue(KillKey(questId, objectiveIndex), out var count) ? count : 0;

        public QuestProgress WithCompleted(string questId) =>
            CompletedQuestIds.Contains(questId)
                ? this
                : new QuestProgress(CompletedQuestIds.Concat(new[] { questId }), ExtractedMapIds, KillProgress);

        public QuestProgress WithExtractedMap(string mapId) =>
            ExtractedMapIds.Contains(mapId)
                ? this
                : new QuestProgress(CompletedQuestIds, ExtractedMapIds.Concat(new[] { mapId }), KillProgress);

        public QuestProgress WithKills(string questId, int objectiveIndex, int count)
        {
            var kills = KillProgress.ToDictionary(pair => pair.Key, pair => pair.Value);
            kills[KillKey(questId, objectiveIndex)] = count;
            return new QuestProgress(CompletedQuestIds, ExtractedMapIds, kills);
        }

        private static IReadOnlyList<string> Distinct(IEnumerable<string> ids, string label)
        {
            var list = (ids ?? Enumerable.Empty<string>()).Select(id => Validate.Identifier(id, label)).ToList();
            if (list.Distinct().Count() != list.Count)
            {
                throw new ValidationException($"A {label} appears more than once.");
            }

            return list;
        }
    }
}
