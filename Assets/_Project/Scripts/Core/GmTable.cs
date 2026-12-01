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
        public const string Reload = "reload";

        /// <summary>Uses a medicine (<see cref="ArtKey"/> holds its item id) on <see cref="TargetId"/>.</summary>
        public const string Aid = "aid";

        public TableCommand(string kind, string tokenId, string text = null, int x = 0, int y = 0, string label = null,
            int modifier = 0, string targetId = null, string artKey = null)
        {
            Kind = kind;
            TokenId = tokenId;
            Text = text;
            X = x;
            Y = y;
            Label = label;
            Modifier = modifier;
            TargetId = targetId;
            ArtKey = artKey;
        }

        public string Kind { get; }
        public string TokenId { get; }
        public string Text { get; }
        public int X { get; }
        public int Y { get; }
        public string Label { get; }

        /// <summary>Sent by older games and ignored: only the GM changes a player's odds.</summary>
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
        /// Throws if a player's character may not act now. Nobody is held to the initiative order, only to the
        /// actions of the round; before the first round nothing is counted.
        /// </summary>
        private static void MayAct(GmSession session, SessionToken token)
        {
            if (token.Out)
            {
                throw new ValidationException($"{token.Name} cannot act.");
            }

            if (token.Dazed)
            {
                throw new ValidationException($"{token.Name} is dazed: only Toughness, to recover.");
            }

            if (session.Round > 0 && token.ActionsLeft <= 0)
            {
                throw new ValidationException($"{token.Name} has no action left this round. The GM can grant one.");
            }
        }

        /// <summary>The art that gives one more of this, when the round's actions are gone and the token could act.</summary>
        private static TokenEffect Extra(GmSession session, SessionToken token, string kind) =>
            session.Round > 0 && token.ActionsLeft <= 0 && !token.Out && !token.Dazed ? GmArts.Find(token, kind) : null;

        private static GmSession Without(GmSession session, string tokenId, TokenEffect effect) =>
            session.Replace(GmArts.Drop(session.Token(tokenId), effect).With(gmModifier: 0));

        /// <summary>A player's check: an action, except Toughness, which is made when it is called for.</summary>
        private static GmSession RollCheck(GmSession session, SessionToken token, PaletteEntry entry, GundogSheet sheet,
            GundogFightNumbers rules, PythonRandom random)
        {
            var resisting = entry.Label == "Toughness";
            if (!resisting)
            {
                MayAct(session, token);
            }

            var rolled = GmArts.Check(session, token.TokenId, entry, token.GmModifier, sheet, rules, random).Session;
            return resisting ? rolled.Replace(rolled.Token(token.TokenId).With(gmModifier: 0)) : Spend(rolled, token.TokenId);
        }

        /// <summary>Marks an action as taken (and the GM's modifier as used). Before the first round only the latter.</summary>
        public static GmSession Spend(GmSession session, string tokenId)
        {
            var token = session.Token(tokenId);
            return session.Replace(session.Round == 0 ? token.With(gmModifier: 0)
                : token.With(gmModifier: 0, acted: true, actionsLeft: Math.Max(0, token.ActionsLeft - 1)));
        }

        /// <summary>Fills the weapon from the spare magazines; the rounds still in it are kept.</summary>
        public static GmSession Reload(GmSession session, string tokenId)
        {
            var token = session.Token(tokenId);
            var capacity = Supplies.Magazine(token.WeaponClass).Capacity;
            var fill = Math.Min(capacity - token.Rounds, token.Reserve);
            if (!token.Limited || fill <= 0)
            {
                throw new ValidationException(!token.Limited ? $"{token.Name} has nothing to reload."
                    : token.Rounds >= capacity ? "The weapon is full." : $"{token.Name} has no ammunition left.");
            }

            var after = token.With(rounds: token.Rounds + fill, reserve: token.Reserve - fill);
            return session.Replace(after, new[] { $"{token.Name} reloads: {after.Rounds} in the weapon, {after.Reserve} spare." });
        }

        /// <summary>
        /// Medicine (p184): in a fight a check with a kit stops a dying character's lethal checks, or takes 1D6 off
        /// the bleeding (critical 2D6); what only stops bleeding does that without a check. Out of a fight a kit
        /// heals 1D6 + LV (critical 2D6 + LV), once for each patient after each fight; a fumble costs them 1D6.
        /// </summary>
        public static GmSession Aid(GmSession session, string tokenId, string patientId, string itemId,
            Func<SessionToken, GundogSheet> sheets, GundogFightNumbers rules, PythonRandom random, int modifier = 0)
        {
            var healer = session.Token(tokenId);
            var med = healer.Meds.FirstOrDefault(entry => entry.ItemId == itemId && entry.Left > 0)
                ?? throw new ValidationException($"{healer.Name} has none of that left.");
            var patient = session.Token(patientId);
            if (healer.Out)
            {
                throw new ValidationException($"{healer.Name} cannot act.");
            }

            if (GmRules.Squares(healer, patient) > 1)
            {
                throw new ValidationException("Stand next to the patient.");
            }

            if (patient.Dead)
            {
                throw new ValidationException($"{patient.Name} is dead.");
            }

            var fighting = session.Round > 0;
            var dying = patient.Durability <= -1 && !patient.LethalPassed;
            var bleeding = patient.Bleeds.Count > 0;
            var heals = !fighting && !dying && !bleeding;
            if (!med.Kit && !bleeding)
            {
                throw new ValidationException($"{patient.Name} is not bleeding.");
            }

            if (med.Kit && fighting && !dying && !bleeding)
            {
                throw new ValidationException("In a fight a kit helps only the bleeding and the dying.");
            }

            if (med.Kit && heals && patient.Durability >= patient.MaxDurability)
            {
                throw new ValidationException($"{patient.Name} is not hurt.");
            }

            if (med.Kit && heals && patient.Aided)
            {
                throw new ValidationException($"{patient.Name} has had first aid since the last fight.");
            }

            var lines = new List<string> { $"{healer.Name} treats {(patient.TokenId == healer.TokenId ? "their own wounds" : patient.Name)}." };
            if (!med.Kit)
            {
                patient = patient.With(bleeds: Staunch(patient.Bleeds, med.Stops));
                lines.Add($"  Bleeding −{med.Stops}D6" + (patient.Bleeds.Count == 0 ? ": stopped." : "."));
            }
            else
            {
                var skill = GmRules.Palette(healer, sheets(healer), rules).First(entry => entry.Label == "Medicine");
                DualRoll roll;
                (session, roll) = GmArts.Check(session, tokenId, skill, modifier, sheets(healer), rules, random);
                patient = session.Token(patientId);
                if (heals && roll.Fumble)
                {
                    patient = GmRules.Hurt(patient, new GundogDice(1, 0).Roll(random), lines);
                }
                else if (roll.Success && dying)
                {
                    patient = patient.With(lethalPassed: true);
                    lines.Add($"  {patient.Name} is stable.");
                }
                else if (roll.Success && bleeding)
                {
                    patient = patient.With(bleeds: Staunch(patient.Bleeds, roll.Critical ? 2 : 1));
                    lines.Add($"  Bleeding −{(roll.Critical ? 2 : 1)}D6" + (patient.Bleeds.Count == 0 ? ": stopped." : "."));
                }
                else if (roll.Success)
                {
                    var healed = new GundogDice(roll.Critical ? 2 : 1, skill.Level).Roll(random);
                    var durability = Math.Min(patient.MaxDurability, patient.Durability + healed);
                    lines.Add($"  {patient.Name}: durability {patient.Durability} → {durability}" +
                        (patient.Unconscious && durability > 0 ? " (comes round)" : "") + ".");
                    patient = patient.With(durability: durability, unconscious: patient.Unconscious && durability <= 0);
                }

                if (heals)
                {
                    patient = patient.With(aided: true);
                }
            }

            session = session.Replace(patient, lines);
            var after = session.Token(healer.TokenId);
            return session.Replace(after.With(meds: after.Meds.Select(entry => entry.ItemId == itemId ? entry.Use() : entry)));
        }

        /// <summary>Takes dice of bleeding off, from the worst wound first.</summary>
        private static List<string> Staunch(IEnumerable<string> bleeds, int dice)
        {
            var left = bleeds.Select(GundogDice.Parse).ToList();
            for (; dice > 0 && left.Count > 0; dice--)
            {
                var worst = left.OrderByDescending(entry => entry.Count).First();
                left.Remove(worst);
                if (worst.Count > 1)
                {
                    left.Add(new GundogDice(worst.Count - 1, worst.Plus));
                }
            }

            return left.Select(entry => entry.ToString()).ToList();
        }

        /// <summary>The fight is over: rounds stop, and everyone may have first aid once.</summary>
        public static GmSession EndFight(GmSession session) => Rest(GmArts.GiveBack(session));

        private static GmSession Rest(GmSession session) => session.With(round: 0, order: Enumerable.Empty<string>(),
            tokens: session.Tokens.Select(token => token.With(actionsLeft: 1, acted: false, moved: 0, moving: GmRules.Still,
                aided: false, lightWound: 0, shock: 0)),
            log: session.Log.Concat(new[] { "— The fight is over —" }));

        /// <summary>The GM gives a token its round back: one action and its whole move.</summary>
        public static GmSession Refresh(GmSession session, string tokenId)
        {
            var token = session.Token(tokenId);
            return session.Replace(token.With(actionsLeft: 1, acted: false, moved: 0, moving: GmRules.Still),
                new[] { $"GM: {token.Name} may move and act again." });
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
                {
                    // a skill named in the chat is the same check as the button: one action, no modifier of one's own
                    var named = GmChat.Skill(command.Text, token, sheets(token), rules, out var bonus);
                    if (named == null)
                    {
                        return GmChat.Say(session, token.TokenId, command.Text, sheets, rules, random, mayHide: false);
                    }

                    if (bonus != 0)
                    {
                        throw new ValidationException("Only the GM adds a modifier. Roll it plain, or ask.");
                    }

                    return RollCheck(session, token, named, sheets(token), rules, random);
                }

                case TableCommand.Move:
                    if (token.Out)
                    {
                        throw new ValidationException($"{token.Name} cannot move.");
                    }

                    if (session.Round > 0 && !session.IsArea && token.Acted)
                    {
                        throw new ValidationException($"{token.Name} has acted: the move comes before the action.");
                    }

                    return GmRules.MoveToken(session, token.TokenId, command.X, command.Y, MovePower(sheets(token)));
                case TableCommand.Check:
                {
                    var entry = GmRules.Palette(token, sheets(token), rules).FirstOrDefault(item => item.Label == command.Label)
                        ?? throw new ValidationException($"{token.Name} has no check called '{command.Label}'.");
                    return RollCheck(session, token, entry, sheets(token), rules, random);
                }

                case TableCommand.Attack:
                    if (command.TargetId == null || session.Tokens.All(other => other.TokenId != command.TargetId))
                    {
                        throw new ValidationException("Choose a target first.");
                    }

                    if (Extra(session, token, token.WeaponClass != null && !(token.Limited && token.Rounds <= 0)
                        ? TokenEffect.ExtraShot : TokenEffect.ExtraBlow) is TokenEffect more)
                    {
                        var again = GmRules.Attack(session, token.TokenId, command.TargetId, sheets, rules, random, token.GmModifier);
                        return Without(again, token.TokenId, more);
                    }

                    MayAct(session, token);
                    return Spend(GmRules.Attack(session, token.TokenId, command.TargetId, sheets, rules, random, token.GmModifier), token.TokenId);
                case TableCommand.Reload:
                    MayAct(session, token);
                    return Spend(Reload(session, token.TokenId), token.TokenId);
                case TableCommand.Aid:
                    if (command.TargetId == null || session.Tokens.All(other => other.TokenId != command.TargetId))
                    {
                        throw new ValidationException("Choose who to treat.");
                    }

                    if (Extra(session, token, TokenEffect.ExtraAid) is TokenEffect second)
                    {
                        return Without(Aid(session, token.TokenId, command.TargetId, command.ArtKey, sheets, rules, random,
                            token.GmModifier), token.TokenId, second);
                    }

                    MayAct(session, token);
                    return Spend(Aid(session, token.TokenId, command.TargetId, command.ArtKey, sheets, rules, random, token.GmModifier),
                        token.TokenId);
                case TableCommand.Art:
                {
                    var pick = sheets(token)?.Arts.FirstOrDefault(art => art.Key == command.ArtKey)
                        ?? throw new ValidationException($"{token.Name} does not have that art.");
                    if (command.TargetId != null && session.Tokens.All(other => other.TokenId != command.TargetId))
                    {
                        throw new ValidationException("That target is not on the table.");
                    }

                    return GmArts.Play(session, token.TokenId, pick, command.TargetId, random);
                }

                default:
                    throw new ValidationException($"Unknown action '{command.Kind}'.");
            }
        }
    }
}
