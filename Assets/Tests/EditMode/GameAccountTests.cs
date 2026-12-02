using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;
using Safehouse.UI;

namespace Safehouse.Tests.EditMode
{
    /// <summary>Accounts keep to themselves, and a new one starts from nothing.</summary>
    public sealed class GameAccountTests
    {
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());
        private string _root;

        [SetUp]
        public void SetUp() => _root = Path.Combine(Path.GetTempPath(), "safehouse-accounts-" + Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            ScreenNavigator.Allowed = null;
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Test]
        public void EveryAccountHasAFolderOfItsOwn()
        {
            string Folder(string server, string player) => GameAccount.FolderFor(_root, server, player);
            var ana = Folder("play.example.org", "Ana");
            Assert.AreEqual(ana, Folder("https://play.example.org/", "ANA"), "one account however it is typed");
            Assert.AreNotEqual(ana, Folder("play.example.org", "Bo"));
            Assert.AreNotEqual(ana, Folder("other.example.org", "Ana"));
            Assert.AreNotEqual(Folder("localhost:5080", "Ana"), Folder("localhost:5097", "Ana"));
            StringAssert.EndsWith("u-con", Folder("play.example.org", "con"), "never a name Windows reserves");
            foreach (var bad in new[] { "", null, "..", "a/b", "a\\b", "a:b", "a b" })
            {
                Assert.Throws<CloudException>(() => Folder("play.example.org", bad), bad);
            }

            StringAssert.StartsWith(Path.Combine(_root, "accounts"), Path.GetFullPath(ana));
        }

        [Test]
        public void ThePcRemembersItsAccountsTheLatestFirst()
        {
            Assert.IsEmpty(GameAccount.Known(_root));
            foreach (var (name, when) in new[] { ("ana", 10.0), ("bo", 20.0) })
            {
                var folder = GameAccount.FolderFor(_root, "play.example.org", name);
                Directory.CreateDirectory(folder);
                var link = new CloudLink { Server = "https://play.example.org/", Player = name, Token = name == "bo" ? "t" : null, LastSync = when };
                link.Save(folder);
            }

            var known = GameAccount.Known(_root);
            CollectionAssert.AreEqual(new[] { "bo", "ana" }, known.Select(account => account.Player));
            CollectionAssert.AreEqual(new[] { true, false }, known.Select(account => account.SignedIn));
            Assert.IsFalse(known[0].HasSaves);
        }

        [Test]
        public void ANewAccountHasNobodyUntilACharacterIsMade()
        {
            using (var session = CharacterSession.Open(Catalog, _root, null, null, new List<string>(), () => 1000))
            {
                Assert.IsTrue(session.Pending);
                Assert.IsEmpty(session.Repository.CharacterIds(), "nothing is saved for them");
                Assert.AreEqual(0, session.Account.Population);
                Assert.Throws<StorageException>(() => session.Commit(session.Profile), "there is nobody to change");
                Assert.IsFalse(session.Tick(5000));

                var made = session.CreateCharacter("Ana", null, null, profile => StarterCharacter.Equip(profile, Catalog));
                Assert.IsFalse(session.Pending);
                Assert.AreEqual(1, session.Account.Population);
                Assert.AreEqual(90, Supplies.Rounds(made, GearLoader.Load(Catalog)));
                var second = session.CreateCharacter("Bo", null, null);
                Assert.IsEmpty(second.Stash.Stash, "the kit is for the first");
            }

            using (var again = CharacterSession.Open(Catalog, _root, null, null, new List<string>(), () => 2000))
            {
                Assert.IsFalse(again.Pending);
            }
        }

        [Test]
        public void ScreensStayShutWhileThereIsNobody()
        {
            var shown = "";
            ScreenNavigator.Register("test-a", () => shown = "a", () => { });
            ScreenNavigator.Register("test-b", () => shown = "b", () => { });
            try
            {
                ScreenNavigator.Allowed = name => name == "test-a";
                ScreenNavigator.Go("test-a");
                ScreenNavigator.Go("test-b");
                Assert.AreEqual("a", shown);
                ScreenNavigator.Allowed = null;
                ScreenNavigator.Go("test-b");
                Assert.AreEqual("b", shown);
            }
            finally
            {
                ScreenNavigator.Unregister("test-a");
                ScreenNavigator.Unregister("test-b");
            }
        }
    }
}
