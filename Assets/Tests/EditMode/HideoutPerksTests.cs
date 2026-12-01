using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests.EditMode
{
    /// <summary>What the hideout's facilities are good for.</summary>
    public sealed class HideoutPerksTests
    {
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());
        private static HideoutDefinition _definition;
        private static HideoutDefinition Definition => _definition ?? (_definition = HideoutLoader.Load());
        private static RecipeBook _recipes;
        private static RecipeBook Recipes => _recipes ?? (_recipes = RecipeLoader.LoadForCatalog(Catalog));
        private static string NewId() => Guid.NewGuid().ToString("N");

        private static Account Built(double fuel, params (string Id, int Level)[] levels) => new Account(
            levels.Aggregate(Hideout.CreateNew(), (hideout, entry) => hideout.WithFacility(new Facility(entry.Id, entry.Level))).WithFuel(fuel),
            new[] { NewId() });

        private static HideoutPerks Perks(params (string Id, int Level)[] levels) => new HideoutPerks(Definition, Built(100, levels));

        private static readonly (string, int)[] Everything = Hideout.SharedFacilityIds.Select(id => (id, 3)).ToArray();

        private static Profile Hurt(string status = CharacterSheet.Active, int head = 5, int thorax = 20, int money = 100_000)
        {
            var parts = CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value);
            parts["head"] = head;
            parts["thorax"] = thorax;
            parts["left_leg"] = 0;
            var profile = Profile.CreateNew(NewId(), "Ana");
            var conditions = profile.Conditions.ToDictionary(pair => pair.Key, pair => pair.Value);
            conditions["left_leg"] = new[] { "fracture" };
            conditions["thorax"] = new[] { "light_bleed" };
            return profile.With(status: status, bodyParts: parts, conditions: conditions, money: money);
        }

        private static Profile Holding(params string[] items)
        {
            var profile = Profile.CreateNew(NewId(), "Ana").With(money: 1_000_000);
            return items.Aggregate(profile, (current, id) => current.With(stash: InventoryRules.AddItems(current.Stash, Catalog, id, 1)));
        }

        [Test]
        public void EveryFacilityHasAnEffectTheGameReadsAndNoneTouchesAbilities()
        {
            var read = new HashSet<string>
            {
                "fuel_per_character", "fuel_consumption_multiplier", "crafting_speed_multiplier", "rest_recovery_multiplier",
                "recipe_unlock", "hp_regen_per_hour", "ammo_craft_bonus", "crafting_slots", "crafting_categories", "heal_conditions",
                "treatment_price_per_hp", "water_per_hour", "bitcoin_slots", "bitcoin_per_hour_per_gpu", "scav_case_quality",
                "scav_case_bonus", "trader_buy_multiplier", "expedition_time_multiplier", "retrieve_percent", "stash_width", "stash_height",
            };
            foreach (var id in Hideout.SharedFacilityIds)
            {
                foreach (var level in Enumerable.Range(1, Definition.Facility(id).MaxLevel))
                {
                    var effects = Definition.Facility(id).Level(level).Effects;
                    Assert.IsNotEmpty(effects, id);
                    Assert.IsEmpty(effects.Keys.Where(key => !read.Contains(key)), id);
                }
            }

            foreach (var level in new[] { 1, 2, 3 })
            {
                Assert.IsTrue(Recipes.Recipes.Any(recipe => recipe.LibraryLevel == level), "library " + level);
            }
        }

        [Test]
        public void RestIsSlowBareAndFastBuiltAndNeedsPowerToBeFast()
        {
            Assert.AreEqual(20.0, Perks().RestPerHour, 1e-6);
            Assert.AreEqual((20 + 60 + 45) * 1.3 * 1.15, Perks(Everything).RestPerHour, 1e-6);
            Assert.AreEqual(20.0, new HideoutPerks(Definition, Built(0, Everything)).RestPerHour, 1e-6, "no fuel");

            var perks = Perks();
            var (some, used) = perks.Rest(Hurt(), 0.99);
            Assert.AreEqual(5 + 19, some.BodyParts["head"], "the head first, whole points only");
            Assert.AreEqual(19 / 20.0, used, 1e-6, "the rest of the time counts next time");
            var (whole, all) = perks.Rest(Hurt(), 100);
            Assert.AreEqual((440, 100.0), (whole.BodyParts.Values.Sum(), all));
            Assert.IsFalse(HideoutPerks.IsHurt(whole), "conditions go with the wounds");
            Assert.AreSame(whole, perks.Rest(whole, 5).Profile);

            foreach (var away in new[] { CharacterSheet.OnExpedition, CharacterSheet.AtTable })
            {
                var gone = Hurt(away);
                Assert.AreSame(gone, perks.Rest(gone, 100).Profile, away);
            }

            var step = Perks(("medstation", 3)).Rest(Hurt(), 0.01).Profile;
            Assert.IsTrue(step.Conditions.All(pair => pair.Value.Count == 0), "a medstation sees to them at once");
        }

        [Test]
        public void ADownedCharacterGetsUpOnceHeadAndThoraxAreWhole()
        {
            var down = Hurt(CharacterSheet.Downed, 35, 0);
            Assert.AreEqual(CharacterSheet.Downed, Perks().Rest(down, 4.2).Profile.Status);
            var up = Perks().Rest(down, 4.25).Profile;
            Assert.AreEqual((CharacterSheet.Active, 0), (up.Status, up.BodyParts["left_leg"]));
        }

        [Test]
        public void TreatmentCostsRoublesAndNeedsAPoweredMedstation()
        {
            var down = Hurt(CharacterSheet.Downed, 35, 20);
            StringAssert.Contains("medstation", Perks().TreatmentError(down));
            StringAssert.Contains("medstation", new HideoutPerks(Definition, Built(0, ("medstation", 3))).TreatmentError(down));
            var perks = Perks(("medstation", 1));
            var cost = (65 + CharacterSheet.BodyPartMaxHealth.First(pair => pair.Key == "left_leg").Value) * 200 + 2 * 2000;
            Assert.AreEqual(cost, perks.TreatmentCost(down));
            var treated = perks.Treat(down);
            Assert.AreEqual((CharacterSheet.Active, 440, 100_000 - cost), (treated.Status, treated.BodyParts.Values.Sum(), treated.Money));
            Assert.IsNotNull(perks.TreatmentError(treated), "unhurt");
            Assert.Throws<ValidationException>(() => perks.Treat(Hurt(money: 100)));
            Assert.Throws<ValidationException>(() => perks.Treat(Hurt(CharacterSheet.OnExpedition)));
            Assert.Less(Perks(("medstation", 3)).TreatmentCost(down), cost);
        }

        [Test]
        public void TheGeneratorIsRefuelledFromTanksOrWithRoubles()
        {
            var empty = Built(0);
            var poured = HideoutPerks.PourFuel(Holding("metal-fuel-tank", "propane-tank-5l"), empty, Catalog);
            Assert.AreEqual((25.0, "propane-tank-5l", 1), (poured.Account.Hideout.Fuel, poured.ItemId, poured.Profile.Stash.Stash.Count));
            Assert.AreEqual(125.0, HideoutPerks.PourFuel(poured.Profile, poured.Account, Catalog).Account.Hideout.Fuel);
            Assert.Throws<ValidationException>(() => HideoutPerks.PourFuel(Holding(), empty, Catalog));
            var bought = HideoutPerks.BuyFuel(Holding(), empty);
            Assert.AreEqual((25.0, 990_000), (bought.Account.Hideout.Fuel, bought.Profile.Money));
            Assert.Throws<ValidationException>(() => HideoutPerks.BuyFuel(Holding().With(money: 10), empty));
            Assert.Throws<ValidationException>(() => HideoutPerks.BuyFuel(Holding().With(status: CharacterSheet.OnExpedition), empty));
        }

        [Test]
        public void TheIntelligenceCenterMakesThingsCheaperButNeverFreeMoney()
        {
            Assert.AreEqual((1.0, 1.0), (Perks().PriceRate, Perks().TripTimeRate));
            var best = Perks(Everything);
            Assert.AreEqual((0.85, 0.85), (best.PriceRate, best.TripTimeRate));
            var traders = TraderLoader.Load(Catalog);
            foreach (var offer in traders.SelectMany(trader => trader.Offers))
            {
                var paid = TradingRules.PriceAt(offer, best.PriceRate);
                var item = Catalog[offer.ItemId];
                Assert.Greater(paid, traders.Where(buyer => TradingRules.Buys(buyer, item))
                    .Select(buyer => TradingRules.SellPrice(buyer, item, buyer.MaxLevel)).DefaultIfEmpty(0).Max(), offer.OfferId);
            }

            var therapist = traders.Single(trader => trader.TraderId == "therapist");
            var water = therapist.Offers.First(offer => offer.ItemId == "bottle-of-water-06l");
            var rich = Holding();
            var bought = TradingRules.Buy(rich, therapist, water.OfferId, 0, Catalog, priceRate: 0.85).Profile;
            Assert.AreEqual((int)Math.Ceiling(water.Price * 0.85), rich.Money - bought.Money);

            var trip = ExpeditionRules.Create("customs", false, new[] { NewId() }, 1000, ExpeditionModes.Simulation, null, PythonRandom.Seed(1));
            Assert.IsTrue(ExpeditionRules.Due(trip, 1000 + 1530, 0.85));
            Assert.IsFalse(ExpeditionRules.Due(trip, 1000 + 1529, 0.85));
        }

        [Test]
        public void CraftingIsFasterLearnedLimitedAndYieldsMoreAmmo()
        {
            var bandage = Recipes.Get("medstation-bandage");
            double Hours(params (string, int)[] levels) => ProductionRules.Duration(bandage, Definition, Built(100, levels).Hideout);
            Assert.AreEqual(0.5, Hours(), 1e-9);
            Assert.AreEqual(0.5 * 0.9 * 0.91 * 0.85, Hours(Everything), 1e-9);
            var water = Recipes.Get("water-collector");
            Assert.AreEqual(2.0, ProductionRules.Duration(water, Definition, Built(100, ("water_collector", 2)).Hideout), 1e-9);

            var mre = Recipes.Get("nutrition-mre");
            var cook = Holding("can-of-beef-stew-small", "army-crackers");
            StringAssert.Contains("Library", ProductionRules.CanStartError(mre, cook, Built(100, ("nutrition_unit", 3)), Definition, Recipes, Catalog));
            Assert.IsNull(ProductionRules.CanStartError(mre, cook, Built(100, ("nutrition_unit", 3), ("library", 1)), Definition, Recipes, Catalog));

            var ammo = Recipes.Get("workbench-ammo-545");
            foreach (var range in new[] { 0, 3 })
            {
                var account = Built(100, ("workbench", 1), ("shooting_range", range));
                var started = ProductionRules.Start(ammo, Holding("gunpowder-kite", "gunpowder-kite"), account, Definition, Recipes, 0, Catalog);
                StringAssert.Contains("slots", ProductionRules.CanStartError(Recipes.Get("workbench-ammo-9x19"), started.profile, started.account, Definition, Recipes, Catalog));
                var done = ProductionRules.Collect(ammo, started.account.ProductionJobs.Single(), started.profile, started.account,
                    Definition, Recipes, Catalog, 1e6, new Random(1)).profile;
                Assert.AreEqual(2 + range, done.Stash.Stash.Count(item => item.ItemId == ammo.Outputs[0].ItemId));
            }

            var scav = Recipes.Get("scav-case");
            var run = ProductionRules.Start(scav, Holding("crickent-lighter"), Built(100, ("scav_case", 3)), Definition, Recipes, 0, Catalog);
            var loot = ProductionRules.Collect(scav, run.account.ProductionJobs.Single(), run.profile, run.account, Definition, Recipes,
                Catalog, 1e6, new Random(1)).profile.Stash.Stash;
            CollectionAssert.IsSubsetOf(loot.Select(item => item.ItemId), Recipes.LootTables["scav-case-common-3"].Select(entry => entry.ItemId));
        }

        [Test]
        public void SecurityBringsHomePartOfWhatADownedMemberCarried()
        {
            var folder = Path.Combine(Path.GetTempPath(), "safehouse-security-" + NewId());
            try
            {
                var gear = GearLoader.Load(Catalog);
                var combat = CombatLoader.Load();
                var profiles = new ProfileRepository(folder, Catalog);
                var accounts = new AccountRepository(folder);
                var trips = new ExpeditionRepository(folder);
                var found = Enumerable.Repeat("bolts", 40).ToList();
                int Home(Account account)
                {
                    var fallen = Hurt(CharacterSheet.Downed);
                    var fine = Profile.CreateNew(NewId(), "Bo").With(status: CharacterSheet.OnExpedition);
                    profiles.Save(fallen);
                    profiles.Save(fine);
                    var trip = ExpeditionRules.Create("customs", false, new[] { fallen.ProfileId, fine.ProfileId }, 0,
                        ExpeditionModes.Simulation, null, PythonRandom.Seed(1)).With(status: ExpeditionStatus.AwaitingChoice,
                        loot: new Dictionary<string, List<string>> { [fallen.ProfileId] = found.ToList() });
                    trips.Save(trip);
                    var session = new ExpeditionSession(trips, profiles, accounts, MapLoader.LoadMaps(Catalog),
                        MapLoader.LoadContainers(Catalog), gear, combat, RaidLoader.Load(), Catalog)
                    {
                        Perks = account == null ? (Func<HideoutPerks>)null : () => new HideoutPerks(Definition, account),
                    };
                    session.ChooseExtract(trip);
                    var count = profiles.Load(fallen.ProfileId).Stash.Stash.Count(item => item.ItemId == "bolts");
                    var lost = trips.Load(trip.ExpeditionId).Loot.TryGetValue(fallen.ProfileId, out var left) ? left.Count : 0;
                    Assert.AreEqual(40, count + lost, "nothing doubled, nothing vanished");
                    Assert.AreEqual(CharacterSheet.Downed, profiles.Load(fallen.ProfileId).Status);
                    return count;
                }

                Assert.AreEqual(0, Home(null));
                Assert.AreEqual(0, Home(Built(100)));
                Assert.AreEqual(0, Home(Built(0, ("security", 3))), "no power");
                Assert.That(Home(Built(100, ("security", 3))), Is.InRange(12, 36));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }

        [Test]
        public void CharactersRestWhileTheGameIsClosedButNotWhileAway()
        {
            var folder = Path.Combine(Path.GetTempPath(), "safehouse-rest-" + NewId());
            try
            {
                var hurt = Hurt();
                CharacterSession Open(double now) => CharacterSession.Open(Catalog, folder, () => hurt, null, new List<string>(), () => now);
                using (var first = Open(10_000))
                {
                    Assert.AreEqual(hurt.BodyParts.Values.Sum(), first.Profile.BodyParts.Values.Sum(), "nothing counted yet");
                    Assert.IsFalse(first.Tick(10_000 + 60));
                    Assert.IsTrue(first.Tick(10_000 + 180), "a point every three minutes: short ticks add up");
                }

                using (var later = Open(10_180 + 7200))
                {
                    Assert.AreEqual(hurt.BodyParts.Values.Sum() + 41, later.Profile.BodyParts.Values.Sum());
                    var text = AccountSerializer.ToJson(later.Account).ToString();
                    Assert.AreEqual(later.Account.Rested.Values.Single(), AccountSerializer.FromJson(AccountSerializer.Parse(text)).Rested.Values.Single());
                    later.Commit(later.Profile.With(status: CharacterSheet.OnExpedition));
                }

                using (var away = Open(1_000_000))
                {
                    Assert.AreEqual(hurt.BodyParts.Values.Sum() + 41, away.Profile.BodyParts.Values.Sum());
                    away.Commit(away.Profile.With(status: CharacterSheet.Active));
                    Assert.IsFalse(away.Tick(1_000_060), "the days away do not count");
                    Assert.IsTrue(away.Tick(1_000_000 + 3600));
                }
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        }
    }
}
