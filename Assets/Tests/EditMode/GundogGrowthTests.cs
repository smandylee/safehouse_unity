using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests
{
    /// <summary>Rulebook step 3: XP growth, the CP frame's carry minus, and acquisition by 입수치 and 〈조달〉.</summary>
    public sealed class GundogGrowthTests
    {
        private static int _next = 1;
        private static string NewId() => (0x80000 + _next++).ToString("x32");

        private static GundogSheet Sheet(int experience = 0, int extraArts = 0, IEnumerable<GundogArtPick> arts = null,
            int ability = 6, Dictionary<string, int> levels = null) =>
            new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => ability), "commander", "medic",
                arts, levels ?? new Dictionary<string, int> { ["procurement"] = 3 },
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 0, "", "", "", "", experience, extraArts);

        private static IEnumerable<GundogArtPick> Picks(string classId, int count) =>
            Gundog.FindClass(classId).Arts.Where(art => art.Choice == GundogArtChoice.None).Take(count)
                .Select(art => new GundogArtPick(art.ArtId));

        // ---- XP ----

        [Test]
        public void XpBuysAbilitiesSkillsAndArtsAtTheBookPrices()
        {
            var sheet = Sheet(experience: 20);

            var stronger = GundogGrowth.RaiseAbility(sheet, Gundog.Charisma);
            Assert.AreEqual(7, stronger.Abilities[Gundog.Charisma]);
            Assert.AreEqual(15, stronger.Experience, "ability +1 costs 5");

            var skilled = GundogGrowth.RaiseSkill(stronger, "procurement");
            Assert.AreEqual(4, skilled.SkillLevels["procurement"]);
            Assert.AreEqual(11, skilled.Experience, "the new level, 4, in XP");

            var full = Sheet(experience: 3, arts: Picks("commander", 3).Concat(Picks("medic", 2)));
            var learned = GundogGrowth.LearnArt(full, Picks("commander", 4).Last());
            Assert.AreEqual(6, learned.Arts.Count, "a sixth art past the 3 + 2");
            Assert.AreEqual(1, learned.ExtraArts);
            Assert.AreEqual(0, learned.Experience);
        }

        [Test]
        public void SpendingNeedsEnoughXpAClassAndTheBuildBand()
        {
            Assert.Throws<ValidationException>(() => GundogGrowth.RaiseAbility(Sheet(experience: 4), Gundog.Sense));
            Assert.Throws<ValidationException>(() => GundogGrowth.RaiseSkill(GundogSheet.Blank.With(experience: 9), "rifle"));

            // 근력 6, 체격 4: raising 근력 to 7 would need 체격 5.
            var abilities = Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 6);
            abilities[Gundog.Build] = 4;
            var narrow = Sheet(experience: 10).With(abilities: abilities);
            Assert.Throws<ValidationException>(() => GundogGrowth.RaiseAbility(narrow, Gundog.Strength));
            Assert.AreEqual(5, GundogGrowth.RaiseAbility(narrow, Gundog.Build).Abilities[Gundog.Build]);
        }

        [Test]
        public void ArtsPastTheCreationSplitNeedAnXpSlot()
        {
            var fourMain = Picks("commander", 4).Concat(Picks("medic", 1)).ToList();
            Assert.Throws<ValidationException>(() => Sheet(arts: fourMain), "4 main arts with no XP slot");
            Assert.AreEqual(5, Sheet(arts: fourMain, extraArts: 1).Arts.Count);

            var six = Picks("commander", 4).Concat(Picks("medic", 2)).ToList();
            Assert.Throws<ValidationException>(() => Sheet(arts: six, extraArts: 0));
            Assert.AreEqual(6, Sheet(arts: six, extraArts: 1).Arts.Count);
        }

        [Test]
        public void AwardsAddUpAndAnExtractionIsWorthThree()
        {
            Assert.AreEqual(3, GundogGrowth.ExtractionAward);
            Assert.AreEqual(3, GundogGrowth.Award(GundogSheet.Blank, 3).Experience, "a blank sheet banks XP too");
            Assert.AreEqual(Gundog.MaxExperience, GundogGrowth.Award(Sheet(experience: Gundog.MaxExperience), 3).Experience);
        }

        // ---- CP ----

        [Test]
        public void TheCpFrameFollowsStrengthAndBuild()
        {
            CollectionAssert.AreEqual(new[] { 1, 2, 2, 2, 3, 3, 4, 4, 5, 5 },
                Enumerable.Range(1, 10).Select(GundogCarry.Rows).ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 7, 8, 8 },
                Enumerable.Range(1, 10).Select(GundogCarry.Columns).ToArray());

            var seven = Sheet(ability: 7);
            Assert.AreEqual(28, GundogCarry.Frame(seven), "근력 7, 체격 7 → 4×7");
            Assert.AreEqual(54, GundogCarry.Limit(seven));
            Assert.AreEqual(0, GundogCarry.Penalty(seven, 28));
            Assert.AreEqual(10, GundogCarry.Penalty(seven, 29));
            Assert.AreEqual(10, GundogCarry.Penalty(seven, 33));
            Assert.AreEqual(20, GundogCarry.Penalty(seven, 34));
        }

        [Test]
        public void TheLoadCountsWhatIsCarriedButNotWhatIsWorn()
        {
            var catalog = new Dictionary<string, ItemDefinition>
            {
                ["brick"] = ItemDefinition.Create("brick", "Brick", "Barter", 2, 2, 100, "Common", 1.0),
            };
            var bricks = Enumerable.Range(0, 3).Select(index =>
                ItemInstance.Create(NewId(), "brick", index * 2, 0, 0)).ToList();
            var profile = Profile.CreateNew(NewId(), "Mule", gundog: Sheet(ability: 3));
            var loaded = profile.With(rig: profile.Rig.With(bricks));

            Assert.AreEqual(0, GundogCarry.Load(profile, catalog));
            Assert.AreEqual(6, GundogCarry.Load(loaded, catalog), "12 cells at 2 cells per CP");
            Assert.AreEqual(0, GundogCarry.Penalty(loaded, catalog), "frame 2×3 = 6 CP");
            Assert.AreEqual(0, GundogCarry.Penalty(loaded.With(gundog: GundogSheet.Blank), catalog), "no class, no frame");
        }

        // ---- acquisition ----

        private static readonly Dictionary<string, ItemDefinition> Shop = new Dictionary<string, ItemDefinition>
        {
            ["pliers"] = ItemDefinition.Create("pliers", "Pliers", "Tools", 1, 1, 4500, "Common", 0.3),
            ["drill"] = ItemDefinition.Create("drill", "Drill", "Tools", 2, 2, 20000, "Uncommon", 2.0),
        };

        private static TraderDefinition Trader() => new TraderDefinition(
            "tester", "Tester", "", new[] { "Tools" }, new[] { 4000, 5000 },
            new[] { new LoyaltyRequirement(0, 0), new LoyaltyRequirement(1000, 10) },
            new[]
            {
                new Offer("pliers", "pliers", 1, stock: 5, restockHours: 2, price: 100),
                new Offer("drill", "drill", 2, stock: 5, restockHours: 1, price: 100),
            },
            null);

        private static Profile Loyal(GundogSheet sheet) =>
            Profile.CreateNew(NewId(), "Ana", 50_000, 10, 10, gundog: sheet)
                .With(traders: new[] { new TraderState("tester", 1000, 10, null) });

        [Test]
        public void LoyaltyLevelsMapToAcquisitionValues()
        {
            var trader = Trader();
            Assert.AreEqual(8, GundogAcquisition.Value(trader.GetOffer("pliers")));
            Assert.AreEqual(11, GundogAcquisition.Value(trader.GetOffer("drill")));

            var blank = Loyal(GundogSheet.Blank);
            Assert.AreEqual(AcquisitionStatus.Free, GundogAcquisition.Status(blank, trader, trader.GetOffer("drill"), 0));
            Assert.IsNotNull(TradingRules.Buy(blank, trader, "drill", 0, Shop).Item, "a blank sheet buys as before");

            var classed = Loyal(Sheet());
            Assert.AreEqual(AcquisitionStatus.Free, GundogAcquisition.Status(classed, trader, trader.GetOffer("pliers"), 0));
            Assert.AreEqual(AcquisitionStatus.Needed, GundogAcquisition.Status(classed, trader, trader.GetOffer("drill"), 0));
            Assert.Throws<ValidationException>(() => TradingRules.Buy(classed, trader, "drill", 0, Shop));
        }

        [Test]
        public void ASuccessfulCheckOpensTheOfferAndAFailureLocksItUntilRestock()
        {
            var trader = Trader();
            var offer = trader.GetOffer("drill");
            bool sawSuccess = false, sawFailure = false;
            for (var seed = 1; seed <= 200 && !(sawSuccess && sawFailure); seed++)
            {
                var (after, roll, secured) = GundogAcquisition.Attempt(Loyal(Sheet()), trader, "drill", 0,
                    PythonRandom.Seed(seed));
                Assert.AreEqual(roll.Success && roll.Achievement >= 11, secured);
                if (secured)
                {
                    sawSuccess = true;
                    Assert.AreEqual(AcquisitionStatus.Secured, GundogAcquisition.Status(after, trader, offer, 99_999));
                    Assert.IsNotNull(TradingRules.Buy(after, trader, "drill", 0, Shop).Item);
                }
                else
                {
                    sawFailure = true;
                    Assert.AreEqual(AcquisitionStatus.Locked, GundogAcquisition.Status(after, trader, offer, 10));
                    Assert.Throws<ValidationException>(() =>
                        GundogAcquisition.Attempt(after, trader, "drill", 10, PythonRandom.Seed(seed)));
                    Assert.AreEqual(AcquisitionStatus.Needed, GundogAcquisition.Status(after, trader, offer, 3600),
                        "the next restock window allows another try");
                }
            }

            Assert.IsTrue(sawSuccess && sawFailure);
        }

        [Test]
        public void BuyingKeepsTheAcquisitionRecords()
        {
            var trader = Trader();
            var secured = Loyal(Sheet()).With(traders: new[]
            {
                new TraderState("tester", 1000, 10, null, new[] { new OfferAcquisition("drill", 0, true) }),
            });

            var bought = TradingRules.Buy(secured, trader, "drill", 0, Shop).Profile;
            Assert.AreEqual(1, TradingRules.StateOf(bought, "tester").Acquisitions.Count);
            Assert.IsNotNull(TradingRules.Buy(bought, trader, "drill", 0, Shop).Item, "secured for good");
        }

        // ---- saving ----

        [Test]
        public void XpExtraArtsAndAcquisitionsSurviveASaveAndASchema12FileUpgrades()
        {
            var sheet = Sheet(experience: 7, extraArts: 1, arts: Picks("commander", 4));
            var profile = Profile.CreateNew(NewId(), "Saver", gundog: sheet).With(traders: new[]
            {
                new TraderState("tester", 5, 0, null, new[] { new OfferAcquisition("drill", 42, false) }),
            });

            var back = ProfileSerializer.FromJson(ProfileSerializer.ToJson(profile));
            Assert.AreEqual(7, back.Gundog.Experience);
            Assert.AreEqual(1, back.Gundog.ExtraArts);
            var record = back.Traders.Single().Acquisitions.Single();
            Assert.AreEqual(("drill", 42L, false), (record.OfferId, record.Window, record.Success));

            var old = ProfileSerializer.ToJson(Profile.CreateNew(NewId(), "Old")
                .With(traders: new[] { new TraderState("tester", 5, 0, null) }));
            old["schema_version"] = 12;
            var gundog = (JObject)old["gundog"];
            gundog.Remove("experience");
            gundog.Remove("extra_arts");
            ((JObject)((JArray)old["traders"])[0]).Remove("acquisitions");

            var upgraded = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(old));
            Assert.AreEqual(0, upgraded.Gundog.Experience);
            Assert.AreEqual(0, upgraded.Traders.Single().Acquisitions.Count);
        }
    }
}
