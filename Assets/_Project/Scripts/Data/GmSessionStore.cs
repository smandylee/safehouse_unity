using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>GM sessions as JSON (schema 1): board, terrain, tokens, round and log.</summary>
    public static class GmSessionSerializer
    {
        public static JObject ToJson(GmSession session) => new JObject
        {
            ["schema_version"] = GmSession.SchemaVersion,
            ["session_id"] = session.SessionId,
            ["title"] = session.Title,
            ["width"] = session.Width,
            ["height"] = session.Height,
            ["scale"] = session.Scale,
            ["terrain"] = new JObject(session.Terrain.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new JProperty(pair.Key, pair.Value == CellTerrain.Wall ? "wall" : "cover"))),
            ["tokens"] = new JArray(session.Tokens.Select(token => new JObject
            {
                ["token_id"] = token.TokenId,
                ["name"] = token.Name,
                ["side"] = token.Side,
                ["profile_id"] = token.ProfileId == null ? JValue.CreateNull() : new JValue(token.ProfileId),
                ["npc_level"] = token.NpcLevel,
                ["weapon_class"] = token.WeaponClass == null ? JValue.CreateNull() : new JValue(token.WeaponClass),
                ["caliber"] = token.Caliber == null ? JValue.CreateNull() : new JValue(token.Caliber),
                ["armor_class"] = token.ArmorClass,
                ["x"] = token.X,
                ["y"] = token.Y,
                ["durability"] = token.Durability,
                ["max_durability"] = token.MaxDurability,
                ["light_wound"] = token.LightWound,
                ["serious_wound"] = token.SeriousWound,
                ["shock"] = token.Shock,
                ["bleeds"] = new JArray(token.Bleeds),
                ["dazed"] = token.Dazed,
                ["unconscious"] = token.Unconscious,
                ["dead"] = token.Dead,
                ["lethal_passed"] = token.LethalPassed,
            })),
            ["round"] = session.Round,
            ["log"] = new JArray(session.Log),
            ["closed"] = session.Closed,
        };

        public static GmSession FromJson(JObject raw)
        {
            if (raw.Value<int?>("schema_version") != GmSession.SchemaVersion)
            {
                throw new ValidationException($"Session file must contain schema_version {GmSession.SchemaVersion}.");
            }

            var terrain = ((JObject)raw["terrain"]).Properties().ToDictionary(property => property.Name,
                property => property.Value.Value<string>() == "wall" ? CellTerrain.Wall : CellTerrain.Cover);
            var tokens = ((JArray)raw["tokens"]).Select(entry =>
            {
                var token = (JObject)entry;
                return new SessionToken(token.Value<string>("token_id"), token.Value<string>("name"),
                    token.Value<string>("side"), token.Value<string>("profile_id"), token.Value<int>("npc_level"),
                    token.Value<string>("weapon_class"), token.Value<string>("caliber"), token.Value<int>("armor_class"),
                    token.Value<int>("x"), token.Value<int>("y"), token.Value<int>("durability"),
                    token.Value<int>("max_durability"), token.Value<int>("light_wound"),
                    token.Value<int>("serious_wound"), token.Value<int>("shock"),
                    ((JArray)token["bleeds"]).Select(dice => dice.Value<string>()), token.Value<bool>("dazed"),
                    token.Value<bool>("unconscious"), token.Value<bool>("dead"), token.Value<bool>("lethal_passed"));
            });
            return new GmSession(raw.Value<string>("session_id"), raw.Value<string>("title"), raw.Value<int>("width"),
                raw.Value<int>("height"), raw.Value<int>("scale"), terrain, tokens, raw.Value<int>("round"),
                ((JArray)raw["log"]).Select(line => line.Value<string>()), raw.Value<bool>("closed"));
        }

        public static byte[] Serialize(GmSession session) =>
            new UTF8Encoding(false).GetBytes(ToJson(session).ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n");
    }

    /// <summary>One file per GM session, under sessions/ in the data folder.</summary>
    public sealed class GmSessionRepository
    {
        private static readonly Regex IdPattern = new Regex("^[0-9a-f]{32}$", RegexOptions.Compiled);
        private readonly string _folder;

        public GmSessionRepository(string dataFolder)
        {
            _folder = Path.Combine(dataFolder, "sessions");
        }

        public string PathFor(string sessionId)
        {
            if (sessionId == null || !IdPattern.IsMatch(sessionId))
            {
                throw new StorageException($"Invalid session id: '{sessionId}'.");
            }

            return Path.Combine(_folder, sessionId + ".json");
        }

        /// <summary>Every saved session, newest file first.</summary>
        public IReadOnlyList<GmSession> List(ICollection<string> problems = null)
        {
            if (!Directory.Exists(_folder))
            {
                return new GmSession[0];
            }

            var sessions = new List<GmSession>();
            foreach (var path in Directory.GetFiles(_folder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!IdPattern.IsMatch(id))
                {
                    continue;
                }

                try
                {
                    sessions.Add(Load(id));
                }
                catch (StorageException error)
                {
                    problems?.Add(error.Message);
                }
            }

            return sessions;
        }

        public GmSession Load(string sessionId)
        {
            var path = PathFor(sessionId);
            try
            {
                return GmSessionSerializer.FromJson(JObject.Parse(File.ReadAllText(path)));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                                          || error is JsonException || error is ValidationException
                                          || error is InvalidCastException || error is NullReferenceException)
            {
                throw new StorageException($"Cannot load session {Path.GetFileName(path)}: {error.Message}", error);
            }
        }

        public void Save(GmSession session)
        {
            GmSessionSerializer.FromJson(GmSessionSerializer.ToJson(session));
            Directory.CreateDirectory(_folder);
            try
            {
                AtomicFile.Write(PathFor(session.SessionId), GmSessionSerializer.Serialize(session));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new StorageException($"Could not save the session: {error.Message}", error);
            }
        }
    }
}
