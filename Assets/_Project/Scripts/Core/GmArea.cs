using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>The conditions an area-map detection is rolled under (rulebook p129-130).</summary>
    public sealed class AreaConditions
    {
        public AreaConditions(bool urban, int light, int ground, int alert)
        {
            Urban = urban;
            Light = Validate.Integer(light, "Light", 0, 3);
            Ground = Validate.Integer(ground, "Ground", -1, 1);
            Alert = Validate.Integer(alert, "Alert", -1, 1);
        }

        /// <summary>Stealth on Urban Ops (true) or Field Ops (false).</summary>
        public bool Urban { get; }

        /// <summary>0 day, 1 dusk or fog (Detection −10), 2 moonlight (−20), 3 darkness (−30).</summary>
        public int Light { get; }

        /// <summary>−1 open ground (stealth −20, detection one band farther), 0 normal, 1 dense (stealth +20, one band closer).</summary>
        public int Ground { get; }

        /// <summary>The enemy: −1 unaware (−20 to both), 0 alert, 1 high alert (+20 Detection).</summary>
        public int Alert { get; }

        public static readonly string[] LightNames = { "DAY", "DUSK/FOG", "MOONLIGHT", "DARK" };
        public static readonly string[] GroundNames = { "OPEN", "NORMAL", "DENSE" };
        public static readonly string[] AlertNames = { "UNAWARE", "ALERT", "HIGH ALERT" };
    }

    /// <summary>
    /// Area-map detection: each side's team check on Detection and on stealth (Urban or Field Ops), team
    /// achievement = the sum of successes' achievements ÷ head count, and each side spots the other when its
    /// Detection reaches the other's stealth, at a distance set by the difference.
    /// </summary>
    public static class AreaRules
    {
        private static readonly string[] Bands = { "point_blank", "close", "medium", "long" };
        private static readonly int[] BandMetres = { 3, 15, 35, 125 };

        /// <summary>Distance band index (0 point blank … 3 long) for an achievement difference, shifted by the ground.</summary>
        public static int DetectionBand(int difference, int ground)
        {
            var band = difference <= 1 ? 0 : difference <= 3 ? 1 : difference <= 6 ? 2 : 3;
            return Math.Max(0, Math.Min(3, band - ground));
        }

        public static GmSession Detect(GmSession session, AreaConditions conditions, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random)
        {
            var party = session.Tokens.Where(token => token.Side == SessionToken.Party && !token.Out).ToList();
            var enemy = session.Tokens.Where(token => token.Side == SessionToken.Enemy && !token.Out).ToList();
            if (party.Count == 0 || enemy.Count == 0)
            {
                throw new ValidationException("Detection needs someone on each side.");
            }

            var stealth = conditions.Urban ? "urban_ops" : "field_ops";
            var lightMinus = conditions.Light * 10;
            var groundBonus = conditions.Ground * 20;
            var lines = new List<string>
            {
                $"— Detection: {AreaConditions.LightNames[conditions.Light]}, {AreaConditions.GroundNames[conditions.Ground + 1]} ground, " +
                $"enemy {AreaConditions.AlertNames[conditions.Alert + 1]} —",
            };

            var ours = Team(ref session, party, "Party", stealth, -lightMinus, groundBonus, sheets, rules, random, lines);
            var alertAll = conditions.Alert < 0 ? -20 : 0;
            var alertSense = conditions.Alert > 0 ? 20 : 0;
            var theirs = Team(ref session, enemy, "Enemy", stealth, -lightMinus + alertAll + alertSense, groundBonus + alertAll, sheets, rules,
                random, lines);

            var partySees = ours.Sense >= theirs.Stealth ? DetectionBand(ours.Sense - theirs.Stealth, conditions.Ground) : -1;
            var enemySees = theirs.Sense >= ours.Stealth ? DetectionBand(theirs.Sense - ours.Stealth, conditions.Ground) : -1;
            lines.Add(partySees < 0 ? "The party does not spot them." : $"The party spots them at {Distance(partySees)}.");
            lines.Add(enemySees < 0 ? "They do not spot the party." : $"They spot the party at {Distance(enemySees)}.");
            if (partySees >= 0 && partySees == enemySees)
            {
                lines.Add(partySees == 0 ? "Both at point blank: a mutual ambush, combat now." : "Same distance: combat starts now.");
            }
            else if (partySees > enemySees)
            {
                lines.Add("The party saw them first: ambush, approach, withdraw or avoid.");
            }
            else if (enemySees > partySees)
            {
                lines.Add("They saw the party first: the GM chooses their move.");
            }

            return session.Note(lines.ToArray());
        }

        private static string Distance(int band) => $"{GmRules.BandName(Bands[band]).ToLowerInvariant()} ({BandMetres[band]} m)";

        private static (int Sense, int Stealth) Team(ref GmSession session, IReadOnlyList<SessionToken> members, string side, string stealth,
            int senseMod, int stealthMod, Func<SessionToken, GundogSheet> sheets, GundogFightNumbers rules,
            PythonRandom random, List<string> lines)
        {
            int sense = 0, hide = 0;
            foreach (var member in members)
            {
                var sheet = sheets(member);
                var (senseRate, senseLevel) = Rate(member, sheet, "detect", rules);
                var (hideRate, hideLevel) = Rate(member, sheet, stealth, rules);
                DualRoll seeing, hiding;
                (session, seeing) = GmArts.Roll(session, member.TokenId, "detect", senseRate + senseMod - member.ConditionMinus,
                    senseLevel, random, lines);
                session = GmArts.Done(session, member.TokenId, "detect");
                (session, hiding) = GmArts.Roll(session, member.TokenId, stealth, hideRate + stealthMod - member.ConditionMinus,
                    hideLevel, random, lines);
                session = GmArts.Done(session, member.TokenId, stealth);
                sense += seeing.Success ? seeing.Achievement : 0;
                hide += hiding.Success ? hiding.Achievement : 0;
                lines.Add($"  {member.Name}: Detection {(seeing.Success ? seeing.Achievement.ToString() : "fail")}, " +
                    $"{Gundog.FindSkill(stealth).Name} {(hiding.Success ? hiding.Achievement.ToString() : "fail")}");
            }

            var team = (sense / members.Count, hide / members.Count);
            lines.Add($"  {side} team: Detection {team.Item1}, stealth {team.Item2}.");
            return team;
        }

        private static (int Rate, int Level) Rate(SessionToken token, GundogSheet sheet, string skill, GundogFightNumbers rules)
        {
            if (sheet != null && sheet.HasClass)
            {
                return (sheet.SkillValue(skill), sheet.SkillLevels[skill]);
            }

            var level = token.NpcLevel > 0 ? token.NpcLevel : rules.UnsheetedLevel;
            var npc = rules.NpcLevels.OrderBy(pair => Math.Abs(pair.Key - level)).First().Value;
            return (npc.Skill - 10, Math.Max(0, npc.SkillLevel - 1));
        }
    }
}
