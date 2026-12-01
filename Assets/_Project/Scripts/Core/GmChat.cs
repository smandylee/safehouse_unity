using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Safehouse.Core
{
    /// <summary>
    /// The session chat, CCFOLIA-style: a line is either something a character (or the GM) says, or a dice command
    /// the table rolls. Commands: "2D6+3", "1D9", "1D100&lt;=60", "SDPT+5", "MDPT", or a skill name with an optional
    /// modifier ("Rifle", "Detection+20") rolled on the speaker's sheet. A leading "S" makes it a secret GM roll.
    /// </summary>
    public static class GmChat
    {
        /// <summary>Log lines that start with this are the GM's secret rolls (hidden from players once networked).</summary>
        public const string SecretMark = "[GM] ";

        private static readonly Regex Table = new Regex(@"^(SDPT|MDPT)\s*([+-]\s*\d{1,2})?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SkillCheck = new Regex(@"^(.+?)\s*([+-]\s*\d{1,3})?$", RegexOptions.Compiled);

        public static GmSession Say(GmSession session, string speakerTokenId, string text, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random, bool mayHide = true)
        {
            var line = (text ?? "").Trim();
            if (line.Length == 0)
            {
                throw new ValidationException("Nothing to say.");
            }

            if (line.Length > 300)
            {
                throw new ValidationException("Keep a line under 300 characters.");
            }

            var speaker = speakerTokenId == null ? null : session.Token(speakerTokenId);
            var name = speaker?.Name ?? "GM";
            var secret = mayHide && line.Length > 1 && (line[0] == 'S' || line[0] == 's')
                && TryCommand(line.Substring(1).Trim(), speaker, sheets, rules, null) != null;
            var command = secret ? line.Substring(1).Trim() : line;
            var rolled = TryCommand(command, speaker, sheets, rules, random);
            if (rolled == null)
            {
                return session.Note($"{name}: {line}");
            }

            return session.Note((secret ? SecretMark : "") + rolled);
        }

        /// <summary>The log line for a command, or null if the text is not one. With no random, only checks the syntax.</summary>
        private static string TryCommand(string text, SessionToken speaker, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random)
        {
            var table = Table.Match(text);
            if (table.Success)
            {
                if (random == null)
                {
                    return "";
                }

                var modifier = table.Groups[2].Success ? int.Parse(table.Groups[2].Value.Replace(" ", ""), CultureInfo.InvariantCulture) : 0;
                var melee = table.Groups[1].Value.ToUpperInvariant() == "MDPT";
                return GmRules.RollPenaltyTable(melee ? "MDPT" : "SDPT", melee ? rules.MeleePenalty : rules.ShootingPenalty, modifier, random);
            }

            if (char.IsDigit(text.FirstOrDefault()))
            {
                try
                {
                    var line = GmRules.Roll(text, random ?? PythonRandom.Seed(0));
                    return random == null ? "" : line;
                }
                catch (ValidationException)
                {
                    return null;
                }
            }

            if (speaker == null)
            {
                return null;
            }

            var entry = Skill(text, speaker, sheets(speaker), rules, out var bonus);
            if (entry == null)
            {
                return null;
            }

            if (random == null)
            {
                return "";
            }

            return GmRules.Check(speaker, entry, bonus, random).Line;
        }

        /// <summary>The check a line names ("Rifle", "Detection+20") and its modifier, or null if it names none.</summary>
        public static PaletteEntry Skill(string text, SessionToken speaker, GundogSheet sheet, GundogFightNumbers rules, out int bonus)
        {
            var check = SkillCheck.Match((text ?? "").Trim());
            var wanted = check.Groups[1].Value.Trim();
            bonus = check.Groups[2].Success ? int.Parse(check.Groups[2].Value.Replace(" ", ""), CultureInfo.InvariantCulture) : 0;
            return GmRules.Palette(speaker, sheet, rules)
                .FirstOrDefault(item => string.Equals(item.Label, wanted, StringComparison.OrdinalIgnoreCase)
                    || (item.Label.StartsWith("ATTACK", StringComparison.Ordinal)
                        && string.Equals(wanted, "attack", StringComparison.OrdinalIgnoreCase)));
        }
    }
}
