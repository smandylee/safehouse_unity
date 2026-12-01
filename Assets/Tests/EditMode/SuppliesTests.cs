using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests.EditMode
{
    /// <summary>Ammunition and medicine that run out, alone and at the table.</summary>
    public sealed class SuppliesTests
    {
        private const string Rifle = "kalashnikov-ak-12-545x39-assault-rifle";
        private const string Ammo = "545x39mm-bp-gs";
        private const string Kit = "salewa-first-aid-kit";
        private const string Bandage = "army-bandage";

        private static int _next = 1;
        private static string NewId() => (0xA0000 + _next++).ToString("x32");
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());
        private static GearData _gear;
        private static GearData Gear => _gear ?? (_gear = GearLoader.Load(Catalog));
        private static GundogFightNumbers Rules => CombatLoader.Load().Rulebook;
        private static GundogSheet NoSheet(SessionToken token) => null;

        private static Profile Armed(int spares, string med = Kit, int spareMeds = 0)
        {
            var backpack = new StashGrid(10, 10);
            foreach (var itemId in Enumerable.Repeat(Ammo, spares).Concat(Enumerable.Repeat(med, spareMeds)))
            {
                var spot = PlacementRules.FirstFit(backpack, Catalog, itemId).Value;
                backpack = backpack.With(backpack.Stash.Concat(new[] { ItemInstance.Create(NewId(), itemId, spot.X, spot.Y, spot.Rotation) }));
            }

            return Profile.CreateNew(NewId(), "Armed").With(backpack: backpack, loadout: new Loadout(new[]
            {
                EquippedItem.Create(LoadoutSlots.Primary, NewId(), Rifle), EquippedItem.Create(LoadoutSlots.Ammo, NewId(), Ammo),
                EquippedItem.Create(LoadoutSlots.Meds, NewId(), med),
            }));
        }

        private static int Count(Profile profile, string itemId) => profile.Backpack.Stash.Count(item => item.ItemId == itemId)
            + profile.Loadout.Items.Count(item => item.ItemId == itemId);

        [Test]
        public void OnlyWholeMagazinesAndItemsAreUsedUpAndSparesGoFirst()
        {
            var profile = Armed(2, Kit, 1);
            Assert.AreEqual(90, Supplies.Rounds(profile, Gear));
            Profile Used(int rounds, int heal = 0) => Supplies.Consume(profile, Gear, new SupplyUse(rounds, heal, 0));

            Assert.AreEqual(3, Count(Used(29), Ammo));
            Assert.AreEqual(2, Count(Used(30), Ammo));
            Assert.IsNotNull(Used(60).Loadout.Get(LoadoutSlots.Ammo), "what is worn stays worn while there are spares");
            Assert.AreEqual(0, Count(Used(90), Ammo));
            Assert.AreEqual(0, Count(Used(9000), Ammo), "never more than there are");
            Assert.AreEqual(2, Count(Used(0, 399), Kit));
            Assert.AreEqual(1, Count(Used(0, 400), Kit));

            // what is gone from the magazine in use is remembered, so many short trips cost what one long one does
            var worn = profile;
            for (var trip = 0; trip < 10; trip++)
            {
                worn = Supplies.Consume(worn, Gear, new SupplyUse(4, 100, 0));
                worn = ProfileSerializer.FromJson(ProfileSerializer.ToJson(worn));
            }

            Assert.AreEqual((2, 50), (Count(worn, Ammo), Supplies.Rounds(worn, Gear)));
            Assert.AreEqual(0, Count(worn, Kit), "ten hundreds empty both 400-point kits");
            var opened = Supplies.Consume(profile, Gear, new SupplyUse(0, 250, 0));
            Assert.AreEqual(5, GmRules.FromProfile(opened, Gear, Rules, NewId(), 0, 0).Meds.Single().Left, "a part-used charge is gone");
            Assert.AreEqual(86, Supplies.Rounds(Used(4), Gear));
            Assert.IsEmpty(Used(9000).Opened);
            Assert.AreEqual(1, Count(Supplies.Consume(Armed(0, Bandage, 1), Gear, new SupplyUse(0, 0, 2)), Bandage));
        }

        [Test]
        public void ASoloFightFiresRoundsAndEndsBareHanded()
        {
            var combat = CombatLoader.Load();
            foreach (var classed in new[] { false, true })
            {
                var profile = Armed(0);
                if (classed)
                {
                    profile = profile.With(gundog: new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 8),
                        "assault", "sniper", null, new Dictionary<string, int> { ["rifle"] = 3 },
                        Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", ""));
                }

                var boss = Enemy.FromMob(Gear.Mobs["bossKnight"]);
                var fresh = ExpeditionRules.BuildFighter(profile, Gear, combat, Catalog, null, new SupplyUse(0, 0, 0));
                var fights = Enumerable.Range(1, 20).Select(seed =>
                    CombatRules.ResolveEncounter(new[] { fresh }, boss, "medium", PythonRandom.Seed(seed), combat).Party.Single()).ToList();
                Assert.IsTrue(fights.Any(fighter => fighter.Supplies.Fired > 0), "unless they fall first, they shoot");
                Assert.IsTrue(fights.All(fighter => fighter.Supplies.Fired + fighter.Supplies.Left == 30));

                var empty = ExpeditionRules.BuildFighter(profile, Gear, combat, Catalog, null, new SupplyUse(30, 0, 0));
                Assert.IsNull(empty.Ammo);
                var after = CombatRules.ResolveEncounter(new[] { empty }, boss, "medium", PythonRandom.Seed(4), combat).Party.Single();
                Assert.AreEqual(0, after.Supplies.Fired);
                Assert.IsNull(ExpeditionRules.BuildFighter(profile, Gear, combat, Catalog).Supplies, "uncounted unless asked");
            }

            Assert.AreEqual(1, ExpeditionRules.BuildFighter(Armed(0), Gear, combat, Catalog, null, new SupplyUse(0, 399, 0)).HealPool);
            Assert.IsFalse(ExpeditionRules.BuildFighter(Armed(0), Gear, combat, Catalog, null, new SupplyUse(0, 400, 0)).StopsLightBleed);
        }

        [Test]
        public void ATripTakesWhatWasUsedWhenItEndsAndOnlyOnce()
        {
            var came = 0;
            for (var attempt = 0; attempt < 30 && came < 4; attempt++)
            {
                var folder = Path.Combine(Path.GetTempPath(), "safehouse-supplies-" + Path.GetRandomFileName());
                Directory.CreateDirectory(folder);
                try
                {
                    var profiles = new ProfileRepository(folder, Catalog);
                    var accounts = new AccountRepository(folder);
                    accounts.Save(Account.CreateNew());
                    var profile = Armed(8);
                    profiles.Save(profile);
                    var trips = new ExpeditionRepository(folder);
                    var session = new ExpeditionSession(trips, profiles, accounts, MapLoader.LoadMaps(Catalog),
                        MapLoader.LoadContainers(Catalog), Gear, CombatLoader.Load(), RaidLoader.Load(), Catalog);
                    var trip = session.Launch("factory", false, new[] { profile }, 5_000, ExpeditionModes.Simulation);
                    trip = session.Advance(trip, trip.ZoneStartedAt + ExpeditionRules.ZoneSeconds(trip.ZoneId, false));
                    if (trip.Status == ExpeditionStatus.AwaitingChoice)
                    {
                        var fired = trips.Load(trip.ExpeditionId).SpentBy(profile.ProfileId).Rounds;
                        Assert.AreEqual(trip.SpentBy(profile.ProfileId).Rounds, fired, "it survives a save");
                        Assert.AreEqual(9, Count(profiles.Load(profile.ProfileId), Ammo), "nothing is taken on the way");
                        session.ChooseExtract(trip);
                        Assert.AreEqual(9 - fired / 30, Count(profiles.Load(profile.ProfileId), Ammo));
                        came++;
                    }

                    Assert.IsEmpty(trips.Load(trip.ExpeditionId).Spent, "and nothing is left to take again");
                }
                finally
                {
                    Directory.Delete(folder, true);
                }
            }

            Assert.Greater(came, 0);
        }

        [Test]
        public void ATripFromBeforeSuppliesRanOutStaysEndless()
        {
            var trip = ExpeditionRules.Create("factory", false, new[] { NewId() }, 1_000, ExpeditionModes.Simulation, null, PythonRandom.Seed(1));
            Assert.IsNotNull(trip.Spent);
            var json = ExpeditionSerializer.ToJson(trip);
            json["schema_version"] = 6;
            json.Remove("spent");
            var old = ExpeditionSerializer.FromJson(json);
            Assert.IsNull(old.Spent);
            Assert.IsNull(ExpeditionSerializer.FromJson(ExpeditionSerializer.ToJson(old)).Spent, "also after it is saved again");
        }

        [Test]
        public void AtTheTableTheWeaponEmptiesAndReloadingIsTheAction()
        {
            var profile = Armed(1);
            var token = GmRules.FromProfile(profile, Gear, Rules, NewId(), 0, 0);
            Assert.AreEqual((true, 30, 30), (token.Limited, token.Rounds, token.Reserve));
            var foe = GmRules.Npc(NewId(), "Foe", 2, null, null, 0, 900, 8, 0);
            var table = GmSession.Create(NewId(), "Range").With(tokens: new[] { token, foe }, round: 1);
            var own = new HashSet<string> { token.TokenId };
            var random = PythonRandom.Seed(8);
            GmSession Play(GmSession at, string kind, string target = null, string item = null) => GmTable.Play(
                GmTable.Refresh(at, token.TokenId), new TableCommand(kind, token.TokenId, targetId: target, artKey: item), own, NoSheet, Rules, random);

            Assert.Throws<ValidationException>(() => Play(table, TableCommand.Reload), "full");
            var guard = 0;
            while (table.Token(token.TokenId).Rounds > 0 && guard++ < 40)
            {
                table = Play(table, TableCommand.Attack, foe.TokenId);
            }

            Assert.AreEqual(30, table.Token(token.TokenId).Fired);
            Assert.Throws<ValidationException>(() => Play(table, TableCommand.Attack, foe.TokenId), "empty");
            var loaded = Play(table, TableCommand.Reload);
            var after = loaded.Token(token.TokenId);
            Assert.AreEqual((30, 0, 0), (after.Rounds, after.Reserve, after.ActionsLeft));
            Assert.Throws<ValidationException>(() => GmTable.Play(loaded,
                new TableCommand(TableCommand.Attack, token.TokenId, targetId: foe.TokenId), own, NoSheet, Rules, random), "that was the action");

            var kept = GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(loaded)).Token(token.TokenId);
            Assert.AreEqual((true, 30, 0, 30), (kept.Limited, kept.Rounds, kept.Reserve, kept.Fired));
            Assert.AreEqual(1, Count(GmRules.Settle(profile, kept, CharacterSheet.Active, 0, 0, null, Catalog, Gear), Ammo), "one magazine is gone");
            Assert.IsFalse(foe.Limited, "an NPC's ammunition is not counted");
            Assert.Throws<ValidationException>(() => Play(table, TableCommand.Aid, foe.TokenId, Kit), "out of reach");
        }

        [Test]
        public void MedicineFollowsTheBookAndIsUsedUp()
        {
            var medic = GmRules.FromProfile(Armed(0, Kit), Gear, Rules, NewId(), 0, 0);
            Assert.AreEqual(4, medic.Meds.Single(med => med.ItemId == Kit).Left, "a kit treats once per 100 health");
            var hurt = GmRules.Npc(NewId(), "Hurt", 2, null, null, 0, 40, 1, 0, SessionToken.Party);
            GmSession Table(SessionToken patient, int round) =>
                GmSession.Create(NewId(), "Ward").With(tokens: new[] { medic, patient }, round: round);
            GmSession Aid(GmSession at, int seed, string item = Kit) =>
                GmTable.Aid(at, medic.TokenId, hurt.TokenId, item, NoSheet, Rules, PythonRandom.Seed(seed), 200);

            var wounded = hurt.With(durability: 10);
            Assert.Throws<ValidationException>(() => Aid(Table(wounded, 1), 1), "no healing in a fight");
            Assert.Throws<ValidationException>(() => Aid(Table(hurt, 0), 1), "nothing to heal");
            GmSession healed = null;
            for (var seed = 1; seed < 40 && (healed == null || healed.Token(hurt.TokenId).Durability <= 10); seed++)
            {
                healed = Aid(Table(wounded, 0), seed);
            }

            Assert.Greater(healed.Token(hurt.TokenId).Durability, 10);
            Assert.AreEqual(3, healed.Token(medic.TokenId).Meds.Single(med => med.ItemId == Kit).Left);
            Assert.Throws<ValidationException>(() => Aid(healed, 1), "once for each fight");
            Assert.DoesNotThrow(() => Aid(GmTable.EndFight(healed), 1), "the next fight's is another");

            var dying = hurt.With(durability: -8, unconscious: true);
            Assert.IsTrue(Enumerable.Range(1, 20).Any(seed => Aid(Table(dying, 1), seed).Token(hurt.TokenId).LethalPassed));
            var bleeding = hurt.With(bleeds: new[] { "2D6", "1D6" });
            Assert.IsTrue(Enumerable.Range(1, 20).Any(seed =>
                Aid(Table(bleeding, 1), seed).Token(hurt.TokenId).Bleeds.Sum(dice => GundogDice.Parse(dice).Count) == 2));
            Assert.Throws<ValidationException>(() => Aid(Table(hurt.With(dead: true), 0), 1));

            medic = GmRules.FromProfile(Armed(0, Bandage), Gear, Rules, NewId(), 0, 0);
            var staunched = Aid(Table(hurt.With(bleeds: new[] { "1D6" }), 1), 1, Bandage);
            Assert.IsEmpty(staunched.Token(hurt.TokenId).Bleeds, "a bandage needs no check");
            Assert.Throws<ValidationException>(() => Aid(staunched, 1, Bandage), "and only stops bleeding");

            var spent = medic.With(meds: medic.Meds.Select(med => med.Use().Use()));
            Assert.AreEqual(0, Count(GmRules.Settle(Armed(0, Bandage), spent, CharacterSheet.Active, 0, 0, null, Catalog, Gear), Bandage));
        }

        /// <summary>How hard running out makes a trip; run by hand. Prints, for spares carried, how the first zone goes.</summary>
        [Test, Explicit]
        public void BalanceReport()
        {
            var combat = CombatLoader.Load();
            var maps = MapLoader.LoadMaps(Catalog);
            var sheet = new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 6), "assault", "sniper", null,
                new Dictionary<string, int> { ["rifle"] = 2 }, Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "");
            foreach (var mapId in new[] { "factory", "customs" })
            {
                foreach (var spares in new[] { -1, 0, 1, 2, 4 })
                {
                    int alive = 0, dry = 0, rounds = 0;
                    const int trips = 400;
                    for (var seed = 1; seed <= trips; seed++)
                    {
                        var profile = Armed(System.Math.Max(0, spares)).With(gundog: sheet);
                        var trip = ExpeditionRules.Create(mapId, false, new[] { profile.ProfileId }, 1_000, ExpeditionModes.Simulation,
                            null, PythonRandom.Seed(seed));
                        var fighters = new Dictionary<string, Fighter>
                        {
                            [profile.ProfileId] = ExpeditionRules.BuildFighter(profile, Gear, combat, Catalog, null,
                                spares < 0 ? null : new SupplyUse(0, 0, 0)),
                        };
                        var done = ExpeditionRules.ResolveZone(trip, maps[mapId], Catalog, new LootTables(Catalog,
                            MapLoader.LoadContainers(Catalog)), Gear, combat, fighters, new Dictionary<string, int> { [profile.ProfileId] = 40 });
                        var after = done.Fighters.Values.Single();
                        alive += after.Standing ? 1 : 0;
                        dry += after.Supplies != null && after.Supplies.Left == 0 ? 1 : 0;
                        rounds += after.Supplies?.Fired ?? 0;
                    }

                    System.Console.WriteLine($"BALANCE {mapId} spares {spares}: alive {100 * alive / trips}%, ran dry {100 * dry / trips}%, "
                        + $"{rounds / (double)trips:0} rounds");
                }
            }
        }
    }
}
