using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;
using Safehouse.UI.Sample;

namespace Safehouse.Tests
{
    /// <summary>The open character: how it is chosen, and that a change either saves or does not happen.</summary>
    public sealed class CharacterSessionTests
    {
        private static Dictionary<string, ItemDefinition> _catalog;

        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());

        private string _folder;
        private readonly List<IDisposable> _open = new List<IDisposable>();

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "safehouse-session-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            CloseAll();
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        private void CloseAll()
        {
            foreach (var session in _open)
            {
                session.Dispose();
            }

            _open.Clear();
        }

        private CharacterSession Open(string preferredId = null, ICollection<string> notices = null,
            Func<double> clock = null)
        {
            var session = CharacterSession.Open(Catalog, _folder, () => SampleCharacter.Build(Catalog), preferredId,
                notices, clock);
            _open.Add(session);
            return session;
        }

        private static int _next;
        private static string NewId() => (++_next).ToString("x32");

        [Test]
        public void AnEmptyFolderStartsWithTheSampleCharacterAndSavesIt()
        {
            var session = Open();

            Assert.AreEqual(SampleCharacter.Name, session.Profile.DisplayName);
            Assert.Greater(session.Profile.Stash.Stash.Count, 0);
            Assert.AreEqual((10, 20), (session.Profile.Stash.StashWidth, session.Profile.Stash.StashHeight));
            Assert.IsTrue(session.Repository.Exists(session.Profile.ProfileId), "it is a real, saved character");
            Assert.IsTrue(session.AccountRepository.Exists, "a default account is created with the first character");
            Assert.AreEqual(1, session.Account.CharacterOrder.Count);
            Assert.AreEqual(session.Profile.ProfileId, session.Account.CharacterOrder[0]);
        }

        [Test]
        public void TheSampleIsNotCreatedAgainOnceTheFolderHasACharacter()
        {
            Open();
            CloseAll();

            var again = Open();

            Assert.AreEqual(1, again.Repository.CharacterIds().Count);
        }

        [Test]
        public void ThePreferredCharacterOpensIfItExistsOtherwiseTheFirstByName()
        {
            var repository = new ProfileRepository(_folder, Catalog);
            var zed = repository.Create("Zed");
            repository.Create("Ana");

            Assert.AreEqual("Ana", Open().Profile.DisplayName);
            CloseAll();

            Assert.AreEqual("Zed", Open(zed.ProfileId).Profile.DisplayName);
            CloseAll();

            Assert.AreEqual("Ana", Open(NewId()).Profile.DisplayName, "an unknown id falls back");
        }

        private static GundogSheet ClassedSheet() =>
            new GundogSheet(Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => 6), "medic", "assault",
                new[] { new GundogArtPick(Gundog.FindClass("medic").Arts.First(art => art.Choice == GundogArtChoice.None).ArtId) },
                new Dictionary<string, int> { ["medicine"] = 3 },
                Enumerable.Repeat("", Gundog.CareerLines).ToList(), 2, "병장", "", "", "");

        [Test]
        public void EditingRewritesTheNameBioAndSheetButKeepsEverythingElse()
        {
            var session = Open();
            session.Commit(session.Profile.With(money: 777));
            var before = session.Profile;
            var bio = before.Bio.ToDictionary(pair => pair.Key, pair => pair.Value);
            bio[CharacterSheet.BioFields[0]] = "edited";

            session.EditCharacter("Renamed", bio, ClassedSheet());

            var saved = session.Repository.Load(before.ProfileId);
            Assert.AreEqual("Renamed", saved.DisplayName);
            Assert.AreEqual("edited", saved.Bio[CharacterSheet.BioFields[0]]);
            Assert.AreEqual("medic", saved.Gundog.MainClass);
            Assert.AreEqual(3, saved.Gundog.SkillLevels["medicine"]);
            Assert.AreEqual("병장", saved.Gundog.Rank);
            Assert.AreEqual(777, saved.Money);
            Assert.AreEqual(before.Stash.Stash.Count, saved.Stash.Stash.Count);
            Assert.AreEqual("Renamed", session.Profile.DisplayName, "the edit is the open character now");
        }

        [Test]
        public void ASheetCannotBeEditedWhileTheCharacterIsOnAnExpedition()
        {
            var session = Open();
            session.Commit(session.Profile.With(status: CharacterSheet.OnExpedition));
            var before = session.Profile;

            Assert.Throws<StorageException>(() => session.EditCharacter("Nope", before.Bio, ClassedSheet()));
            Assert.AreSame(before, session.Profile);
            Assert.IsFalse(session.Repository.Load(before.ProfileId).Gundog.HasClass);
        }

        [Test]
        public void ACommittedChangeIsOnDiskAndBecomesTheOpenCharacter()
        {
            var session = Open();
            var before = session.Profile;

            session.Commit(before.With(money: 4242));

            Assert.AreEqual(4242, session.Profile.Money);
            Assert.AreEqual(4242, session.Repository.Load(before.ProfileId).Money);
        }

        [Test]
        public void AChangeThatCannotBeSavedNeverHappens()
        {
            var session = Open();
            var before = session.Profile;
            var path = session.Repository.PathFor(before.ProfileId);

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) // held by "another process"
            {
                Assert.Throws<StorageException>(() => session.Commit(before.With(money: 1)));
            }

            Assert.AreSame(before, session.Profile, "the open character is exactly as it was");
            Assert.AreEqual(before.Money, session.Repository.Load(before.ProfileId).Money);
        }

        [Test]
        public void ACommitCannotChangeWhichCharacterIsOpen()
        {
            var session = Open();
            var other = Profile.CreateNew(NewId(), "Someone Else");

            Assert.Throws<StorageException>(() => session.Commit(other));
        }

        [Test]
        public void SwitchingOpensAnotherCharacterAndAFailedSwitchKeepsTheCurrentOne()
        {
            var session = Open();
            var other = session.Repository.Create("Other");

            session.Switch(other.ProfileId);
            Assert.AreEqual("Other", session.Profile.DisplayName);

            Assert.Throws<StorageException>(() => session.Switch(NewId()));
            Assert.AreEqual("Other", session.Profile.DisplayName, "still the one that was open");
            Assert.AreEqual(2, session.Characters().Count);
        }

        [Test]
        public void TwoCopiesOfTheGameCannotOpenTheSameFolder()
        {
            Open();

            Assert.Throws<StorageException>(() => Open());
        }

        [Test]
        public void AnUnsavedSessionKeepsChangesInMemoryOnly()
        {
            var session = CharacterSession.Unsaved(SampleCharacter.Build(Catalog));

            session.Commit(session.Profile.With(money: 5));
            session.Commit(Account.CreateNew());

            Assert.IsFalse(session.Saves);
            Assert.AreEqual(5, session.Profile.Money);
            Assert.IsFalse(Directory.Exists(_folder));
        }

        [Test]
        public void ADownedCharacterCannotHaveGearOrStashChangedAndOneAwayCanOnlyChangeGear()
        {
            var active = Profile.CreateNew(NewId(), "Ana");
            Assert.IsNull(ProfileRules.StashEditError(active));
            Assert.IsNull(ProfileRules.GearEditError(active));

            var away = active.With(status: "on_expedition");
            StringAssert.Contains("expedition", ProfileRules.StashEditError(away));
            Assert.IsNull(ProfileRules.GearEditError(away), "gear can be changed while away");

            var downed = active.With(status: "downed");
            StringAssert.Contains("downed", ProfileRules.StashEditError(downed));
            StringAssert.Contains("downed", ProfileRules.GearEditError(downed));
        }

        [Test]
        public void TheStarterCharacterIsArmedWithThingsThatExistAndFit()
        {
            var gear = GearLoader.Load(Catalog);
            var starter = Safehouse.UI.StarterCharacter.Build(Catalog);
            foreach (var (slot, itemId) in Safehouse.UI.StarterCharacter.Worn)
            {
                Assert.AreEqual(slot, gear.SlotOf(itemId), itemId);
                Assert.AreEqual(itemId, starter.Loadout.Get(slot).ItemId);
            }

            Assert.AreEqual(90, Supplies.Rounds(starter, gear));
            Assert.AreEqual(starter.ProfileId, ProfileSerializer.FromJson(ProfileSerializer.ToJson(starter)).ProfileId);
            Assert.AreNotEqual(starter.ProfileId, Safehouse.UI.StarterCharacter.Build(Catalog).ProfileId);
        }

        [Test]
        public void SavesFromBeforeTheRenameAreCopiedOnceAndLeftAlone()
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "safehouse-adopt-" + System.Guid.NewGuid().ToString("N"));
            var old = System.IO.Path.Combine(root, "old");
            var now = System.IO.Path.Combine(root, "now");
            try
            {
                ProfileRepository.AdoptOldFolder(old, now);
                Assert.IsFalse(System.IO.Directory.Exists(now), "nothing to copy");
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(old, "saves"));
                System.IO.File.WriteAllText(System.IO.Path.Combine(old, "saves", "a.json"), "one");
                System.IO.File.WriteAllText(System.IO.Path.Combine(old, ".safehouse.lock"), "");
                ProfileRepository.AdoptOldFolder(old, now);
                Assert.AreEqual("one", System.IO.File.ReadAllText(System.IO.Path.Combine(now, "saves", "a.json")));
                Assert.IsFalse(System.IO.File.Exists(System.IO.Path.Combine(now, ".safehouse.lock")));
                System.IO.File.WriteAllText(System.IO.Path.Combine(old, "saves", "a.json"), "two");
                ProfileRepository.AdoptOldFolder(old, now);
                Assert.AreEqual("one", System.IO.File.ReadAllText(System.IO.Path.Combine(now, "saves", "a.json")), "only once");
                Assert.AreEqual("two", System.IO.File.ReadAllText(System.IO.Path.Combine(old, "saves", "a.json")));
            }
            finally
            {
                if (System.IO.Directory.Exists(root))
                {
                    System.IO.Directory.Delete(root, true);
                }
            }
        }

        [Test]
        public void FuelBurnsOnlyWhileTheGameIsOpen()
        {
            var startTime = 1000.0;
            var session = Open(clock: () => startTime);
            Assert.AreEqual(startTime, session.Account.LastFuelTick);
            Assert.AreEqual(Hideout.DefaultFuel, session.Account.Hideout.Fuel, 0.0001,
                "no time has elapsed, so fuel should be untouched");
            session.Dispose();

            var later = startTime + 3600.0; // one hour later
            var reopened = Open(clock: () => later);
            Assert.AreEqual(later, reopened.Account.LastFuelTick);
            Assert.AreEqual(Hideout.DefaultFuel, reopened.Account.Hideout.Fuel, 0.0001, "closed, so nothing burned");
            for (var minute = 1; minute <= 60; minute++)
            {
                reopened.Tick(later + minute * 60.0);
            }

            Assert.AreEqual(Hideout.DefaultFuel - 10.0, reopened.Account.Hideout.Fuel, 0.0001,
                "one hour of play for one character");
        }
    }
}
