using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// Steps an older save document up to the current schema, in memory. The C# side of Python migrations.py
    /// (versions 1-6, ported step for step) plus 6 to 7 (rig and backpack), 7 to 8 (personal room), 8 to 9
    /// (Gundog sheet), 9 to 10 (quest progress) and 10 to 11 (quest kill progress) - all Unity-only steps the Python side has no need of. Files
    /// are only rewritten by a later normal save, so the previous-save backup keeps the exact older bytes.
    /// </summary>
    public static class ProfileMigrations
    {
        // v0.1/v0.2 test-item ids -> imported game items. Each replacement fits inside the old footprint, so
        // converted stashes cannot overlap or cross the stash edge.
        public static readonly IReadOnlyDictionary<string, string> LegacyItemIds = new Dictionary<string, string>
        {
            ["cpu_fan"] = "cpu-fan",
            ["military_cable"] = "military-cable",
            ["circuit_board"] = "printed-circuit-board",
            ["broken_phone"] = "broken-gphone-smartphone",
            ["electric_drill"] = "electric-drill",
            ["pliers"] = "pliers",
            ["pipe_wrench"] = "pipe-grip-wrench",
            ["medical_kit"] = "grizzly-medical-kit",
            ["bandage"] = "army-bandage",
            ["antiseptic"] = "bottle-of-hydrogen-peroxide",
            ["canned_beans"] = "can-of-green-peas",
            ["water_bottle"] = "bottle-of-water-06l",
            ["ration_pack"] = "salty-dog-beef-sausage",
            ["car_battery"] = "car-battery",
            ["bolts"] = "bolts",
            ["fuel_can"] = "metal-fuel-tank",
            ["silver_watch"] = "roler-submariner-gold-wrist-watch",
            ["gold_chain"] = "golden-neck-chain",
            ["long_weapon_part"] = "ak-74-545x39-6l18-45-round-magazine",
            ["duct_tape"] = "duct-tape",
        };

        private static readonly IReadOnlyDictionary<int, Func<JObject, JObject>> Steps =
            new Dictionary<int, Func<JObject, JObject>>
            {
                [1] = V1ToV2, [2] = V2ToV3, [3] = V3ToV4, [4] = V4ToV5, [5] = V5ToV6, [6] = V6ToV7, [7] = V7ToV8,
                [8] = V8ToV9, [9] = V9ToV10, [10] = V10ToV11, [11] = V11ToV12, [12] = V12ToV13, [13] = V13ToV14,
            };

        /// <summary>
        /// Upgrades a copy of the document to schema 10. Anything this version cannot upgrade - not an object,
        /// a version it does not know, or a newer one - is returned unchanged, so reading it reports the
        /// problem instead of guessing.
        /// </summary>
        public static JToken Upgrade(JToken document)
        {
            if (!(document is JObject original))
            {
                return document;
            }

            var current = (JObject)original.DeepClone();
            while (true)
            {
                var version = current["schema_version"];
                if (version == null || version.Type != JTokenType.Integer)
                {
                    return current;
                }

                long number;
                try
                {
                    number = version.Value<long>();
                }
                catch (OverflowException)
                {
                    return current;
                }

                if (number >= Profile.SchemaVersion || number < 1 || !Steps.TryGetValue((int)number, out var step))
                {
                    return current;
                }

                current = step(current);
            }
        }

        private static JObject V1ToV2(JObject raw)
        {
            // v0.2 adds per-trader loyalty, standing and stock state.
            raw["schema_version"] = 2;
            raw["traders"] = new JArray();
            return raw;
        }

        private static JObject V2ToV3(JObject raw)
        {
            // Imported game data replaced the test items.
            if (raw["stash"] is JArray stash)
            {
                foreach (var item in stash.OfType<JObject>())
                {
                    if (item["item_id"] != null && item["item_id"].Type == JTokenType.String
                        && LegacyItemIds.TryGetValue(item.Value<string>("item_id"), out var renamed))
                    {
                        item["item_id"] = renamed;
                    }
                }
            }

            raw["schema_version"] = 3;
            return raw;
        }

        private static JObject V3ToV4(JObject raw)
        {
            // Profiles became characters of one account: everyone starts healthy, available and with nothing
            // equipped. Restock windows counted campaign days before and count real hours now, so earlier
            // purchase counts no longer apply.
            raw["schema_version"] = 4;
            raw["status"] = CharacterSheet.Active;
            raw["health"] = CharacterSheet.MaxHealth;
            raw["loadout"] = new JArray();
            if (raw["traders"] is JArray traders)
            {
                foreach (var state in traders.OfType<JObject>())
                {
                    state["purchases"] = new JArray();
                }
            }

            return raw;
        }

        private static JObject V4ToV5(JObject raw)
        {
            // Health becomes a per-body-part breakdown. An existing flat total is spread across the parts by
            // each part's own share of the maximum; where a character was hurt cannot be recovered, only how much.
            var health = raw["health"];
            var total = health != null && health.Type == JTokenType.Integer
                ? (int)Math.Max(0, Math.Min(CharacterSheet.MaxHealth, health.Value<long>()))
                : CharacterSheet.MaxHealth;

            var bodyParts = new JObject();
            var assigned = 0;
            var parts = CharacterSheet.BodyPartMaxHealth;
            for (var i = 0; i < parts.Count - 1; i++)
            {
                // Math.Round is round-half-to-even, as Python's round() is.
                var share = (int)Math.Max(0, Math.Min(parts[i].Value,
                    Math.Round((double)total * parts[i].Value / CharacterSheet.MaxHealth)));
                bodyParts[parts[i].Key] = share;
                assigned += share;
            }

            var last = parts[parts.Count - 1];
            bodyParts[last.Key] = Math.Max(0, Math.Min(last.Value, total - assigned));

            raw["schema_version"] = 5;
            raw["body_parts"] = bodyParts;
            raw["conditions"] = new JObject();
            raw.Remove("health");
            return raw;
        }

        private static JObject V5ToV6(JObject raw)
        {
            // Character-sheet flavour: blank bio fields and base ability scores, nothing spent yet.
            raw["schema_version"] = 6;
            raw["bio"] = new JObject(CharacterSheet.BioFields.Select(field => new JProperty(field, "")));
            raw["abilities"] = new JObject(CharacterSheet.Abilities.Select(name =>
                new JProperty(name, CharacterSheet.AbilityBase)));
            return raw;
        }

        private static JObject V6ToV7(JObject raw)
        {
            // The rig and backpack become real grids. The old save had none, so they start empty.
            raw["schema_version"] = 7;
            raw["carried"] = new JObject
            {
                ["rig"] = EmptyGrid(Profile.DefaultRigWidth, Profile.DefaultRigHeight),
                ["backpack"] = EmptyGrid(Profile.DefaultBackpackWidth, Profile.DefaultBackpackHeight),
            };
            return raw;
        }

        private static JObject V7ToV8(JObject raw)
        {
            // Every character gets a personal room, starting at level 1.
            raw["schema_version"] = 8;
            raw["personal_room"] = new JObject
            {
                ["level"] = PersonalRoom.DefaultLevel,
            };
            return raw;
        }

        private static JObject V8ToV9(JObject raw)
        {
            // A blank Gundog sheet. Expeditions do not read it.
            // The schema-9 ability ids, frozen here: V11ToV12 renames two of them.
            raw["schema_version"] = 9;
            raw["gundog"] = new JObject
            {
                ["abilities"] = new JObject(new[] { "muscle", "finesse", "agility", "sense", "perception", "charm",
                    "build", "humanity" }.Select(id => new JProperty(id, Gundog.AbilityDefault))),
                ["main_class"] = "",
                ["sub_class"] = "",
                ["arts"] = new JArray(),
                ["career"] = new JArray(Enumerable.Repeat("", Gundog.CareerLines)),
                ["reward_points"] = 0,
                ["movement"] = 0,
                ["durability"] = 0,
                ["rank"] = "",
                ["language"] = "",
                ["occupation"] = "",
                ["era"] = "",
            };
            return raw;
        }

        private static JObject V9ToV10(JObject raw)
        {
            // Quest progress starts blank: nothing completed, nowhere extracted from yet.
            raw["schema_version"] = 10;
            raw["quests"] = new JObject
            {
                ["completed_quest_ids"] = new JArray(),
                ["extracted_map_ids"] = new JArray(),
            };
            return raw;
        }

        private static JObject V10ToV11(JObject raw)
        {
            // Kill objectives arrive with schema 11: no kills counted toward any quest yet.
            raw["schema_version"] = 11;
            ((JObject)raw["quests"])["kill_progress"] = new JObject();
            return raw;
        }

        private static JObject V11ToV12(JObject raw)
        {
            // The Gundog sheet follows the rulebook: 지각 was really 지력 (intellect) and 인간 was 외견 (looks);
            // 체격 must sit inside 근력's band; durability and movement are now derived; skills get levels; and
            // arts become {art, choice} picks, at most 3 from the main class and 2 from the sub class.
            raw["schema_version"] = 12;
            var sheet = (JObject)raw["gundog"];
            var abilities = (JObject)sheet["abilities"];
            Rename(abilities, "perception", Gundog.Intellect);
            Rename(abilities, "humanity", Gundog.Looks);
            var band = Gundog.BuildRange(abilities[Gundog.Strength].Value<int>());
            abilities[Gundog.Build] = Math.Max(band.Min, Math.Min(band.Max, abilities[Gundog.Build].Value<int>()));
            sheet.Remove("movement");
            sheet.Remove("durability");
            sheet["skill_levels"] = new JObject();

            var main = sheet["main_class"]?.Value<string>() ?? "";
            var sub = sheet["sub_class"]?.Value<string>() ?? "";
            var kept = new JArray();
            int fromMain = 0, fromSub = 0;
            foreach (var entry in (JArray)sheet["arts"])
            {
                var art = Gundog.FindArt(entry.Value<string>());
                if (art == null || kept.Count >= Gundog.CreationArts)
                {
                    continue;
                }

                if (art.ClassId == main && (main == sub || fromMain < Gundog.CreationMainArts))
                {
                    fromMain++;
                }
                else if (art.ClassId == sub && main != sub && fromSub < Gundog.CreationSubArts)
                {
                    fromSub++;
                }
                else
                {
                    continue;
                }

                kept.Add(new JObject { ["art"] = art.ArtId, ["choice"] = "" });
            }

            sheet["arts"] = kept;
            return raw;
        }

        private static JObject V12ToV13(JObject raw)
        {
            // Rulebook growth and acquisition: the sheet keeps unspent XP and how many arts were learned with
            // it, and each trader state records the 〈조달〉 checks made on its offers.
            raw["schema_version"] = 13;
            var sheet = (JObject)raw["gundog"];
            sheet["experience"] = 0;
            sheet["extra_arts"] = 0;
            foreach (var state in ((JArray)raw["traders"]).OfType<JObject>())
            {
                state["acquisitions"] = new JArray();
            }

            return raw;
        }

        private static JObject V13ToV14(JObject raw)
        {
            // Supplies run out: what is gone from the magazine and the medicine in use.
            raw["schema_version"] = 14;
            raw["opened"] = new JObject();
            return raw;
        }

        private static void Rename(JObject target, string from, string to)
        {
            var value = target[from];
            target.Remove(from);
            target[to] = value ?? Gundog.AbilityDefault;
        }

        private static JObject EmptyGrid(int width, int height) => new JObject
        {
            ["width"] = width,
            ["height"] = height,
            ["items"] = new JArray(),
        };
    }
}
