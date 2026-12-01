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
    /// <summary>GM sessions as JSON (schema 2): board, terrain, tokens, round and log. Schema 1 files still load.</summary>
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
                .Select(pair => new JProperty(pair.Key, TerrainName(pair.Value)))),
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
                ["moving"] = token.Moving,
                ["arts_used"] = new JArray(token.ArtsUsed),
                ["actions_left"] = token.ActionsLeft,
                ["acted"] = token.Acted,
                ["moved"] = token.Moved,
                ["gm_modifier"] = token.GmModifier,
                ["limited"] = token.Limited,
                ["rounds"] = token.Rounds,
                ["reserve"] = token.Reserve,
                ["fired"] = token.Fired,
                ["aided"] = token.Aided,
                ["effects"] = new JArray(token.Effects.Select(effect => new JObject
                {
                    ["art"] = effect.ArtId, ["key"] = effect.Key, ["owner"] = effect.OwnerId, ["kind"] = effect.Kind,
                    ["amount"] = effect.Amount, ["skills"] = new JArray(effect.Skills), ["round"] = effect.Round,
                })),
                ["meds"] = new JArray(token.Meds.Select(med => new JObject
                {
                    ["item_id"] = med.ItemId, ["left"] = med.Left, ["used"] = med.Used, ["per_item"] = med.PerItem,
                    ["kit"] = med.Kit, ["stops"] = med.Stops,
                })),
                ["image"] = token.Image == null ? JValue.CreateNull() : new JValue(token.Image),
            })),
            ["round"] = session.Round,
            ["order"] = new JArray(session.Order),
            ["log"] = new JArray(session.Log),
            ["closed"] = session.Closed,
            ["notes"] = session.Notes,
            ["background"] = session.Background == null ? JValue.CreateNull() : new JValue(session.Background),
            ["trs"] = session.Trs == null ? (JToken)JValue.CreateNull() : new JObject
            {
                ["title"] = session.Trs.Title,
                ["limit"] = session.Trs.Limit,
                ["elapsed"] = session.Trs.Elapsed,
                ["ranges"] = new JArray(session.Trs.Ranges.Select(range => new JObject
                {
                    ["skill"] = range.Skill,
                    ["modifier"] = range.Modifier,
                    ["cells"] = range.Cells,
                })),
                ["runners"] = new JArray(session.Trs.Runners.Select(runner => new JObject
                {
                    ["token_id"] = runner.TokenId,
                    ["range"] = runner.Range,
                    ["cell"] = runner.Cell,
                    ["rolls"] = runner.Rolls,
                    ["stopped"] = runner.Stopped,
                    ["done"] = runner.Done,
                })),
            },
        };

        private static string TerrainName(CellTerrain terrain)
        {
            switch (terrain)
            {
                case CellTerrain.Wall: return "wall";
                case CellTerrain.Door: return "door";
                case CellTerrain.OpenDoor: return "open_door";
                case CellTerrain.Window: return "window";
                default: return "cover";
            }
        }

        private static CellTerrain TerrainOf(string name)
        {
            switch (name)
            {
                case "wall": return CellTerrain.Wall;
                case "door": return CellTerrain.Door;
                case "open_door": return CellTerrain.OpenDoor;
                case "window": return CellTerrain.Window;
                case "cover": return CellTerrain.Cover;
                default: throw new ValidationException($"Unknown terrain: {name}.");
            }
        }

        private static TrsTrack ReadTrs(JToken token)
        {
            if (!(token is JObject trs))
            {
                return null;
            }

            return new TrsTrack(trs.Value<string>("title"),
                ((JArray)trs["ranges"]).Select(range => new TrsRange(range.Value<string>("skill"),
                    range.Value<int>("modifier"), range.Value<int>("cells"))),
                trs.Value<int>("limit"), trs.Value<int>("elapsed"),
                ((JArray)trs["runners"]).Select(runner => new TrsRunner(runner.Value<string>("token_id"),
                    runner.Value<int>("range"), runner.Value<int>("cell"), runner.Value<int>("rolls"),
                    runner.Value<bool>("stopped"), runner.Value<bool>("done"))));
        }

        public static GmSession FromJson(JObject raw)
        {
            var version = raw.Value<int?>("schema_version");
            if (version == null || version < 1 || version > GmSession.SchemaVersion)
            {
                throw new ValidationException($"Session file must contain schema_version 1 to {GmSession.SchemaVersion}.");
            }

            var terrain = ((JObject)raw["terrain"]).Properties().ToDictionary(property => property.Name,
                property => TerrainOf(property.Value.Value<string>()));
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
                    token.Value<bool>("unconscious"), token.Value<bool>("dead"), token.Value<bool>("lethal_passed"),
                    token.Value<string>("moving"),
                    token["arts_used"] is JArray arts ? arts.Select(art => art.Value<string>()) : null,
                    token["image"] == null || token["image"].Type == JTokenType.Null ? null : token.Value<string>("image"),
                    token.Value<int?>("actions_left") ?? 1, token.Value<bool?>("acted") ?? false,
                    token.Value<int?>("moved") ?? 0, token.Value<int?>("gm_modifier") ?? 0,
                    token.Value<bool?>("limited") ?? false, token.Value<int?>("rounds") ?? 0,
                    token.Value<int?>("reserve") ?? 0, token.Value<int?>("fired") ?? 0, token.Value<bool?>("aided") ?? false,
                    (token["meds"] as JArray)?.OfType<JObject>().Select(med => new TokenMed(med.Value<string>("item_id"),
                        med.Value<int>("left"), med.Value<int>("used"), med.Value<int>("per_item"), med.Value<bool>("kit"),
                        med.Value<int>("stops"))),
                    (token["effects"] as JArray)?.OfType<JObject>().Select(effect => new TokenEffect(effect.Value<string>("art"),
                        effect.Value<string>("key"), effect.Value<string>("owner"), effect.Value<string>("kind"),
                        effect.Value<int>("amount"), ((JArray)effect["skills"]).Select(skill => skill.Value<string>()),
                        effect.Value<bool>("round"))));
            });
            return new GmSession(raw.Value<string>("session_id"), raw.Value<string>("title"), raw.Value<int>("width"),
                raw.Value<int>("height"), raw.Value<int>("scale"), terrain, tokens, raw.Value<int>("round"),
                ((JArray)raw["log"]).Select(line => line.Value<string>()), raw.Value<bool>("closed"),
                raw["background"] == null || raw["background"].Type == JTokenType.Null ? null : raw.Value<string>("background"),
                ReadTrs(raw["trs"]), raw.Value<string>("notes"),
                raw["order"] is JArray order ? order.Select(id => id.Value<string>()) : null);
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
