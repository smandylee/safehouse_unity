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
        private readonly ConcurrentDictionary<string, Table> _tables = new ConcurrentDictionary<string, Table>();

        public TableHub(Store store, GearData gear, GundogFightNumbers rules)
        {
            _store = store;
            _gear = gear;
            _rules = rules;
        }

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

            /// <summary>Characters at the table by profile id: who owns each, and the save they brought.</summary>
            public readonly Dictionary<string, (long Owner, string Player, Profile Profile)> Characters =
                new Dictionary<string, (long, string, Profile)>();

            public GundogSheet SheetOf(SessionToken token) =>
                token.ProfileId != null && Characters.TryGetValue(token.ProfileId, out var seat) ? seat.Profile.Gundog : null;

            public HashSet<string> Own(long user) => new HashSet<string>(Session.Tokens
                .Where(token => token.ProfileId != null && Characters.TryGetValue(token.ProfileId, out var seat) && seat.Owner == user)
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
                        if (member.User != table.GmUser)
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

                        return Commit(table, session);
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

            var created = new Table { Code = NewCode(), GmUser = member.User, GmName = member.Name, Session = session };
            foreach (var token in session.Tokens.Where(token => token.ProfileId != null))
            {
                LoadCharacter(created, token.ProfileId);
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

        /// <summary>Reads a character already on the session from its owner's cloud save, if the server has it.</summary>
        private void LoadCharacter(Table table, string profileId)
        {
            var path = "saves/" + profileId + ".json";
            var owner = _store.Read(table.GmUser, path) != null ? table.GmUser : _store.Owner(path); // the GM's own first
            var file = owner == null ? null : _store.Read(owner.Value, path);
            if (file == null)
            {
                return; // not synced yet: the token still plays, without a sheet, until its owner sits again
            }

            var profile = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(Encoding.UTF8.GetString(file.Value.Content))));
            table.Characters[profileId] = (owner.Value, _store.Name(owner.Value), profile);
        }

        private List<(Member, JObject)> Sit(Member member, Profile profile)
        {
            var table = TableOf(member);
            var path = "saves/" + profile.ProfileId + ".json";
            var bytes = ProfileSerializer.Serialize(profile);
            CloudProtocol.Check(path, bytes);
            if (profile.Status == CharacterSheet.OnExpedition)
            {
                throw new ValidationException($"{profile.DisplayName} is out on an expedition; bring them back first.");
            }

            _store.Overwrite(member.User, path, bytes); // the server now has the character as it came to the table
            lock (table.Gate)
            {
                // Saves are each player's own, so two players can hold the same id (every early save folder began
                // with the same sample character); a table can only tell its characters apart by id.
                if (table.Characters.TryGetValue(profile.ProfileId, out var taken) && taken.Owner != member.User)
                {
                    throw new ValidationException($"{taken.Player}'s character has the same id as this one (both began as " +
                        "the sample character). Bring another character, or make a new one on CHARACTER.");
                }

                table.Characters[profile.ProfileId] = (member.User, member.Name, profile);
                if (table.Session.Tokens.Any(token => token.ProfileId == profile.ProfileId))
                {
                    return Everyone(table); // already seated: only the sheet is refreshed
                }

                if (table.Session.Closed)
                {
                    throw new ValidationException("This session is settled.");
                }

                var (x, y) = GmTable.FreeSquare(table.Session, left: true);
                var token = GmRules.FromProfile(profile, _gear, _rules, Guid.NewGuid().ToString("N"), x, y);
                return Commit(table, table.Session.With(tokens: table.Session.Tokens.Concat(new[] { token }),
                    log: table.Session.Log.Concat(new[] { $"{token.Name} joins the table ({member.Name})." })));
            }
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
            _store.Overwrite(table.GmUser, "sessions/" + table.Session.SessionId + ".json", GmSessionSerializer.Serialize(table.Session));

        private static Table TableOf(Member member) => member.Table ?? throw new ValidationException("Join a table first.");

        private static List<(Member, JObject)> Everyone(Table table) => table.Members.SelectMany(other => For(table, other)).ToList();

        private static IEnumerable<(Member, JObject)> For(Table table, Member member)
        {
            var gm = member.User == table.GmUser;
            var own = table.Own(member.User);
            var seats = table.Session.Tokens
                .Where(token => token.ProfileId != null && table.Characters.ContainsKey(token.ProfileId))
                .ToDictionary(token => token.TokenId, token => table.Characters[token.ProfileId].Player);
            var profiles = table.Characters.Values.Where(seat => gm || seat.Owner == member.User).Select(seat => seat.Profile);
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
                    await member.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
                }
            }
            catch (WebSocketException)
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
