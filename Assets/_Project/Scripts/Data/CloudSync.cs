using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>The server's side of a sync, as the sync sees it. <see cref="CloudClient"/> is the real one.</summary>
    public interface ICloudRemote
    {
        Task<IReadOnlyList<RemoteFile>> List();

        /// <summary>The bytes and revision, or null if the server has no live copy.</summary>
        Task<(byte[] Content, long Revision)?> Get(string path);

        /// <summary>Writes (bytes) or deletes (null) if <paramref name="expected"/> is current; Written is false on a conflict.</summary>
        Task<(bool Written, long Revision)> Put(string path, byte[] content, long expected);
    }

    /// <summary>A failure to reach the server or one it refused, with a message for the player.</summary>
    public sealed class CloudException : Exception
    {
        public CloudException(string message, HttpStatusCode? status = null) : base(message) => Status = status;

        public HttpStatusCode? Status { get; }
    }

    /// <summary>The HTTP client for a Safehouse server (see the server's Program.cs for the API).</summary>
    public sealed class CloudClient : ICloudRemote, IDisposable
    {
        private readonly HttpClient _http;

        public CloudClient(string server, string token = null)
        {
            Server = Normalize(server);
            _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(Server), Timeout = TimeSpan.FromSeconds(20) };
            Token = token;
        }

        public string Server { get; }

        public string Token
        {
            get => _http.DefaultRequestHeaders.Authorization?.Parameter;
            set => _http.DefaultRequestHeaders.Authorization = string.IsNullOrEmpty(value) ? null : new AuthenticationHeaderValue("Bearer", value);
        }

        /// <summary>"play.example.org" → "https://play.example.org/", "localhost:5080" → "http://localhost:5080/". Throws <see cref="CloudException"/> for nonsense.</summary>
        public static string Normalize(string server)
        {
            var text = (server ?? "").Trim();
            if (text.Length == 0)
            {
                throw new CloudException("Enter the server address, for example localhost:5080.");
            }

            if (!text.Contains("://"))
            {
                // only this PC is reached in the clear; anything else carries a password over the internet
                var bare = Uri.TryCreate("http://" + text, UriKind.Absolute, out var guess) && guess.IsLoopback;
                text = (bare ? "http://" : "https://") + text;
            }

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                throw new CloudException($"'{server}' is not a server address.");
            }

            if (uri.Scheme == "http" && !uri.IsLoopback)
            {
                throw new CloudException("Use https:// - without it your password and saves travel unencrypted.");
            }

            return uri.Scheme + "://" + uri.Authority + "/"; // never the user:password part of an address
        }

        public async Task Check()
        {
            var health = JObject.Parse(await Text(await Send(HttpMethod.Get, "api/health")));
            if (health.Value<string>("server") != "safehouse")
            {
                throw new CloudException("That address answers, but it is not a Safehouse server.");
            }

            if (health.Value<int>("protocol") != CloudProtocol.Version)
            {
                throw new CloudException($"The server speaks protocol {health.Value<int>("protocol")}, this game {CloudProtocol.Version}. Update the older one.");
            }
        }

        public Task Register(string name, string password, string invite) =>
            Send(HttpMethod.Post, "api/register", Credentials(name, password, invite));

        /// <summary>Signs in and keeps the token; returns the name as the server spells it.</summary>
        public async Task<string> Login(string name, string password)
        {
            var answer = JObject.Parse(await Text(await Send(HttpMethod.Post, "api/login", Credentials(name, password))));
            Token = answer.Value<string>("token");
            return answer.Value<string>("name");
        }

        public async Task Logout()
        {
            try
            {
                await Send(HttpMethod.Post, "api/logout");
            }
            finally
            {
                Token = null;
            }
        }

        /// <summary>Whether the signed-in account is a GM's. A server from before GM accounts has none.</summary>
        public async Task<bool> IsGm()
        {
            var answer = await Send(HttpMethod.Get, "api/me", allowed: HttpStatusCode.NotFound);
            return answer.StatusCode != HttpStatusCode.NotFound && JObject.Parse(await Text(answer)).Value<bool>("gm");
        }

        public Task ChangePassword(string old, string password) =>
            Send(HttpMethod.Post, "api/password", Json(new JObject { ["old"] = old ?? "", ["new"] = password ?? "" }));

        /// <summary>A GM request: asks (no body) or does something. The server refuses it from anyone but a GM.</summary>
        public async Task<JObject> Gm(string action, JObject body)
        {
            var text = await Text(await Send(body == null ? HttpMethod.Get : HttpMethod.Post, "api/gm/" + action, body == null ? null : Json(body)));
            // times stay the text the server sent: read as dates they would lose their time zone
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            {
                return JObject.Load(reader);
            }
        }

        private static HttpContent Json(JObject body) => new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

        public async Task<IReadOnlyList<RemoteFile>> List()
        {
            var files = JArray.Parse(await Text(await Send(HttpMethod.Get, "api/files")));
            return files.Select(file => new RemoteFile(file.Value<string>("path"), file.Value<long>("revision"),
                file.Value<string>("hash"), file.Value<bool>("deleted"))).ToList();
        }

        public async Task<(byte[] Content, long Revision)?> Get(string path)
        {
            var response = await Send(HttpMethod.Get, "api/files/" + path, allowed: HttpStatusCode.NotFound);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            var revision = long.Parse(response.Headers.GetValues("X-Revision").First());
            return (await response.Content.ReadAsByteArrayAsync(), revision);
        }

        public async Task<(bool Written, long Revision)> Put(string path, byte[] content, long expected)
        {
            var response = await Send(content == null ? HttpMethod.Delete : HttpMethod.Put, $"api/files/{path}?base={expected}",
                content == null ? null : new ByteArrayContent(content), HttpStatusCode.Conflict);
            var revision = JObject.Parse(await Text(response)).Value<long>("revision");
            return (response.StatusCode != HttpStatusCode.Conflict, revision);
        }

        private static HttpContent Credentials(string name, string password, string invite = null) =>
            new StringContent(new JObject { ["name"] = name ?? "", ["password"] = password ?? "", ["invite"] = invite ?? "" }.ToString(Formatting.None),
                Encoding.UTF8, "application/json");

        private async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent content = null,
            HttpStatusCode? allowed = null)
        {
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(new HttpRequestMessage(method, path) { Content = content });
            }
            catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException)
            {
                throw new CloudException($"Cannot reach {Server}: {error.Message}");
            }

            if (response.IsSuccessStatusCode || response.StatusCode == allowed)
            {
                return response;
            }

            string message;
            try
            {
                message = JObject.Parse(await Text(response)).Value<string>("error");
            }
            catch (JsonException)
            {
                message = null;
            }

            throw new CloudException(message ?? $"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
        }

        private static async Task<string> Text(HttpResponseMessage response) => await response.Content.ReadAsStringAsync();

        public void Dispose() => _http.Dispose();
    }

    /// <summary>
    /// The data folder's cloud bookkeeping, <c>cloud.json</c>: which server and player it syncs with, the
    /// sign-in token, and for each file the revision and hash it had at the last sync. It never syncs itself.
    /// </summary>
    public sealed class CloudLink
    {
        public const string FileName = "cloud.json";

        public string Server { get; set; }
        public string Player { get; set; }
        public string Token { get; set; }
        public double LastSync { get; set; }

        /// <summary>Whether the server said this is a GM's account. Only decides what is shown.</summary>
        public bool Gm { get; set; }
        public Dictionary<string, SyncedFile> Files { get; } = new Dictionary<string, SyncedFile>();

        public bool SignedIn => !string.IsNullOrEmpty(Token);

        public static CloudLink Load(string dataFolder)
        {
            var link = new CloudLink();
            var path = Path.Combine(dataFolder, FileName);
            if (!File.Exists(path))
            {
                return link;
            }

            try
            {
                var json = JObject.Parse(File.ReadAllText(path));
                link.Server = json.Value<string>("server");
                link.Player = json.Value<string>("player");
                link.Token = json.Value<string>("token");
                link.LastSync = json.Value<double?>("last_sync") ?? 0;
                link.Gm = json.Value<bool?>("gm") ?? false;
                if (json["files"] is JObject files)
                {
                    foreach (var file in files.Properties())
                    {
                        link.Files[file.Name] = new SyncedFile(file.Value.Value<long>("revision"), file.Value.Value<string>("hash"));
                    }
                }
            }
            catch (Exception error) when (error is JsonException || error is IOException || error is InvalidCastException)
            {
                // A damaged record only costs a slower next sync: every file is compared afresh.
                link = new CloudLink();
            }

            return link;
        }

        public void Save(string dataFolder)
        {
            var files = new JObject();
            foreach (var pair in Files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                files[pair.Key] = new JObject { ["revision"] = pair.Value.Revision, ["hash"] = pair.Value.Hash };
            }

            var json = new JObject
            {
                ["server"] = Server,
                ["player"] = Player,
                ["token"] = Token,
                ["last_sync"] = LastSync,
                ["gm"] = Gm,
                ["files"] = files,
            };
            AtomicFile.Write(Path.Combine(dataFolder, FileName), new UTF8Encoding(false).GetBytes(json.ToString(Formatting.Indented) + "\n"));
        }

        /// <summary>Points the folder at a server and player. A different one than before forgets every file's record.</summary>
        public void Attach(string server, string player, string token)
        {
            if (!string.Equals(server, Server, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(player, Player, StringComparison.OrdinalIgnoreCase))
            {
                Files.Clear();
                LastSync = 0;
            }

            Server = server;
            Player = player;
            Token = token;
        }
    }

    /// <summary>How a sync settles a file both sides changed. Ask leaves it alone and reports it.</summary>
    public enum ConflictChoice
    {
        Ask,
        UseServer,
        KeepLocal,
    }

    public sealed class SyncReport
    {
        public List<string> Uploaded { get; } = new List<string>();
        public List<string> Downloaded { get; } = new List<string>();
        public List<string> DeletedHere { get; } = new List<string>();
        public List<string> DeletedThere { get; } = new List<string>();
        public List<string> Conflicts { get; } = new List<string>();
        public List<string> Problems { get; } = new List<string>();

        /// <summary>True when files on this machine changed, so the open character must be read again.</summary>
        public bool ChangedHere => Downloaded.Count + DeletedHere.Count > 0;

        public string Summary =>
            Uploaded.Count + Downloaded.Count + DeletedHere.Count + DeletedThere.Count + Conflicts.Count + Problems.Count == 0
                ? "Everything is up to date."
                : string.Join(", ", new[]
                {
                    Uploaded.Count > 0 ? $"{Uploaded.Count} uploaded" : null,
                    Downloaded.Count > 0 ? $"{Downloaded.Count} downloaded" : null,
                    DeletedHere.Count + DeletedThere.Count > 0 ? $"{DeletedHere.Count + DeletedThere.Count} removed" : null,
                    Conflicts.Count > 0 ? $"{Conflicts.Count} changed on both sides" : null,
                    Problems.Count > 0 ? $"{Problems.Count} failed" : null,
                }.Where(part => part != null)) + ".";
    }

    /// <summary>
    /// One sync of a data folder with the server: every file that travels is compared on both sides and
    /// uploaded, downloaded or removed by <see cref="CloudProtocol.Decide"/>. Nothing is ever lost to it: a file
    /// this machine changed is never overwritten unless the player chose the server's copy, and a file that is
    /// replaced or removed here is first copied to <c>recovery/</c>.
    /// </summary>
    public sealed class CloudSync
    {
        private readonly string _folder;
        private readonly ICloudRemote _remote;
        private readonly CloudLink _link;
        private readonly Func<double> _clock;

        public CloudSync(string dataFolder, ICloudRemote remote, CloudLink link, Func<double> clock = null)
        {
            _folder = dataFolder;
            _remote = remote;
            _link = link;
            _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        /// <summary>The files of the folder that travel, by their sync path ("saves/…json").</summary>
        public IReadOnlyList<string> LocalFiles()
        {
            var found = new List<string>();
            if (File.Exists(Path.Combine(_folder, "account.json")))
            {
                found.Add("account.json");
            }

            foreach (var kind in new[] { "saves", "expeditions", "sessions" })
            {
                var directory = Path.Combine(_folder, kind);
                if (Directory.Exists(directory))
                {
                    found.AddRange(Directory.GetFiles(directory, "*.json").Select(file => kind + "/" + Path.GetFileName(file))
                        .Where(CloudProtocol.IsSyncable));
                }
            }

            return found;
        }

        private string Full(string path) => Path.Combine(_folder, path.Replace('/', Path.DirectorySeparatorChar));

        private string LocalHash(string path)
        {
            var full = Full(path);
            return File.Exists(full) ? CloudProtocol.Hash(File.ReadAllBytes(full)) : null;
        }

        public async Task<SyncReport> Run(ConflictChoice conflicts = ConflictChoice.Ask)
        {
            var report = new SyncReport();
            var remote = (await _remote.List()).ToDictionary(file => file.Path, StringComparer.Ordinal);
            var paths = LocalFiles().Concat(remote.Keys).Concat(_link.Files.Keys).Where(CloudProtocol.IsSyncable)
                .Distinct(StringComparer.Ordinal).OrderBy(path => path == "account.json" ? 0 : 1).ThenBy(path => path, StringComparer.Ordinal)
                .ToList();
            foreach (var path in paths)
            {
                try
                {
                    await One(path, remote.TryGetValue(path, out var server) ? server : null, conflicts, report);
                }
                catch (Exception error) when (error is CloudException || error is IOException || error is StorageException
                    || error is UnauthorizedAccessException || error is ValidationException)
                {
                    report.Problems.Add($"{path}: {error.Message}");
                    if (error is CloudException cloud && cloud.Status == HttpStatusCode.Unauthorized)
                    {
                        break; // the sign-in ran out: every other file would fail the same way
                    }
                }
            }

            _link.LastSync = _clock();
            _link.Save(_folder);
            return report;
        }

        private async Task One(string path, RemoteFile server, ConflictChoice conflicts, SyncReport report)
        {
            var local = LocalHash(path);
            _link.Files.TryGetValue(path, out var last);
            var action = CloudProtocol.Decide(local, last, server);
            if (action == SyncAction.Conflict)
            {
                action = conflicts == ConflictChoice.UseServer
                    ? (server == null || server.Deleted ? SyncAction.DeleteHere : SyncAction.Download)
                    : conflicts == ConflictChoice.KeepLocal
                        ? (local == null ? SyncAction.DeleteThere : SyncAction.Upload)
                        : SyncAction.Conflict;
            }

            switch (action)
            {
                case SyncAction.None:
                    return;
                case SyncAction.Record:
                    _link.Files[path] = new SyncedFile(server?.Revision ?? 0, local);
                    return;
                case SyncAction.Conflict:
                    report.Conflicts.Add(path);
                    return;
                case SyncAction.Upload:
                case SyncAction.DeleteThere:
                {
                    var bytes = action == SyncAction.Upload ? File.ReadAllBytes(Full(path)) : null;
                    var (written, revision) = await _remote.Put(path, bytes, server?.Revision ?? 0);
                    if (!written)
                    {
                        report.Conflicts.Add(path); // someone else wrote it since the list: the next sync sorts it out
                        return;
                    }

                    _link.Files[path] = new SyncedFile(revision, bytes == null ? null : CloudProtocol.Hash(bytes));
                    (bytes == null ? report.DeletedThere : report.Uploaded).Add(path);
                    return;
                }

                case SyncAction.Download:
                {
                    var copy = await _remote.Get(path);
                    if (copy == null)
                    {
                        return; // removed since the list; the next sync sees the deletion
                    }

                    CloudProtocol.Check(path, copy.Value.Content);
                    if (LocalHash(path) != local)
                    {
                        report.Conflicts.Add(path); // the game saved it while we were fetching: keep that
                        return;
                    }

                    Keep(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(Full(path)));
                    AtomicFile.Write(Full(path), copy.Value.Content);
                    _link.Files[path] = new SyncedFile(copy.Value.Revision, CloudProtocol.Hash(copy.Value.Content));
                    report.Downloaded.Add(path);
                    return;
                }

                case SyncAction.DeleteHere:
                    Keep(path);
                    foreach (var file in new[] { Full(path), Full(path) + ".bak" })
                    {
                        // the backup too: otherwise the game would restore the file from it and the next sync
                        // would bring the deleted character back to the server
                        if (File.Exists(file))
                        {
                            File.Delete(file);
                        }
                    }

                    _link.Files[path] = new SyncedFile(server?.Revision ?? 0, null);
                    report.DeletedHere.Add(path);
                    return;
            }
        }

        /// <summary>Copies the file this machine has to recovery/ before a sync replaces or removes it.</summary>
        private void Keep(string path)
        {
            var full = Full(path);
            if (!File.Exists(full))
            {
                return;
            }

            var recovery = Path.Combine(_folder, "recovery");
            Directory.CreateDirectory(recovery);
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            File.Copy(full, Path.Combine(recovery, $"cloud-{stamp}-{path.Replace('/', '-')}"), overwrite: true);
        }
    }
}
