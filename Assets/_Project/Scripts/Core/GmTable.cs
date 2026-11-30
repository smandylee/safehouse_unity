using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>What a player at an online table asks for. The server rolls; the player only names the action.</summary>
    public sealed class TableCommand
    {
        public const string Say = "say";
        public const string Move = "move";
        public const string Check = "check";
        public const string Attack = "attack";
        public const string Art = "art";

        public TableCommand(string kind, string tokenId, string text = null, int x = 0, int y = 0, string label = null,
            int modifier = 0, string targetId = null, string artKey = null)
        {
            Kind = kind;
            TokenId = tokenId;
            Text = text;
            X = x;
            Y = y;
            Label = label;
            Modifier = Math.Max(-90, Math.Min(90, modifier));
            TargetId = targetId;
            ArtKey = artKey;
        }

        public string Kind { get; }
        public string TokenId { get; }
        public string Text { get; }
        public int X { get; }
        public int Y { get; }
        public string Label { get; }
        public int Modifier { get; }
        public string TargetId { get; }
        public string ArtKey { get; }
    }

    /// <summary>
    /// The online table's rules, shared by the server and the game: what players may see (no secret GM rolls,
    /// no GM notes) and what they may do (act with their own tokens only; the GM does everything else).
    /// </summary>
    public static class GmTable
    {
        /// <summary>The session as players see it: the GM's secret rolls and notes taken out.</summary>
        public static GmSession ForPlayers(GmSession session) =>
            session.With(log: session.Log.Where(line => !line.StartsWith(GmChat.SecretMark, StringComparison.Ordinal)), notes: "");

        /// <summary>Move power: AGI + Athletics LV for a classed character, 8 for anyone else.</summary>
        public static int MovePower(GundogSheet sheet) => sheet != null && sheet.HasClass ? sheet.Movement : 8;

        /// <summary>The first open square from the left (players) or the right (enemies).</summary>
        public static (int X, int Y) FreeSquare(GmSession session, bool left)
        {
            for (var column = 0; column < session.Width; column++)
            {
                var x = left ? column : session.Width - 1 - column;
                for (var y = 0; y < session.Height; y++)
                {
                    if (session.TokenAt(x, y) == null && session.TerrainAt(x, y) != CellTerrain.Wall)
                    {
                        return (x, y);
                    }
                }
            }

            throw new ValidationException("The board is full.");
        }

        /// <summary>
        /// A player's action, on one of <paramref name="own"/> tokens. Throws <see cref="ValidationException"/> for
        /// anything else: someone else's token, a settled table, an attack without line of sight and so on.
        /// </summary>
        public static GmSession Play(GmSession session, TableCommand command, ICollection<string> own,
            Func<SessionToken, GundogSheet> sheets, GundogFightNumbers rules, PythonRandom random)
        {
            if (session.Closed)
            {
                throw new ValidationException("This session is settled.");
            }

            if (command.TokenId == null || !own.Contains(command.TokenId) || session.Tokens.All(token => token.TokenId != command.TokenId))
            {
                throw new ValidationException("You can only act with your own character.");
            }

            var token = session.Token(command.TokenId);
            switch (command.Kind)
            {
                case TableCommand.Say:
                    return GmChat.Say(session, token.TokenId, command.Text, sheets, rules, random);
                case TableCommand.Move:
                    if (token.Out)
                    {
                        throw new ValidationException($"{token.Name} cannot move.");
                    }

                    return GmRules.MoveToken(session, token.TokenId, command.X, command.Y, MovePower(sheets(token)));
                case TableCommand.Check:
                {
                    var entry = GmRules.Palette(token, sheets(token), rules).FirstOrDefault(item => item.Label == command.Label)
                        ?? throw new ValidationException($"{token.Name} has no check called '{command.Label}'.");
                    return session.Note(GmRules.Check(token, entry, command.Modifier, random).Line);
                }

                case TableCommand.Attack:
                    if (command.TargetId == null || session.Tokens.All(other => other.TokenId != command.TargetId))
                    {
                        throw new ValidationException("Choose a target first.");
                    }

                    return GmRules.Attack(session, token.TokenId, command.TargetId, sheets, rules, random, command.Modifier);
                case TableCommand.Art:
                {
                    var pick = sheets(token)?.Arts.FirstOrDefault(art => art.Key == command.ArtKey)
                        ?? throw new ValidationException($"{token.Name} does not have that art.");
                    var spent = token.ArtsUsed.Contains(pick.Key);
                    var used = spent ? token.ArtsUsed.Where(key => key != pick.Key) : token.ArtsUsed.Concat(new[] { pick.Key });
                    return session.Replace(token.With(artsUsed: used),
                        new[] { $"{token.Name}: {Gundog.FindArt(pick.ArtId).Name} {(spent ? "restored" : "used")}." });
                }

                default:
                    throw new ValidationException($"Unknown action '{command.Kind}'.");
            }
        }
    }
}
