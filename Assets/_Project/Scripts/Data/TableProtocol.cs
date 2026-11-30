using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// The online table's messages, one JSON object per WebSocket message, shared by the game and the server.
    ///
    /// Game → server:
    ///   { type: "open", session }            the GM puts a session on the table (answers with its join code)
    ///   { type: "join", code }               take a seat at a table
    ///   { type: "sit", profile }             bring one of your characters (the save as it is now)
    ///   { type: "set", base, session }       the GM's change; refused if base is not the current version
    ///   { type: "act", command }             a player's action with their own token, rolled by the server
    ///   { type: "leave" }
    /// Server → game:
    ///   { type: "state", code, version, role, gm, session, own: [tokenId], seats: { tokenId: player },
    ///     profiles: { profileId: profile } }  (players get no secret rolls or notes, and only their own profiles)
    ///   { type: "error", message }
    /// </summary>
    public static class TableProtocol
    {
        public const string Gm = "gm";
        public const string Player = "player";

        /// <summary>Generous for a session plus a few characters with full stashes.</summary>
        public const int MaxMessageBytes = 8 * 1024 * 1024;

        public static JObject Open(GmSession session) => new JObject { ["type"] = "open", ["session"] = GmSessionSerializer.ToJson(session) };

        public static JObject Join(string code) => new JObject { ["type"] = "join", ["code"] = code };

        public static JObject Sit(Profile profile) => new JObject { ["type"] = "sit", ["profile"] = ProfileSerializer.ToJson(profile) };

        public static JObject Set(long version, GmSession session) =>
            new JObject { ["type"] = "set", ["base"] = version, ["session"] = GmSessionSerializer.ToJson(session) };

        public static JObject Leave() => new JObject { ["type"] = "leave" };

        public static JObject Error(string message) => new JObject { ["type"] = "error", ["message"] = message };

        public static JObject Act(TableCommand command) => new JObject
        {
            ["type"] = "act",
            ["command"] = new JObject
            {
                ["kind"] = command.Kind,
                ["token"] = command.TokenId,
                ["text"] = command.Text,
                ["x"] = command.X,
                ["y"] = command.Y,
                ["label"] = command.Label,
                ["modifier"] = command.Modifier,
                ["target"] = command.TargetId,
                ["art"] = command.ArtKey,
            },
        };

        public static TableCommand Command(JToken raw)
        {
            if (!(raw is JObject command))
            {
                throw new ValidationException("An action needs a command.");
            }

            string Text(string key) => command[key]?.Type == JTokenType.String ? command.Value<string>(key) : null;
            int Number(string key) => command[key]?.Type == JTokenType.Integer ? command.Value<int>(key) : 0;
            return new TableCommand(Text("kind"), Text("token"), Text("text"), Number("x"), Number("y"), Text("label"),
                Number("modifier"), Text("target"), Text("art"));
        }

        /// <summary>One client's view of the table: the GM's is whole, a player's has no secrets.</summary>
        public static JObject State(string code, long version, bool gm, string gmName, GmSession session,
            IEnumerable<string> own, IReadOnlyDictionary<string, string> seats, IEnumerable<Profile> profiles) => new JObject
        {
            ["type"] = "state",
            ["code"] = code,
            ["version"] = version,
            ["role"] = gm ? Gm : Player,
            ["gm"] = gmName,
            ["session"] = GmSessionSerializer.ToJson(gm ? session : GmTable.ForPlayers(session)),
            ["own"] = new JArray(own.ToArray()),
            ["seats"] = new JObject(seats.Select(pair => new JProperty(pair.Key, pair.Value))),
            ["profiles"] = new JObject(profiles.Select(profile => new JProperty(profile.ProfileId, ProfileSerializer.ToJson(profile)))),
        };

        /// <summary>A received "state", read back into typed pieces.</summary>
        public sealed class TableView
        {
            public string Code;
            public long Version;
            public bool IsGm;
            public string GmName;
            public GmSession Session;
            public HashSet<string> Own;
            public Dictionary<string, string> Seats;
            public Dictionary<string, Profile> Profiles;
        }

        public static TableView ReadState(JObject state) => new TableView
        {
            Code = state.Value<string>("code"),
            Version = state.Value<long>("version"),
            IsGm = state.Value<string>("role") == Gm,
            GmName = state.Value<string>("gm"),
            Session = GmSessionSerializer.FromJson((JObject)state["session"]),
            Own = new HashSet<string>((state["own"] as JArray ?? new JArray()).Select(token => token.Value<string>())),
            Seats = (state["seats"] as JObject ?? new JObject()).Properties().ToDictionary(seat => seat.Name, seat => seat.Value.Value<string>()),
            Profiles = (state["profiles"] as JObject ?? new JObject()).Properties()
                .ToDictionary(entry => entry.Name, entry => ProfileSerializer.FromJson(ProfileMigrations.Upgrade(entry.Value))),
        };
    }
}
