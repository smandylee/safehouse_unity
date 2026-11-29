using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// Turns combat.json (plus the Unity-only gundog_fight.json) into <see cref="CombatNumbers"/>. The files are
    /// hand-tuned; this only checks their shape.
    /// </summary>
    public static class CombatLoader
    {
        public static CombatNumbers Parse(JObject document, JObject rulebook = null)
        {
            var weapon = Ints(document["weapon"] as JObject, "weapon");
            var engagement = new Dictionary<string, IReadOnlyDictionary<string, int>>();
            var engagementRaw = (JObject)document["engagement"];
            foreach (var range in MapZones.EngagementRanges)
            {
                engagement[range] = Ints((JObject)engagementRaw[range], "engagement " + range);
            }

            var armor = Ints(document["armor"] as JObject, "armor");
            var encountersRaw = (JObject)document["encounters"];
            var encounters = new Dictionary<string, (int Low, int High)>();
            foreach (var zoneId in MapZones.Ids)
            {
                var span = (JArray)encountersRaw[zoneId];
                encounters[zoneId] = (span[0].Value<int>(), span[1].Value<int>());
            }

            var scav = Ints(document["scav"] as JObject, "scav");
            var swing = (JObject)document["swing"];
            var practical = Ints(document["practical_rate"] as JObject, "practical_rate");
            var hitLocation = new Dictionary<string, IReadOnlyDictionary<string, int>>();
            var hitRaw = (JObject)document["hit_location"];
            foreach (var range in MapZones.EngagementRanges)
            {
                hitLocation[range] = Ints((JObject)hitRaw[range], "hit_location " + range);
            }

            var injury = (JObject)document["injury"];
            var chances = new Dictionary<string, IReadOnlyDictionary<string, int>>
            {
                ["heavy_bleed_chance"] = Ints((JObject)injury["heavy_bleed_chance_percent"], "heavy bleed"),
                ["light_bleed_chance"] = Ints((JObject)injury["light_bleed_chance_percent"], "light bleed"),
                ["fracture_chance"] = Ints((JObject)injury["fracture_chance_percent"], "fracture"),
            };
            return new CombatNumbers(weapon, engagement, armor, encounters,
                encountersRaw.Value<int>("night_percent"), encountersRaw.Value<int>("boss_damage_percent"),
                encountersRaw.Value<int>("boss_chance_percent"), scav, document["scav"].Value<string>("name"),
                document["party"].Value<int>("extra_member_percent"), swing.Value<int>("low_percent"),
                swing.Value<int>("high_percent"), Ints(document["unarmed"] as JObject, "unarmed"),
                document["meds"].Value<int>("use_below_percent"), document["fire"].Value<int>("shots_land_percent"),
                document["incoming"].Value<int>("enemy_skill_percent"), practical,
                document["limits"].Value<int>("max_seconds"), hitLocation, chances,
                Ints((JObject)injury["untreated_bleed_damage"], "bleed damage"),
                injury.Value<int>("fracture_firepower_penalty_percent"),
                rulebook == null ? null : ParseRulebook(rulebook));
        }

        /// <summary>combat.json plus gundog_fight.json: the rulebook fight for anyone with a classed sheet.</summary>
        public static CombatNumbers Load() =>
            Parse(GameDataLoader.Load(GameDataFile.Combat), GameDataLoader.Load(GameDataFile.GundogFight));

        /// <summary>combat.json alone: every fight by the Python rules.</summary>
        public static CombatNumbers LoadPython() => Parse(GameDataLoader.Load(GameDataFile.Combat));

        public static GundogFightNumbers ParseRulebook(JObject document)
        {
            try
            {
                var weaponClasses = Child(document, "weapon_classes").Properties().ToDictionary(row => row.Name, row =>
                {
                    var fields = AsObject(row.Value, row.Name);
                    var range = Child(fields, "range").Properties().ToDictionary(
                        band => band.Name,
                        band => band.Value.Type == JTokenType.Null ? (int?)null : band.Value.Value<int>());
                    return new GundogWeaponClass(Text(fields, "skill"), Text(fields, "mode"), range);
                });
                var fireModes = Child(document, "fire_modes").Properties().ToDictionary(row => row.Name, row =>
                {
                    var fields = AsObject(row.Value, row.Name);
                    var shots = Rows(fields, "shots").Select(shot => shot.Value<int>()).ToList();
                    var bonus = Child(fields, "hit_bonus").Properties()
                        .ToDictionary(hits => int.Parse(hits.Name), hits => GundogDice.Parse(hits.Value.Value<string>()));
                    return new GundogFireMode(shots, bonus, fields.Value<int>("penalty_roll"));
                });
                var calibers = Child(document, "calibers").Properties().ToDictionary(row => row.Name, row =>
                {
                    var fields = AsObject(row.Value, row.Name);
                    return new GundogCartridge(fields.Value<int>("penetration"),
                        GundogDice.Parse(Text(fields, "non_penetrating")), GundogDice.Parse(Text(fields, "penetrating")));
                });
                var armor = Objects(document, "body_armor").Select(row => new GundogArmor(row.Value<int>("armor_value"),
                    row.Value<int>("protection"), row.Value<int>("shooting_penalty"), row.Value<int>("melee_penalty"))).ToList();
                var unarmed = Objects(document, "unarmed").Select(row => new GundogUnarmedTier(row.Value<int>("below_rate"),
                    GundogDice.Parse(Text(row, "non_penetrating")), GundogDice.Parse(Text(row, "penetrating")),
                    row.Value<int>("shock"))).ToList();
                var npcs = Child(document, "npc_levels").Properties().ToDictionary(row => int.Parse(row.Name), row =>
                {
                    var fields = AsObject(row.Value, row.Name);
                    return new GundogNpc(fields.Value<int>("skill"), fields.Value<int>("skill_level"),
                        fields.Value<int>("tactics"), fields.Value<int>("toughness"), fields.Value<int>("toughness_level"),
                        fields.Value<int>("medicine"), fields.Value<int>("medicine_level"));
                });
                var penalty = Child(document, "damage_penalty");
                return new GundogFightNumbers(document.Value<int>("round_seconds"), document.Value<int>("close_in_rounds"),
                    document.Value<int>("durability_per_100_health"), weaponClasses, fireModes,
                    GundogDice.Parse(Text(document, "critical_bonus")), calibers, armor, unarmed, npcs,
                    document.Value<int>("scav_level"), document.Value<int>("boss_level"), document.Value<int>("mob_level"),
                    Text(document, "boss_prefix"), document.Value<int>("unsheeted_level"),
                    MobWeapon(Child(document, "scav_weapon")),
                    Objects(document, "mob_weapons").Select(MobWeapon).ToList(),
                    penalty.Value<int>("non_penetrating_roll"),
                    PenaltyTable(Child(penalty, "shooting")), PenaltyTable(Child(penalty, "melee")));
            }
            catch (System.Exception error) when (error is ValidationException || error is System.FormatException
                || error is System.InvalidCastException || error is System.ArgumentException)
            {
                throw new GameDataException($"gundog_fight.json: {error.Message}", error);
            }
        }

        private static GundogMobWeapon MobWeapon(JObject row) =>
            new GundogMobWeapon(row.Value<int?>("min_damage") ?? 0, row.Value<int?>("min_penetration") ?? 0,
                Text(row, "weapon_class"), Text(row, "caliber"));

        private static Dictionary<int, GundogPenalty> PenaltyTable(JObject table) =>
            table.Properties().ToDictionary(row => int.Parse(row.Name), row =>
            {
                var fields = AsObject(row.Value, "penalty " + row.Name);
                return new GundogPenalty(GundogDice.Parse(fields.Value<string>("extra")),
                    fields.Value<int?>("light_wound") ?? 0, fields.Value<int?>("serious_wound") ?? 0,
                    GundogDice.Parse(fields.Value<string>("bleed")), fields.Value<int?>("daze") ?? 0,
                    fields.Value<bool?>("unstable") ?? false, fields.Value<int?>("shock") ?? 0,
                    fields.Value<bool?>("drop") ?? false);
            });

        private static JObject Child(JObject parent, string name) => AsObject(parent[name], name);

        private static JObject AsObject(JToken token, string label) =>
            token as JObject ?? throw new GameDataException($"gundog_fight.json: {label} must be an object.");

        private static JArray Rows(JObject parent, string name) =>
            parent[name] as JArray ?? throw new GameDataException($"gundog_fight.json: {name} must be an array.");

        private static IEnumerable<JObject> Objects(JObject parent, string name) =>
            Rows(parent, name).Select(row => AsObject(row, name + " row"));

        private static string Text(JObject fields, string name) =>
            fields[name]?.Type == JTokenType.String
                ? fields.Value<string>(name)
                : throw new GameDataException($"gundog_fight.json: {name} must be a string.");

        private static Dictionary<string, int> Ints(JObject raw, string label)
        {
            if (raw == null)
            {
                throw new GameDataException($"{label} must be an object.");
            }

            return raw.Properties().Where(property => property.Value.Type == JTokenType.Integer)
                .ToDictionary(property => property.Name, property => property.Value.Value<int>());
        }
    }
}
