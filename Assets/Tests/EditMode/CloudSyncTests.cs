using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Tests.EditMode
{
    /// <summary>The cloud save: what a sync decides, and two machines sharing one server without losing anything.</summary>
    public sealed class CloudSyncTests
    {
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());

        private readonly List<string> _folders = new List<string>();

        [TearDown]
        public void TearDown()
        {
            foreach (var folder in _folders.Where(Directory.Exists))
            {
                Directory.Delete(folder, recursive: true);
            }

            _folders.Clear();
        }

        private string Folder()
        {
            var folder = Path.Combine(Path.GetTempPath(), "safehouse-cloud-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            _folders.Add(folder);
            return folder;
        }

        /// <summary>The server's rules (Store.Write) in memory: content is checked, a write must name the current revision.</summary>
        private sealed class FakeServer : ICloudRemote
        {
            private readonly Dictionary<string, (byte[] Content, long Revision)> _files = new Dictionary<string, (byte[], long)>();

            public Task<IReadOnlyList<RemoteFile>> List() => Task.FromResult<IReadOnlyList<RemoteFile>>(_files.Select(pair =>
                new RemoteFile(pair.Key, pair.Value.Revision, pair.Value.Content == null ? null : CloudProtocol.Hash(pair.Value.Content),
                    pair.Value.Content == null)).ToList());

            public Task<(byte[] Content, long Revision)?> Get(string path) =>
                Task.FromResult(_files.TryGetValue(path, out var file) && file.Content != null ? file : ((byte[], long)?)null);

            public Task<(bool Written, long Revision)> Put(string path, byte[] content, long expected)
            {
                if (content != null)
                {
                    CloudProtocol.Check(path, content);
                }

                var current = _files.TryGetValue(path, out var file) ? file.Revision : 0;
                if (current != expected)
                {
                    return Task.FromResult((false, current));
                }

                _files[path] = (content, current + 1);
                return Task.FromResult((true, current + 1));
            }
        }

        private static SyncReport Sync(string folder, FakeServer server, ConflictChoice choice = ConflictChoice.Ask)
        {
            var link = CloudLink.Load(folder);
            link.Attach("http://test/", "tester", "token");
            var report = new CloudSync(folder, server, link).Run(choice).GetAwaiter().GetResult();
            Assert.IsEmpty(report.Problems, string.Join("\n", report.Problems));
            return report;
        }

        private static Profile Character(string folder, string name) => new ProfileRepository(folder, Catalog).Create(name);

        private static string SavePath(Profile profile) => "saves/" + profile.ProfileId + ".json";

        private static byte[] Bytes(string folder, string path) =>
            File.ReadAllBytes(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)));

        [Test]
        public void ASyncDecidesFromBothSidesAndTheLastSync()
        {
            var last = new SyncedFile(3, "a");
            RemoteFile Server(long revision, string hash, bool deleted = false) => new RemoteFile("account.json", revision, hash, deleted);

            Assert.AreEqual(SyncAction.Upload, CloudProtocol.Decide("a", null, null), "new here");
            Assert.AreEqual(SyncAction.Download, CloudProtocol.Decide(null, null, Server(1, "b")), "new there");
            Assert.AreEqual(SyncAction.Record, CloudProtocol.Decide("a", null, Server(1, "a")), "the same on both");
            Assert.AreEqual(SyncAction.Conflict, CloudProtocol.Decide("a", null, Server(1, "b")), "two different first copies");
            Assert.AreEqual(SyncAction.None, CloudProtocol.Decide("a", last, Server(3, "a")));
            Assert.AreEqual(SyncAction.Upload, CloudProtocol.Decide("c", last, Server(3, "a")), "changed here");
            Assert.AreEqual(SyncAction.Download, CloudProtocol.Decide("a", last, Server(4, "d")), "changed there");
            Assert.AreEqual(SyncAction.Conflict, CloudProtocol.Decide("c", last, Server(4, "d")), "changed on both");
            Assert.AreEqual(SyncAction.DeleteHere, CloudProtocol.Decide("a", last, Server(4, null, deleted: true)));
            Assert.AreEqual(SyncAction.DeleteThere, CloudProtocol.Decide(null, last, Server(3, "a")));
            Assert.AreEqual(SyncAction.Upload, CloudProtocol.Decide("a", last, null), "a server that lost the file gets it back");
        }

        [Test]
        public void TwoMachinesShareCharactersThroughTheServer()
        {
            var server = new FakeServer();
            var home = Folder();
            var laptop = Folder();
            var ana = Character(home, "Ana");

            Assert.AreEqual(1, Sync(home, server).Uploaded.Count);
            var first = Sync(laptop, server);
            Assert.AreEqual(new[] { SavePath(ana) }, first.Downloaded.ToArray());
            CollectionAssert.AreEqual(Bytes(home, SavePath(ana)), Bytes(laptop, SavePath(ana)));
            Assert.AreEqual("Everything is up to date.", Sync(laptop, server).Summary);

            var repository = new ProfileRepository(laptop, Catalog);
            repository.Save(repository.Load(ana.ProfileId).With(money: 12345));
            Assert.AreEqual(1, Sync(laptop, server).Uploaded.Count);
            Assert.AreEqual(1, Sync(home, server).Downloaded.Count);
            Assert.AreEqual(12345, new ProfileRepository(home, Catalog).Load(ana.ProfileId).Money);
        }

        [Test]
        public void AFileChangedOnBothSidesIsLeftAloneUntilThePlayerChooses()
        {
            var server = new FakeServer();
            var home = Folder();
            var laptop = Folder();
            var ana = Character(home, "Ana");
            Sync(home, server);
            Sync(laptop, server);

            var atHome = new ProfileRepository(home, Catalog);
            atHome.Save(atHome.Load(ana.ProfileId).With(money: 111));
            var onLaptop = new ProfileRepository(laptop, Catalog);
            onLaptop.Save(onLaptop.Load(ana.ProfileId).With(money: 222));
            Sync(laptop, server);

            var clash = Sync(home, server);
            Assert.AreEqual(new[] { SavePath(ana) }, clash.Conflicts.ToArray());
            Assert.AreEqual(111, atHome.Load(ana.ProfileId).Money, "nothing is overwritten while it is undecided");

            Assert.AreEqual(1, Sync(home, server, ConflictChoice.UseServer).Downloaded.Count);
            Assert.AreEqual(222, atHome.Load(ana.ProfileId).Money);
            Assert.IsTrue(Directory.GetFiles(Path.Combine(home, "recovery"), "cloud-*").Length > 0,
                "the copy it replaced is kept in recovery/");
        }

        [Test]
        public void ADeletedCharacterGoesAwayEverywhereWithoutComingBackFromItsBackup()
        {
            var server = new FakeServer();
            var home = Folder();
            var laptop = Folder();
            var ana = Character(home, "Ana");
            var bob = Character(home, "Bob");
            Sync(home, server);
            var onLaptop = new ProfileRepository(laptop, Catalog);
            Sync(laptop, server);
            onLaptop.Save(onLaptop.Load(bob.ProfileId).With(money: 5)); // gives Bob a .bak on the laptop
            Sync(laptop, server);
            Sync(home, server);

            new ProfileRepository(home, Catalog).Delete(bob.ProfileId);
            Assert.AreEqual(1, Sync(home, server).DeletedThere.Count);
            Assert.AreEqual(1, Sync(laptop, server).DeletedHere.Count);
            Assert.IsFalse(onLaptop.Exists(bob.ProfileId));
            Assert.IsFalse(File.Exists(Path.Combine(laptop, "saves", bob.ProfileId + ".json.bak")));
            Assert.AreEqual("Everything is up to date.", Sync(laptop, server).Summary);
            Assert.IsTrue(onLaptop.Exists(ana.ProfileId));
        }

        [Test]
        public void OnlyThisPcIsReachedWithoutEncryption()
        {
            Assert.AreEqual("https://play.example.org/", CloudClient.Normalize("play.example.org"));
            Assert.AreEqual("https://play.example.org:8443/", CloudClient.Normalize("https://play.example.org:8443/x?y"));
            Assert.AreEqual("http://localhost:5080/", CloudClient.Normalize(" localhost:5080 "));
            Assert.AreEqual("http://127.0.0.1:5080/", CloudClient.Normalize("http://127.0.0.1:5080"));
            foreach (var bad in new[] { "http://play.example.org", "http://localhost.example.org", "http://192.168.0.5:5080", "ftp://localhost", "" })
            {
                Assert.Throws<CloudException>(() => CloudClient.Normalize(bad), bad);
            }
        }

        [Test]
        public void TheServerOnlyTakesFilesTheGameCanOpen()
        {
            var folder = Folder();
            var ana = Character(folder, "Ana");
            var bytes = Bytes(folder, SavePath(ana));

            Assert.DoesNotThrow(() => CloudProtocol.Check(SavePath(ana), bytes));
            Assert.Throws<ValidationException>(() => CloudProtocol.Check("saves/" + new string('0', 32) + ".json", bytes), "id mismatch");
            Assert.Throws<ValidationException>(() => CloudProtocol.Check(SavePath(ana), Encoding.UTF8.GetBytes("{\"x\":1}")));
            Assert.Throws<ValidationException>(() => CloudProtocol.Check(SavePath(ana), Encoding.UTF8.GetBytes("not json")));
            Assert.IsFalse(CloudProtocol.IsSyncable("../account.json"));
            Assert.IsFalse(CloudProtocol.IsSyncable("saves/" + ana.ProfileId + ".json.bak"));
            Assert.IsFalse(CloudProtocol.IsSyncable("cloud.json"));
        }
    }
}
