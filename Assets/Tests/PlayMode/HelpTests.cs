using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Safehouse.Data;
using Safehouse.UI;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Safehouse.Tests
{
    /// <summary>The ? buttons and what they open.</summary>
    public sealed class HelpTests
    {
        private static readonly string[] Screens = { "character", "gear", "hideout", "traders", "scavenge", "quests", "session", "settings", "gm" };

        private GameObject _host;

        [TearDown]
        public void TearDown()
        {
            if (_host != null)
            {
                Object.DestroyImmediate(_host);
            }
        }

        [Test]
        public void EveryScreenAndTopicIsExplainedInEnglish()
        {
            var book = HelpBook.Load();
            foreach (var screen in Screens)
            {
                Assert.AreEqual(screen, book.ForScreen(screen).Screen);
            }

            foreach (var topic in book.Topics)
            {
                Assert.IsNotEmpty(topic.Title, topic.Id);
                Assert.Greater(topic.Lines.Count, 1, topic.Id);
                foreach (var line in topic.Lines.Concat(new[] { topic.Title }))
                {
                    Assert.IsFalse(line.Any(letter => letter >= '가' && letter <= '힣'), topic.Id + ": the game is in English");
                }
            }

            Assert.AreEqual("trs", book.ForHeading("session", "TRS  ·  INFILTRATION  ·  LIMIT 1/4").Id);
            Assert.AreEqual("online", book.ForHeading("session", "ONLINE TABLE").Id);
            Assert.AreEqual("abilities", book.ForHeading("character", "ABILITIES").Id);
            Assert.AreEqual("growth", book.ForHeading("character", "ABILITY  ·  5 XP").Id);
            Assert.IsNull(book.ForHeading("gear", "SETTINGS"));
        }

        [Test]
        public void EverySectionHeadingInTheScreensHasATopic()
        {
            var book = HelpBook.Load();
            foreach (var screen in Screens)
            {
                var name = char.ToUpperInvariant(screen[0]) + screen.Substring(1);
                var uxml = File.ReadAllText(Path.Combine(Application.dataPath, "_Project", "UI", name + "Screen.uxml"));
                var code = File.ReadAllText(Path.Combine(Application.dataPath, "_Project", "Scripts", "UI", name + "ScreenController.cs"));
                var headings = Regex.Matches(uxml, "text=\"([^\"]+)\"[^>]*class=\"text-section").Cast<Match>()
                    .Concat(Regex.Matches(code, "(?:Section|Caption|Heading)\\(\\$?\"([^\"{]+)").Cast<Match>())
                    .Select(match => match.Groups[1].Value).ToList();
                Assert.IsNotEmpty(headings, screen);
                foreach (var heading in headings)
                {
                    Assert.IsNotNull(book.ForHeading(screen, heading), $"{screen}: {heading}");
                }
            }
        }

        [UnityTest]
        public IEnumerator TheButtonsOpenTheirTopicAndTheWindowCloses()
        {
#if UNITY_EDITOR
            _host = new GameObject("Help");
            var document = _host.AddComponent<UIDocument>();
            document.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/GearPanelSettings.asset");
            document.visualTreeAsset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/GearScreen.uxml");
            var root = document.rootVisualElement;
            yield return null;
            yield return null;
            var headings = root.Query<Label>(className: "text-section").ToList();
            var before = headings.Select(label => label.layout.height).ToList();
            var help = HelpOverlay.Attach(root, "gear");
            help.MarkHeadings();
            help.MarkHeadings();
            yield return null;
            yield return null;
            for (var index = 0; index < headings.Count; index++)
            {
                Assert.AreEqual(before[index], headings[index].layout.height, 1.5f, "a ? must not change the layout: " + headings[index].text
                    + $" (font {headings[index].resolvedStyle.fontSize}, padding {headings[index].resolvedStyle.paddingTop}+{headings[index].resolvedStyle.paddingBottom}, text {headings[index].MeasureTextSize(headings[index].text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined)})");
            }

            Assert.AreEqual(3, root.Query<Button>(className: "help-dot").ToList().Count, "one each, however often it looks");
            Assert.IsNotNull(root.Q<Button>("button-help"));

            help.Open("carried");
            help.Open("stash");
            Assert.AreEqual("Gear: the stash", root.Q<Label>("help-title").text);
            Assert.AreEqual(1, root.Query(HelpOverlay.WindowName).ToList().Count, "never two windows");
            help.Toggle();
            Assert.IsNull(root.Q(HelpOverlay.WindowName));
            help.Toggle();
            Assert.AreEqual("Gear: what you wear", root.Q<Label>("help-title").text, "the screen's own topic");
            help.Close();
            Assert.IsFalse(help.IsOpen);
#else
            yield return null;
            Assert.Ignore("Loads assets via AssetDatabase.");
#endif
        }
    }
}
