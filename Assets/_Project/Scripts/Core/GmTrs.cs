using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>One range of a TRS track: the skill it is rolled on, its modifier, and how many squares it has.</summary>
    public sealed class TrsRange
    {
        public TrsRange(string skill, int modifier, int cells)
        {
            if (Gundog.FindSkill(skill ?? "") == null)
            {
                throw new ValidationException("A TRS range needs a skill.");
            }

            Skill = skill;
            Modifier = Validate.Integer(modifier, "Range modifier", -100, 100);
            Cells = Validate.Integer(cells, "Range squares", 2, 8);
        }

        public string Skill { get; }
        public int Modifier { get; }
        public int Cells { get; }
    }

    /// <summary>Where one token stands on the track, and how it has fared in the current limit.</summary>
    public sealed class TrsRunner
    {
        public TrsRunner(string tokenId, int range, int cell, int rolls, bool stopped, bool done)
        {
            TokenId = tokenId;
            Range = range;
            Cell = cell;
            Rolls = rolls;
            Stopped = stopped;
            Done = done;
        }

        public string TokenId { get; }

        /// <summary>0 is Range-5, the first; the last is Range-1.</summary>
        public int Range { get; }

        public int Cell { get; }

        /// <summary>Checks made in this limit (each extra one is −10%).</summary>
        public int Rolls { get; }

        /// <summary>Failed (or fumbled) in this limit: no more rolls until the next.</summary>
        public bool Stopped { get; }

        /// <summary>Cleared Range-1.</summary>
        public bool Done { get; }
    }

    /// <summary>
    /// A Target Range System track (rulebook p114-121): up to five ranges from Range-5 to Range-1, a limit track,
    /// and the party moving along it by their checks.
    /// </summary>
    public sealed class TrsTrack
    {
        public TrsTrack(string title, IEnumerable<TrsRange> ranges, int limit, int elapsed, IEnumerable<TrsRunner> runners)
        {
            Title = Validate.Text(title, "TRS title", 60);
            Ranges = (ranges ?? Enumerable.Empty<TrsRange>()).ToList();
            if (Ranges.Count < 1 || Ranges.Count > 5)
            {
                throw new ValidationException("A TRS has 1 to 5 ranges.");
            }

            Limit = Validate.Integer(limit, "Limit", 1, 10);
            Elapsed = Validate.Integer(elapsed, "Elapsed limit", 0, 10);
            Runners = (runners ?? Enumerable.Empty<TrsRunner>()).ToList();
        }

        public string Title { get; }
        public IReadOnlyList<TrsRange> Ranges { get; }
        public int Limit { get; }
        public int Elapsed { get; }
        public IReadOnlyList<TrsRunner> Runners { get; }

        public bool TimeUp => Elapsed >= Limit;

        public TrsTrack With(int? elapsed = null, IEnumerable<TrsRunner> runners = null) =>
            new TrsTrack(Title, Ranges, Limit, elapsed ?? Elapsed, runners ?? Runners);
    }

    /// <summary>Running a TRS on the GM table.</summary>
    public static class TrsRules
    {
        /// <summary>Squares a success moves: achievement ≤5 → 1, 6-11 → 2, 12-17 → 3, 18+ → 4.</summary>
        public static int Steps(int achievement) => achievement <= 5 ? 1 : achievement <= 11 ? 2 : achievement <= 17 ? 3 : 4;

        public static string RangeName(TrsTrack track, int index) => $"Range-{track.Ranges.Count - index}";

        /// <summary>Starts a track with every party token that can act at the start of the first range.</summary>
        public static GmSession Start(GmSession session, string title, IEnumerable<TrsRange> ranges, int limit)
        {
            var runners = session.Tokens.Where(token => token.Side == SessionToken.Party && !token.Out)
                .Select(token => new TrsRunner(token.TokenId, 0, 0, 0, false, false)).ToList();
            if (runners.Count == 0)
            {
                throw new ValidationException("Nobody on the party's side can run the track.");
            }

            var track = new TrsTrack(title, ranges, limit, 0, runners);
            var outline = string.Join(", ", track.Ranges.Select((range, index) =>
                $"{RangeName(track, index)} {Gundog.FindSkill(range.Skill).Name} {range.Modifier:+0;-0;±0} ({range.Cells})"));
            return session.With(trs: track, log: session.Log.Concat(new[]
            {
                $"— TRS \"{track.Title}\": limit {limit}. {outline} —",
            }));
        }

        /// <summary>One check on the token's current range, moved along the track by the result.</summary>
        public static GmSession Roll(GmSession session, string tokenId, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random)
        {
            var track = session.Trs ?? throw new ValidationException("No TRS is running.");
            var runner = track.Runners.FirstOrDefault(entry => entry.TokenId == tokenId)
                ?? throw new ValidationException("That token is not on the track.");
            var token = session.Token(tokenId);
            if (track.TimeUp)
            {
                throw new ValidationException("The limit has run out.");
            }

            if (runner.Done || runner.Stopped || token.Out)
            {
                throw new ValidationException($"{token.Name} cannot roll again in this limit.");
            }

            var range = track.Ranges[runner.Range];
            var (rate, level) = SkillRate(token, sheets(token), range.Skill, rules);
            rate += range.Modifier - 10 * runner.Rolls - token.ConditionMinus;
            var lines = new List<string>();
            var bonus = GmArts.Bonus(token, range.Skill);
            DualRoll roll;
            (session, roll) = GmArts.Roll(session, tokenId, range.Skill, rate, level, random, lines);
            session = GmArts.Done(session, tokenId, range.Skill);
            rate += bonus;
            var skillName = Gundog.FindSkill(range.Skill).Name;
            lines.Add(
                GmRules.Describe(token.Name, $"{RangeName(track, runner.Range)} {skillName}" +
                    (runner.Rolls > 0 ? $" (roll {runner.Rolls + 1}, −{10 * runner.Rolls})" : ""), rate, roll));

            int rangeIndex = runner.Range, cell = runner.Cell;
            bool stopped = false, done = false;
            if (roll.Fumble)
            {
                cell = 0;
                stopped = true;
                lines.Add($"  Fumble: back to the start of {RangeName(track, rangeIndex)}, out for this limit.");
            }
            else if (!roll.Success)
            {
                stopped = true;
                lines.Add($"  Failure: stops for this limit (the GM applies {RangeName(track, rangeIndex)}'s penalty).");
            }
            else if (roll.Critical)
            {
                if (rangeIndex == track.Ranges.Count - 1)
                {
                    done = true;
                }
                else
                {
                    rangeIndex++;
                    cell = Math.Min(cell, track.Ranges[rangeIndex].Cells - 1);
                }

                lines.Add(done ? "  Critical: clears the last range." : $"  Critical: drops into {RangeName(track, rangeIndex)} at the same place.");
            }
            else
            {
                cell += Steps(roll.Achievement);
                if (cell >= range.Cells)
                {
                    if (rangeIndex == track.Ranges.Count - 1)
                    {
                        done = true;
                    }
                    else
                    {
                        rangeIndex++;
                        cell = 0;
                    }

                    lines.Add(done ? "  Clears the last range." : $"  Clears the range: on to {RangeName(track, rangeIndex)}.");
                }
                else
                {
                    lines.Add($"  Advances {Steps(roll.Achievement)} square(s).");
                }
            }

            if (done)
            {
                lines.Add($"  {token.Name} makes it.");
            }

            var moved = new TrsRunner(tokenId, rangeIndex, cell, runner.Rolls + 1, stopped, done);
            var runners = track.Runners.Select(entry => entry.TokenId == tokenId ? moved : entry);
            return session.With(trs: track.With(runners: runners), log: session.Log.Concat(lines));
        }

        /// <summary>The next limit: rolls and stops reset; when the limit track runs out, it is said so.</summary>
        public static GmSession NextLimit(GmSession session)
        {
            var track = session.Trs ?? throw new ValidationException("No TRS is running.");
            if (track.TimeUp)
            {
                throw new ValidationException("The limit has already run out.");
            }

            var elapsed = track.Elapsed + 1;
            var runners = track.Runners.Select(entry => new TrsRunner(entry.TokenId, entry.Range, entry.Cell, 0, false, entry.Done));
            var line = elapsed >= track.Limit
                ? $"Limit {elapsed}/{track.Limit}: time is up. " +
                  (track.Runners.All(entry => entry.Done) ? "Everyone made it." : "Whoever has not cleared Range-1 failed.")
                : $"Limit {elapsed}/{track.Limit}.";
            return session.With(trs: track.With(elapsed: elapsed, runners: runners), log: session.Log.Concat(new[] { line }));
        }

        public static GmSession End(GmSession session) =>
            session.Trs == null
                ? session
                : session.With(clearTrs: true, log: session.Log.Concat(new[] { $"— TRS \"{session.Trs.Title}\" ends —" }));

        private static (int Rate, int Level) SkillRate(SessionToken token, GundogSheet sheet, string skill, GundogFightNumbers rules)
        {
            if (sheet != null && sheet.HasClass)
            {
                return (sheet.SkillValue(skill), sheet.SkillLevels[skill]);
            }

            var level = token.NpcLevel > 0 ? token.NpcLevel : rules.UnsheetedLevel;
            var npc = rules.NpcLevels.OrderBy(pair => Math.Abs(pair.Key - level)).First().Value;
            return (npc.Skill, npc.SkillLevel);
        }
    }
}
