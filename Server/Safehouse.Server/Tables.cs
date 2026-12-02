using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Server
{
    /// <summary>
    /// Live GM sessions. A GM opens one of their sessions as a table and gets a short join code; players join
    /// with it and bring their characters. The server holds the table, rolls every player's action, sends each
    /// person their own view (players never see secret rolls or notes), and saves the session into the GM's
    /// cloud save after every change, so the GM's game has it on its next sync. See TableProtocol for messages.
    /// </summary>
    public sealed class TableHub
    {
        private const string CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O or 1/I

        private readonly Store _store;
        private readonly GearData _gear;
        private readonly GundogFightNumbers _rules;
        private readonly IReadOnlyDictionary<string, ItemDefinition> _catalog;
        private readonly ConcurrentDictionary<string, Table> _tables = new ConcurrentDictionary<string, Table>();

        public TableHub(Store store, GearData gear, GundogFightNumbers rules, IReadOnlyDictionary<string, ItemDefinition> catalog)
        {
            _store = store;
            _gear = gear;
            _rules = rules;
            _catalog = catalog;
        }

        private readonly ConcurrentDictionary<Member, bool> _connected = new ConcurrentDictionary<Member, bool>();

        private sealed class Table
        {
            public readonly object Gate = new object();
            public string Code;
            public long GmUser;
            public string GmName;
            public GmSession Session;
            public long Version;
            public readonly PythonRandom Random = PythonRandom.Create();
            public readonly List<Member> Members = new List<Member>();

            /// <summary>
            /// Characters at the table by profile id: who owns each, the save they brought, and the status they had
            /// before sitting down (what they go back to if the GM takes them off the table unsettled).
            /// </summary>
            public readonly Dictionary<string, (Store.Seat Seat, string Player, Profile Profile)> Characters =
                new Dictionary<string, (Store.Seat, string, Profile)>();

            public GundogSheet SheetOf(SessionToken token) =>
                token.ProfileId != null && Characters.TryGetValue(token.ProfileId, out var seat) ? seat.Profile.Gundog : null;

            public HashSet<string> Own(long user) => new HashSet<string>(Session.Tokens
                .Where(token => token.ProfileId != null && Characters.TryGetValue(token.ProfileId, out var seat) && seat.Seat.Owner == user)
                .Select(token => token.TokenId));
        }

        private sealed class Member
        {
            public WebSocket Socket;
            public long User;
            public string Name;
            public Table Table;
            public readonly SemaphoreSlim Sending = new SemaphoreSlim(1, 1);
        }

        public async Task Serve(WebSocket socket, long user, string name, CancellationToken stop)
        {
            var member = new Member { Socket = socket, User = user, Name = name };
            _connected[member] = true;
            try
            {
                while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
                {
                    var message = await Receive(socket, stop);
                    if (message == null)
                    {
                        break;
                    }

                    List<(Member To, JObject Message)> outgoing;
                    try
                    {
                        outgoing = Handle(member, message);
                    }
                    catch (Exception error) when (error is ValidationException || error is JsonException || error is InvalidCastException
                        || error is StorageException || error is KeyNotFoundException || error is NullReferenceException)
                    {
                        outgoing = new List<(Member, JObject)> { (member, TableProtocol.Error(error.Message)) };
                    }

                    foreach (var (to, payload) in outgoing)
                    {
                        await Send(to, payload);
                    }
                }
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException)
            {
                // the game went away; it can join again
            }
            finally
            {
                _connected.TryRemove(member, out _);
                Leave(member);
                if (socket.State == WebSocketState.Open)
                {
                    try
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    }
                    catch (WebSocketException)
                    {
                    }
                }
            }
        }

        private List<(Member, JObject)> Handle(Member member, JObject message)
        {
            switch (message.Value<string>("type"))
            {
                case "open":
                    return Open(member, GmSessionSerializer.FromJson((JObject)message["session"]));
                case "join":
                {
                    var code = (message.Value<string>("code") ?? "").Trim().ToUpperInvariant();
                    if (!_tables.TryGetValue(code, out var table))
                    {
                        throw new ValidationException($"No table has the code '{code}'.");
                    }

                    Leave(member);
                    lock (table.Gate)
                    {
                        member.Table = table;
                        table.Members.Add(member);
                        return Everyone(table);
                    }
                }

                case "leave":
                    Leave(member);
                    return new List<(Member, JObject)>();
                case "sit":
                    return Sit(member, ProfileSerializer.FromJson(ProfileMigrations.Upgrade(message["profile"])));
                case "set":
                {
                    var table = TableOf(member);
                    lock (table.Gate)
                    {
                        if (member.User != table.GmUser || !_store.IsGm(member.User))
                        {
                            throw new ValidationException("Only the GM changes the table that way.");
                        }

                        var session = GmSessionSerializer.FromJson((JObject)message["session"]);
                        if (session.SessionId != table.Session.SessionId)
                        {
                            throw new ValidationException("That is a different session.");
                        }

                        if (message.Value<long>("base") != table.Version)
                        {
                            // a player acted in between: the GM gets the table as it is now, and tries again
                            return new List<(Member, JObject)> { (member, TableProtocol.Error("The table changed meanwhile; try again.")) }
                                .Concat(For(table, member)).ToList();
                        }

                        if (session.Closed || table.Session.Closed)
                        {
                            throw new ValidationException("A table is closed by settling it, and a settled one does not change.");
                        }

                        // player characters come to a table only by sitting down, once each
                        var known = new HashSet<string>(table.Session.Tokens.Where(token => token.IsPc).Select(token => token.ProfileId));
                        OneTokenEach(session);
                        if (session.Tokens.Any(token => token.IsPc && !known.Contains(token.ProfileId)))
                        {
                            throw new ValidationException("A player character joins a table by sitting down.");
                        }

                        var gone = table.Session.Tokens.Where(token => token.ProfileId != null)
                            .Select(token => token.ProfileId)
                            .Except(session.Tokens.Where(token => token.ProfileId != null).Select(token => token.ProfileId))
                            .ToList();
                        foreach (var profileId in gone)
                        {
                            Release(table, profileId);
                        }

                        return Commit(table, session);
                    }
                }

                case "settle":
                {
                    var table = TableOf(member);
                    lock (table.Gate)
                    {
                        if (member.User != table.GmUser || !_store.IsGm(member.User))
                        {
                            throw new ValidationException("Only the GM settles the table.");
                        }

                        return Settle(table, TableProtocol.SettleEntries(message["entries"]));
                    }
                }

                case "act":
                {
                    var table = TableOf(member);
                    lock (table.Gate)
                    {
                        var command = TableProtocol.Command(message["command"]);
                        var next = GmTable.Play(table.Session, command, table.Own(member.User), table.SheetOf, _rules, table.Random);
                        return Commit(table, next);
                    }
                }

                default:
                    throw new ValidationException("Unknown message.");
            }
        }

        private List<(Member, JObject)> Open(Member member, GmSession session)
        {
            if (!_store.IsGm(member.User))
            {
                throw new ValidationException("Only a GM account can open a table.");
            }

            var existing = _tables.Values.FirstOrDefault(table => table.GmUser == member.User && table.Session.SessionId == session.SessionId);
            Leave(member);
            if (existing != null)
            {
                // the GM came back: the table carries on as the server has it
                lock (existing.Gate)
                {
                    member.Table = existing;
                    existing.Members.Add(member);
                    return Everyone(existing);
                }
            }

            if (session.Closed)
            {
                throw new ValidationException("This session is settled.");
            }

            OneTokenEach(session);
            var seats = _store.SeatsAt(member.User, session.SessionId);
            if (seats.Count > 0)
            {
                // characters are seated here: the server's copy of the table is the one that counts
                var saved = _store.Read(member.User, SessionPath(session));
                session = saved == null ? session
                    : GmSessionSerializer.FromJson((JObject)ProfileSerializer.Parse(Encoding.UTF8.GetString(saved.Value.Content)));
            }

            // nobody is at an old empty table: it is saved, so it can leave memory
            foreach (var old in _tables.Values.Where(table => table.GmUser == member.User))
            {
                lock (old.Gate)
                {
                    if (old.Members.Count == 0)
                    {
                        _tables.TryRemove(old.Code, out _);
                    }
                }
            }

            if (_tables.Values.Count(table => table.GmUser == member.User) >= 5)
            {
                throw new ValidationException("You already have five tables in use.");
            }

            var created = new Table { Code = NewCode(), GmUser = member.User, GmName = member.Name, Session = session };
            foreach (var seat in seats)
            {
                var profile = Current(seat);
                if (profile != null && session.Tokens.Any(token => token.ProfileId == seat.ProfileId))
                {
                    created.Characters[seat.ProfileId] = (seat, _store.Name(seat.Owner), profile);
                }
            }

            lock (created.Gate)
            {
                member.Table = created;
                created.Members.Add(member);
                _tables[created.Code] = created;
                Save(created);
                return Everyone(created);
            }
        }

        private static void OneTokenEach(GmSession session)
        {
            var ids = session.Tokens.Where(token => token.IsPc).Select(token => token.ProfileId).ToList();
            if (ids.Distinct().Count() != ids.Count)
            {
                throw new ValidationException("A player character has more than one token.");
            }
        }

        private static string SessionPath(GmSession session) => "sessions/" + session.SessionId + ".json";

        private List<(Member, JObject)> Sit(Member member, Profile profile)
        {
            var table = TableOf(member);
            var path = "saves/" + profile.ProfileId + ".json";
            CloudProtocol.Check(path, ProfileSerializer.Serialize(profile));
            if (profile.Status == CharacterSheet.OnExpedition)
            {
                throw new ValidationException($"{profile.DisplayName} is out on an expedition; bring them back first.");
            }

            lock (table.Gate)
            {
                if (table.Session.Closed)
                {
                    throw new ValidationException("This session is settled.");
                }

                // Saves are each player's own, so two players can hold the same id (every early save folder began
                // with the same sample character); a table can only tell its characters apart by id.
                if (table.Characters.TryGetValue(profile.ProfileId, out var taken))
                {
                    if (taken.Seat.Owner == member.User)
                    {
                        return Everyone(table); // already seated: what the server holds stays as it is
                    }

                    throw new ValidationException($"{taken.Player}'s character has the same id as this one (both began as " +
                        "the sample character). Bring another character, or make a new one on CHARACTER.");
                }

                if (profile.Status == CharacterSheet.AtTable)
                {
                    throw new ValidationException($"{profile.DisplayName} is at another GM table. That GM settles them or takes them off it.");
                }

                // the server's copy is what sits: one it does not have yet is taken, a different one must sync first
                var bytes = ProfileSerializer.Serialize(profile);
                var stored = _store.Read(member.User, path);
                if (stored != null)
                {
                    var current = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(Encoding.UTF8.GetString(stored.Value.Content))));
                    if (!ProfileSerializer.Serialize(current).AsSpan().SequenceEqual(bytes))
                    {
                        throw new ValidationException($"{profile.DisplayName} differs from the server's copy. Sync (SETTINGS), then bring them again.");
                    }
                }
                else if (!_store.HasRoom(member.User, path, bytes.Length))
                {
                    throw new ValidationException("Your cloud save is full.");
                }

                var existing = table.Session.Tokens.FirstOrDefault(token => token.ProfileId == profile.ProfileId);
                var (x, y) = existing != null ? (existing.X, existing.Y) : GmTable.FreeSquare(table.Session, left: true);
                var fresh = GmRules.FromProfile(profile, _gear, _rules, existing?.TokenId ?? Guid.NewGuid().ToString("N"), x, y);
                var next = table.Session.With(
                    tokens: table.Session.Tokens.Where(token => token.ProfileId != profile.ProfileId).Concat(new[] { fresh }),
                    log: table.Session.Log.Concat(new[] { $"{fresh.Name} joins the table ({member.Name})." }));

                // the character is the table's from now on: the save says so, and the owner's game syncs that
                var seat = new Store.Seat
                {
                    Owner = member.User, ProfileId = profile.ProfileId, Gm = table.GmUser,
                    SessionId = table.Session.SessionId, Prior = profile.Status,
                };
                var seated = profile.With(status: CharacterSheet.AtTable);
                if (!_store.TakeSeat(seat, ProfileSerializer.Serialize(seated)))
                {
                    throw new ValidationException($"{profile.DisplayName} is already at a GM table.");
                }

                table.Characters[profile.ProfileId] = (seat, member.Name, seated);
                return Commit(table, next);
            }
        }

        /// <summary>A character taken off the table unsettled goes back to how it sat down.</summary>
        private void Release(Table table, string profileId)
        {
            if (!table.Characters.TryGetValue(profileId, out var seat))
            {
                return;
            }

            var profile = Current(seat.Seat) ?? seat.Profile;
            _store.EndSeats(new[] { (seat.Seat, ProfileSerializer.Serialize(profile.With(status: seat.Seat.Prior))) });
            table.Characters.Remove(profileId);
        }

        private Profile Current(Store.Seat seat)
        {
            var file = _store.Read(seat.Owner, seat.Path);
            return file == null ? null
                : ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(Encoding.UTF8.GetString(file.Value.Content))));
        }

        /// <summary>
        /// For the admin ("release NAME"): frees a player's characters from tables whose GM is gone, as they sat down.
        /// </summary>
        public static int Release(Store store, string player)
        {
            var seats = store.SeatsOf(player);
            foreach (var seat in seats)
            {
                var file = store.Read(seat.Owner, seat.Path);
                if (file != null)
                {
                    var profile = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(Encoding.UTF8.GetString(file.Value.Content))));
                    store.EndSeats(new[] { (seat, ProfileSerializer.Serialize(profile.With(status: seat.Prior))) });
                }
            }

            return seats.Count;
        }

        /// <summary>
        /// Closes the table: every player character's result (health from the token, the status the GM chose,
        /// XP, roubles, items) is written into its owner's cloud save - all of them or, if one cannot be, none.
        /// </summary>
        private List<(Member, JObject)> Settle(Table table, IReadOnlyList<TableProtocol.SettleEntry> entries)
        {
            if (table.Session.Closed)
            {
                throw new ValidationException("This session is already settled.");
            }

            var results = new List<(Store.Seat Seat, byte[] Save)>();
            var lines = new List<string>();
            foreach (var token in table.Session.Tokens.Where(token => token.IsPc))
            {
                if (!table.Characters.TryGetValue(token.ProfileId, out var seat))
                {
                    throw new ValidationException($"{token.Name}'s save is not on the server. Their player brings them again, or remove them.");
                }

                var entry = entries.FirstOrDefault(candidate => candidate.TokenId == token.TokenId)
                    ?? new TableProtocol.SettleEntry(token.TokenId, token.Out ? CharacterSheet.Downed : CharacterSheet.Active, 0, 0, null);
                var profile = Current(seat.Seat) ?? seat.Profile;
                var after = GmRules.Settle(profile, token, entry.Status, entry.Xp, entry.Roubles, entry.Items, _catalog, _gear);
                var items = entry.Items.Count > 0 ? ", " + string.Join(", ", entry.Items.Select(item => _catalog[item].Name)) : "";
                results.Add((seat.Seat, ProfileSerializer.Serialize(after)));
                lines.Add(
                    $"{after.DisplayName} ({seat.Player}): {entry.Status}, +{entry.Xp} XP, +{entry.Roubles:N0} roubles{items}.");
            }

            var closed = table.Session.With(closed: true,
                log: table.Session.Log.Concat(new[] { "— Session settled —" }).Concat(lines));
            _store.EndSeats(results, table.GmUser, SessionPath(closed), GmSessionSerializer.Serialize(closed));
            table.Session = closed;
            table.Version++;
            return Everyone(table);
        }

        private List<(Member, JObject)> Commit(Table table, GmSession next)
        {
            table.Session = next;
            table.Version++;
            Save(table);
            return Everyone(table);
        }

        /// <summary>The live session goes into the GM's cloud save, so it is never only in the server's memory.</summary>
        private void Save(Table table) =>
            _store.Overwrite(table.GmUser, SessionPath(table.Session), GmSessionSerializer.Serialize(table.Session));

        /// <summary>Closes a player's connections: their sign-in was taken away.</summary>
        public void Drop(long user)
        {
            foreach (var member in _connected.Keys.Where(member => member.User == user))
            {
                member.Socket.Abort();
            }
        }

        /// <summary>Takes all of a player's characters off whatever tables they are at, as they sat down.</summary>
        public async Task<int> Free(long user, string name)
        {
            var freed = 0;
            foreach (var table in _tables.Values)
            {
                var outgoing = new List<(Member To, JObject Message)>();
                lock (table.Gate)
                {
                    var theirs = table.Session.Closed ? new List<string>()
                        : table.Characters.Where(pair => pair.Value.Seat.Owner == user).Select(pair => pair.Key).ToList();
                    if (theirs.Count > 0)
                    {
                        foreach (var profileId in theirs)
                        {
                            Release(table, profileId);
                        }

                        freed += theirs.Count;
                        outgoing = Commit(table, table.Session.With(
                            tokens: table.Session.Tokens.Where(token => token.ProfileId == null || !theirs.Contains(token.ProfileId)),
                            log: table.Session.Log.Concat(new[] { $"{name}'s characters leave the table." })));
                    }
                }

                foreach (var (to, message) in outgoing)
                {
                    await Send(to, message);
                }
            }

            return freed + Release(_store, name); // and those whose table is not open
        }

        private static Table TableOf(Member member) => member.Table ?? throw new ValidationException("Join a table first.");

        private static List<(Member, JObject)> Everyone(Table table) => table.Members.SelectMany(other => For(table, other)).ToList();

        private static IEnumerable<(Member, JObject)> For(Table table, Member member)
        {
            var gm = member.User == table.GmUser;
            var own = table.Own(member.User);
            var seats = table.Session.Tokens
                .Where(token => token.ProfileId != null && table.Characters.ContainsKey(token.ProfileId))
                .ToDictionary(token => token.TokenId, token => table.Characters[token.ProfileId].Player);
            var profiles = table.Characters.Values.Where(seat => gm || seat.Seat.Owner == member.User).Select(seat => seat.Profile);
            yield return (member, TableProtocol.State(table.Code, table.Version, gm, table.GmName, table.Session, own, seats, profiles));
        }

        private static void Leave(Member member)
        {
            var table = member.Table;
            if (table == null)
            {
                return;
            }

            lock (table.Gate)
            {
                table.Members.Remove(member);
            }

            member.Table = null;
        }

        private string NewCode()
        {
            while (true)
            {
                var code = new string(Enumerable.Range(0, 6).Select(_ => CodeLetters[RandomNumberGenerator.GetInt32(CodeLetters.Length)]).ToArray());
                if (!_tables.ContainsKey(code))
                {
                    return code;
                }
            }
        }

        private static async Task<JObject> Receive(WebSocket socket, CancellationToken stop)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), stop);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                message.Write(buffer, 0, part.Count);
                if (message.Length > TableProtocol.MaxMessageBytes)
                {
                    throw new WebSocketException("The message is too large.");
                }

                if (part.EndOfMessage)
                {
                    break;
                }
            }

            try
            {
                return JObject.Parse(Encoding.UTF8.GetString(message.ToArray()));
            }
            catch (JsonException)
            {
                return new JObject { ["type"] = "bad" };
            }
        }

        private static async Task Send(Member member, JObject message)
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToString(Formatting.None));
            await member.Sending.WaitAsync();
            try
            {
                if (member.Socket.State == WebSocketState.Open)
                {
                    await member.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                        new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
                }
            }
            catch (Exception error) when (error is WebSocketException || error is OperationCanceledException || error is ObjectDisposedException)
            {
                // that one dropped; the others still hear
            }
            finally
            {
                member.Sending.Release();
            }
        }
    }
}
