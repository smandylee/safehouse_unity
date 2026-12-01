using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;
using Safehouse.UI;
using Safehouse.UI.Sample;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Safehouse.Tests
{
    /// <summary>
    /// The QUESTS screen, built from the real UXML next to the GEAR screen it shares a character with, in an
    /// empty temp data folder (so the character is the sample one and nothing reaches the real saves).
    /// </summary>
    public sealed class QuestsScreenControllerTests
    {
        private const string Prapor = "prapor";

        private GameObject _gearHost;
        private GameObject _questsHost;
        private string _dataRoot;
        private string _iconRoot;

        [SetUp]
        public void SetUp()
        {
            _dataRoot = Path.Combine(Path.GetTempPath(), "safehouse-quests-data-" + Guid.NewGuid().ToString("N"));
            _iconRoot = Path.Combine(Path.GetTempPath(), "safehouse-quests-icons-" + Guid.NewGuid().ToString("N"));
            GearScreenController.DataFolderOverride = _dataRoot;
            GearScreenController.FirstCharacter = Safehouse.UI.Sample.SampleCharacter.Build;
            IconLibrary.DefaultFolder = _iconRoot;
        }

        [TearDown]
        public void TearDown()
        {
            if (_questsHost != null)
            {
                UnityEngine.Object.DestroyImmediate(_questsHost);
            }

            if (_gearHost != null)
            {
                UnityEngine.Object.DestroyImmediate(_gearHost);
            }

            GearScreenController.DataFolderOverride = null;
            GearScreenController.FirstCharacter = StarterCharacter.Build;
            IconLibrary.DefaultFolder = null;
            foreach (var folder in new[] { _dataRoot, _iconRoot })
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }

        private ProfileRepository Saves() => new ProfileRepository(_dataRoot, CatalogLoader.Load());

        /// <summary>The sample character the game made in the empty test folder (its id is random).</summary>
        private string SampleId => Saves().CharacterIds().Single();

        private (GearScreenController Gear, QuestsScreenController Quests) CreateScreens()
        {
#if UNITY_EDITOR
            var panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/GearPanelSettings.asset");
            var gearUxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/GearScreen.uxml");
            var questsUxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/QuestsScreen.uxml");
            Assert.IsNotNull(panelSettings, "Run Safehouse > Build Gear Scene once before running this test.");
            Assert.IsNotNull(questsUxml);

            _gearHost = new GameObject("GearScreen");
            var gearDocument = _gearHost.AddComponent<UIDocument>();
            gearDocument.panelSettings = panelSettings;
            gearDocument.visualTreeAsset = gearUxml;
            var gear = _gearHost.AddComponent<GearScreenController>();

            _questsHost = new GameObject("QuestsScreen");
            var questsDocument = _questsHost.AddComponent<UIDocument>();
            questsDocument.panelSettings = panelSettings;
            questsDocument.visualTreeAsset = questsUxml;
            var quests = _questsHost.AddComponent<QuestsScreenController>();
            return (gear, quests);
#else
            Assert.Ignore("Loads assets via AssetDatabase, so this only runs as an Editor PlayMode test.");
            return (null, null);
#endif
        }

        private static VisualElement RootOf(Component controller) => controller.GetComponent<UIDocument>().rootVisualElement;

        /// <summary>Gives the open character enough bandages in the stash for prapor-debut, placed far from the sample items.</summary>
        private static void GiveBandages(GearScreenController gear, int count)
        {
            var profile = gear.Session.Profile;
            var added = Enumerable.Range(0, count)
                .Select(i => ItemInstance.Create(Guid.NewGuid().ToString("N"), "army-bandage", i, 18));
            var stash = profile.Stash.With(profile.Stash.Stash.Concat(added));
            gear.Session.Commit(profile.With(stash: stash));
        }

        [UnityTest]
        public IEnumerator TheQuestsScreenStartsHiddenAndTheTabsSwitchBetweenTheScreens()
        {
            var (gear, quests) = CreateScreens();
            yield return null;

            Assert.AreEqual(DisplayStyle.None, RootOf(quests).style.display.value, "GEAR is the screen showing at start");
            Assert.AreNotEqual(DisplayStyle.None, RootOf(gear).style.display.value);

            ScreenNavigator.Go("quests");
            Assert.AreEqual(DisplayStyle.None, RootOf(gear).style.display.value);
            Assert.AreNotEqual(DisplayStyle.None, RootOf(quests).style.display.value);

            ScreenNavigator.Go("gear");
            Assert.AreEqual(DisplayStyle.None, RootOf(quests).style.display.value);
            Assert.AreNotEqual(DisplayStyle.None, RootOf(gear).style.display.value);
        }

        [UnityTest]
        public IEnumerator TheTraderPickerHasOneButtonPerTrader()
        {
            var (gear, quests) = CreateScreens();
            yield return null;
            ScreenNavigator.Go("quests");

            Assert.AreEqual(9, RootOf(quests).Q<VisualElement>("trader-picker").childCount);
            Assert.IsTrue(quests.SelectTrader("prapor"));
            Assert.IsFalse(quests.SelectTrader("nobody"));
            Assert.AreEqual("prapor", quests.SelectedTraderId);
            Assert.IsNotNull(gear);
        }

        [UnityTest]
        public IEnumerator PraporsQuestLineHasThreeChainedQuests()
        {
            var (gear, quests) = CreateScreens();
            yield return null;
            ScreenNavigator.Go("quests");

            quests.SelectTrader(Prapor);

            Assert.AreEqual(3, quests.QuestCount);
            Assert.IsNotNull(gear);
        }

        [UnityTest]
        public IEnumerator TurningInADeliverItemQuestRemovesTheItemsPaysOutAndMarksItDone()
        {
            var (gear, quests) = CreateScreens();
            yield return null;
            ScreenNavigator.Go("quests");
            quests.SelectTrader(Prapor);
            GiveBandages(gear, 3);
            var before = gear.Session.Profile;
            var bandagesBefore = before.Stash.Stash.Count(item => item.ItemId == "army-bandage");

            var error = quests.TryTurnIn("prapor-debut");

            Assert.IsNull(error);
            var after = Saves().Load(SampleId);
            Assert.AreEqual(bandagesBefore - 3, after.Stash.Stash.Count(item => item.ItemId == "army-bandage"),
                "exactly 3 bandages delivered, any the sample character already had are untouched");
            Assert.AreEqual(before.Money + 5000, after.Money);
            Assert.AreEqual(10, TradingRules.StateOf(after, Prapor).Standing);
            CollectionAssert.Contains(after.Quests.CompletedQuestIds, "prapor-debut");
            StringAssert.Contains("Turned in", quests.StatusText);
        }

        [UnityTest]
        public IEnumerator ATurnInThatIsNotAvailableIsRefusedAndChangesNothing()
        {
            var (gear, quests) = CreateScreens();
            yield return null;
            ScreenNavigator.Go("quests");
            quests.SelectTrader(Prapor);
            var before = gear.Session.Profile;

            var error = quests.TryTurnIn("prapor-shootout-package"); // requires prapor-debut first

            StringAssert.Contains("not available", error);
            Assert.AreEqual(before.Money, Saves().Load(SampleId).Money);
            Assert.IsNotNull(gear);
        }
    }
}
