using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// What the shared hideout does for its characters right now (our rules, not the rulebook's). Everything but a
    /// slow rest needs the generator running. Facilities never change abilities, skills or XP.
    /// </summary>
    public sealed class HideoutPerks
    {
        /// <summary>Health an hour a character gets back with nothing built.</summary>
        public const double BaseRest = 20.0;

        public const int FuelUnitPrice = 400;
        public const int FuelPurchase = 25;
        public const int ConditionPrice = 2_000;

        /// <summary>Fuel an item fills, the smallest first.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, int>> FuelItems = new[]
        {
            new KeyValuePair<string, int>("propane-tank-5l", 25),
            new KeyValuePair<string, int>("expeditionary-fuel-tank", 60),
            new KeyValuePair<string, int>("metal-fuel-tank", 100),
        };

        private static readonly string[] Vital = { "head", "thorax" };

        private static readonly Dictionary<string, int> MaxHealth =
            CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value);

        private readonly HideoutDefinition _definition;
        private readonly Hideout _hideout;

        public HideoutPerks(HideoutDefinition definition, Account account)
        {
            _definition = definition;
            _hideout = account.Hideout;
            Powered = HideoutRules.IsGeneratorRunning(definition, account.Hideout, account.Population);
        }

        public bool Powered { get; }

        private double Value(string facilityId, string key, double fallback) =>
            Powered && HideoutRules.TryEffect(_definition, _hideout, facilityId, key, out var raw)
                ? Convert.ToDouble(raw)
                : fallback;

        /// <summary>What traders ask, as a share of their price (intelligence center).</summary>
        public double PriceRate => Value("intelligence_center", "trader_buy_multiplier", 1.0);

        /// <summary>How long a simulated zone takes, as a share of the usual (intelligence center).</summary>
        public double TripTimeRate => Value("intelligence_center", "expedition_time_multiplier", 1.0);

        /// <summary>The chance that each find of a member who went down is brought home anyway (security).</summary>
        public int RetrievePercent => (int)Value("security", "retrieve_percent", 0.0);

        /// <summary>What treatment costs per point of health, or 0 without a powered medstation.</summary>
        public int TreatmentPrice => (int)Value("medstation", "treatment_price_per_hp", 0.0);

        public double RestPerHour =>
            (BaseRest + Value("rest_space", "hp_regen_per_hour", 0.0) + Value("medstation", "hp_regen_per_hour", 0.0))
            * Value("heating", "rest_recovery_multiplier", 1.0) * Value("illumination", "rest_recovery_multiplier", 1.0);

        // ---- resting and treatment ----

        private static int Missing(Profile profile) =>
            CharacterSheet.BodyPartMaxHealth.Sum(pair => pair.Value - profile.BodyParts[pair.Key]);

        /// <summary>Only someone at home rests: not a traveller, nor someone sitting at a GM table.</summary>
        public static bool IsHome(Profile profile) =>
            profile.Status == CharacterSheet.Active || profile.Status == CharacterSheet.Downed;

        public static bool IsHurt(Profile profile) =>
            profile.Status == CharacterSheet.Downed || Missing(profile) > 0
            || profile.Conditions.Any(pair => pair.Value.Count > 0);

        /// <summary>
        /// A character after resting, and the hours that went into it (the rest of them count next time). Head and
        /// thorax come first, and someone downed is up again once both are whole. A powered medstation also sees to
        /// the injuries it can; the others go when their body part is whole.
        /// </summary>
        public (Profile Profile, double Used) Rest(Profile profile, double hours)
        {
            if (hours <= 0 || !IsHome(profile) || !IsHurt(profile))
            {
                return (profile, Math.Max(0, hours));
            }

            var rate = RestPerHour;
            var missing = Missing(profile);
            var points = (int)Math.Min(missing, Math.Floor(hours * rate + 1e-6));
            var parts = profile.BodyParts.ToDictionary(pair => pair.Key, pair => pair.Value);
            var left = points;
            foreach (var name in Vital.Concat(CharacterSheet.BodyPartMaxHealth.Select(pair => pair.Key)).Distinct())
            {
                var given = Math.Min(left, MaxHealth[name] - parts[name]);
                parts[name] += given;
                left -= given;
            }

            var heals = Powered
                ? HideoutRules.StringListEffect(_definition, _hideout, "medstation", "heal_conditions")
                : new string[0];
            var conditions = profile.Conditions
                .Select(pair => (pair.Key, Left: (IReadOnlyList<string>)(parts[pair.Key] >= MaxHealth[pair.Key]
                    ? new List<string>()
                    : pair.Value.Where(name => !heals.Contains(name)).ToList())))
                .Where(entry => entry.Left.Count > 0).ToDictionary(entry => entry.Key, entry => entry.Left);
            var whole = points >= missing;
            if (points == 0 && !whole && conditions.Sum(pair => pair.Value.Count) == profile.Conditions.Sum(pair => pair.Value.Count))
            {
                return (profile, 0.0);
            }

            var up = Vital.All(name => parts[name] >= MaxHealth[name]);
            return (profile.With(status: up ? CharacterSheet.Active : profile.Status, bodyParts: parts, conditions: conditions),
                whole ? hours : points / rate);
        }

        /// <summary>What treating everything wrong with a character costs.</summary>
        public int TreatmentCost(Profile profile) =>
            Missing(profile) * TreatmentPrice + profile.Conditions.Sum(pair => pair.Value.Count) * ConditionPrice;

        /// <summary>Why the medstation cannot treat this character, or null when it can.</summary>
        public string TreatmentError(Profile profile) =>
            TreatmentPrice <= 0 ? "Needs a medstation and a running generator."
            : !IsHome(profile) ? ProfileRules.StashEditError(profile)
            : !IsHurt(profile) ? $"{profile.DisplayName} is unhurt."
            : profile.Money < TreatmentCost(profile)
                ? $"Needs {TradingRules.Roubles(TreatmentCost(profile))}, you have {TradingRules.Roubles(profile.Money)}."
                : null;

        public Profile Treat(Profile profile)
        {
            var error = TreatmentError(profile);
            if (error != null)
            {
                throw new ValidationException(error);
            }

            return profile.With(money: profile.Money - TreatmentCost(profile), status: CharacterSheet.Active,
                bodyParts: CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value),
                conditions: new Dictionary<string, IReadOnlyList<string>>());
        }

        // ---- fuel ----

        /// <summary>Pours one tank from the character's stash into the generator.</summary>
        public static (Profile Profile, Account Account, string ItemId) PourFuel(Profile profile, Account account,
            IReadOnlyDictionary<string, ItemDefinition> catalog)
        {
            RequireHome(profile);
            foreach (var fuel in FuelItems)
            {
                if (profile.Stash.Stash.Any(item => item.ItemId == fuel.Key))
                {
                    return (profile.With(stash: InventoryRules.RemoveItems(profile.Stash, catalog, fuel.Key, 1)),
                        Filled(account, fuel.Value), fuel.Key);
                }
            }

            throw new ValidationException("No fuel tank in the stash.");
        }

        /// <summary>Buys fuel with roubles, for when there is no tank at hand.</summary>
        public static (Profile Profile, Account Account) BuyFuel(Profile profile, Account account)
        {
            RequireHome(profile);
            const int cost = FuelPurchase * FuelUnitPrice;
            if (profile.Money < cost)
            {
                throw new ValidationException($"Needs {TradingRules.Roubles(cost)}, you have {TradingRules.Roubles(profile.Money)}.");
            }

            return (profile.With(money: profile.Money - cost), Filled(account, FuelPurchase));
        }

        private static Account Filled(Account account, int amount)
        {
            if (account.Hideout.Fuel + amount > HideoutLimits.MaxFuel)
            {
                throw new ValidationException("The generator's tank is full.");
            }

            return account.With(hideout: account.Hideout.WithFuel(account.Hideout.Fuel + amount));
        }

        private static void RequireHome(Profile profile)
        {
            var error = ProfileRules.StashEditError(profile);
            if (error != null)
            {
                throw new ValidationException(error);
            }
        }
    }
}
