using System;
using System.Collections.Generic;
using System.Linq;

namespace Safehouse.Core
{
    /// <summary>
    /// An art at work on a token. Round effects last until the next round (out of a fight, until the next roll they
    /// help). The others wait for the roll they change and are used up by it; what never got its roll goes back to
    /// its owner when the fight ends.
    /// </summary>
    public sealed class TokenEffect
    {
        public const string Rate = "rate";             // + to checks on Skills (none = the next check, whatever it is)
        public const string Attacks = "attacks";       // + to attacks
        public const string Incoming = "incoming";     // + to attacks on it (a minus, that is)
        public const string NoMove = "no_move";        // the movement minus does not count
        public const string NoWounds = "no_wounds";    // condition minuses do not count
        public const string Knowledge = "knowledge";   // the next check is made on Knowledge, without its level
        public const string Achieve = "achieve";       // + to the next plain success on Skills; 20 is a critical
        public const string Adjust = "adjust";         // + or - to the next plain success, whatever it is
        public const string Reroll = "reroll";         // the next failure (not a fumble) on Skills is rolled again
        public const string Spoil = "spoil";           // the next plain success is rolled again
        public const string Steady = "steady";         // the next fumble is a failure
        public const string Soften = "soften";         // the next penetrating hit on it does not penetrate
        public const string Pinhole = "pinhole";       // its next rifle or sniping hit ignores protection
        public const string Maim = "maim";             // its next rifle or sniping damage penalty is rolled at -5
        public const string ExtraShot = "extra_shot";  // one more attack with a gun, apart from the action
        public const string ExtraBlow = "extra_blow";  // one more bare-handed attack
        public const string ExtraAid = "extra_aid";    // one more medical action

        public TokenEffect(string artId, string key, string ownerId, string kind, int amount, IEnumerable<string> skills, bool round)
        {
            ArtId = Validate.Text(artId, "Art", 60);
            Key = Validate.Text(key, "Art", 120);
            OwnerId = Validate.Identifier(ownerId, "token_id", instance: true);
            Kind = Validate.Text(kind, "Effect", 30);
            Amount = Validate.Integer(amount, "Effect", -200, 200);
            Skills = (skills ?? Enumerable.Empty<string>()).Take(40).ToList();
            Round = round;
        }

        public string ArtId { get; }
        public string Key { get; }
        public string OwnerId { get; }
        public string Kind { get; }
        public int Amount { get; }
        public IReadOnlyList<string> Skills { get; }
        public bool Round { get; }
        public string Name => Gundog.FindArt(ArtId)?.Name ?? ArtId;

        public bool Covers(string skillId) => Skills.Count == 0 || Skills.Contains(skillId);
    }

    /// <summary>
    /// What the arts do at a GM table (p101, p184). A card played after a roll is played before it here, and waits:
    /// it is only used up by a roll it changes. Cards for rules the table does not have (evading, vehicles, called
    /// shots, melee weapons, connections) are marked as used and left to the GM.
    /// </summary>
    public static class GmArts
    {
        private enum Target
        {
            Self,
            Other,
            Anyone,
            Team,
        }

        private sealed class Card
        {
            public string Kind;
            public int Amount;
            public string[] Skills = new string[0];
            public Target Target;
            public bool Round;
        }

        private static string[] Family(string familyId, params string[] without) => Gundog.Skills
            .Where(skill => skill.FamilyId == familyId && !without.Contains(skill.SkillId)).Select(skill => skill.SkillId).ToArray();

        private static Card Plus20(params string[] skills) =>
            new Card { Kind = TokenEffect.Rate, Amount = 20, Skills = skills, Round = true };

        private static Card Plus7(params string[] skills) =>
            new Card { Kind = TokenEffect.Achieve, Amount = 7, Skills = skills };

        private static Card One(string kind, int amount = 0, Target target = Target.Self, bool round = false) =>
            new Card { Kind = kind, Amount = amount, Target = target, Round = round };

        private static readonly Dictionary<string, Card> Cards = new Dictionary<string, Card>
        {
            ["assault-1"] = One(TokenEffect.ExtraShot, round: true),
            ["assault-5"] = Plus20(Family("shooting", "sniping")),
            ["assault-6"] = Plus20("awareness"),
            ["assault-7"] = One(TokenEffect.Soften),
            ["assault-8"] = Plus7(Family("shooting", "sniping")),
            ["operator-1"] = One(TokenEffect.Rate, 20, Target.Other),
            ["operator-2"] = One(TokenEffect.Knowledge),
            ["operator-3"] = Plus20("comms"),
            ["operator-4"] = Plus7("info_processing"),
            ["operator-5"] = Plus7("comms"),
            ["operator-6"] = Plus20("knowledge", "language", "procurement"),
            ["operator-7"] = One(TokenEffect.Rate, -20, Target.Other),
            ["operator-8"] = Plus20("info_processing"),
            ["commander-1"] = Plus7("tactics"),
            ["commander-2"] = One(TokenEffect.Attacks, 10, Target.Team, true),
            ["commander-3"] = One(TokenEffect.Incoming, -10, Target.Team, true),
            ["commander-4"] = Plus7("persuasion", "procurement"),
            ["commander-5"] = Plus20("persuasion", "procurement"),
            ["commander-6"] = Plus20("tactics"),
            ["commander-7"] = One(TokenEffect.Steady, 0, Target.Other),
            ["commander-8"] = One(TokenEffect.Reroll, 0, Target.Other),
            ["scout-1"] = Plus20("detect"),
            ["scout-2"] = Plus20(Family("athletics")),
            ["scout-3"] = Plus20("survival", "sleight"),
            ["scout-4"] = Plus7("detect"),
            ["scout-5"] = Plus7("survival", "sleight"),
            ["scout-6"] = Plus7(Family("athletics")),
            ["scout-7"] = One(TokenEffect.NoMove, round: true),
            ["sniper-1"] = Plus20("rifle", "sniping"),
            ["sniper-2"] = One(TokenEffect.Maim),
            ["sniper-3"] = Plus7("willpower"),
            ["sniper-4"] = Plus20("willpower"),
            ["sniper-5"] = One(TokenEffect.Pinhole),
            ["sniper-6"] = Plus20("urban_ops", "field_ops"),
            ["sniper-8"] = Plus7(Family("shooting")),
            ["medic-1"] = Plus7("medicine"),
            ["medic-2"] = Plus20("persuasion", "psychology"),
            ["medic-3"] = One(TokenEffect.Spoil, 0, Target.Other),
            ["medic-5"] = One(TokenEffect.ExtraAid, round: true),
            ["medic-6"] = Plus7("persuasion", "psychology"),
            ["medic-7"] = Plus20("medicine"),
            ["mechanic-1"] = One(TokenEffect.Adjust, -3, Target.Other),
            ["mechanic-2"] = One(TokenEffect.Adjust, 3, Target.Anyone),
            ["mechanic-4"] = Plus7("piloting"),
            ["mechanic-5"] = Plus20("mechanics", "explosives"),
            ["mechanic-6"] = Plus20("piloting"),
            ["mechanic-8"] = Plus7("mechanics", "explosives"),
            ["grappler-1"] = One(TokenEffect.ExtraBlow, round: true),
            ["grappler-5"] = Plus7(Family("melee", "toughness")),
            ["grappler-6"] = One(TokenEffect.Incoming, -20, round: true),
            ["grappler-7"] = Plus20(Family("melee", "toughness")),
            ["common-3"] = One(TokenEffect.NoWounds, round: true),
        };

        private static readonly string[] Immediate = { "assault-2", "grappler-2", "medic-8", "common-1", "common-9", "common-10" };

        /// <summary>Whether the table plays the art itself; otherwise the GM rules on what it does.</summary>
        public static bool Automatic(string artId) => Cards.ContainsKey(artId) || Immediate.Contains(artId);

        /// <summary>An always-on art has nothing to play.</summary>
        public static bool IsPassive(string artId) => Gundog.FindArt(artId)?.Timing == "Passive";

        /// <summary>Plays one of the token's arts. Throws, spending nothing, if it would do nothing.</summary>
        public static GmSession Play(GmSession session, string tokenId, GundogArtPick pick, string targetId, PythonRandom random)
        {
            var token = session.Token(tokenId);
            var art = Gundog.FindArt(pick.ArtId) ?? throw new ValidationException("No such art.");
            if (IsPassive(pick.ArtId))
            {
                throw new ValidationException($"{art.Name} is always on.");
            }

            if (token.ArtsUsed.Contains(pick.Key))
            {
                throw new ValidationException("That art is used for this mission. Only the GM gives it back.");
            }

            if (token.Out && pick.ArtId != "common-1")
            {
                throw new ValidationException($"{token.Name} cannot act.");
            }

            SessionToken Chosen() => targetId == null ? null : session.Token(targetId);
            var used = session.Replace(token.With(artsUsed: token.ArtsUsed.Concat(new[] { pick.Key })));
            GmSession Say(GmSession at, string what) => at.Note($"{token.Name}: {art.Name}{what}");
            switch (pick.ArtId)
            {
                case "common-1":
                    if (token.Dead || (!token.Dazed && !token.Unconscious) || token.Durability <= 0)
                    {
                        throw new ValidationException($"{token.Name} is not dazed or knocked out, or is past helping themselves.");
                    }

                    return Say(used.Replace(used.Token(tokenId).With(dazed: false, unconscious: false)), " - back on their feet.");
                case "assault-2":
                case "grappler-2":
                    if (session.Round == 0 || !session.Order.Contains(tokenId) || session.Order[0] == tokenId)
                    {
                        throw new ValidationException("Play it once the initiative is rolled, to act first.");
                    }

                    return Say(used.With(order: new[] { tokenId }.Concat(session.Order.Where(id => id != tokenId))), " - acts first.");
                case "medic-8":
                {
                    var patient = Chosen() ?? throw new ValidationException("Target the one to revive.");
                    if (!patient.Dead || patient.Durability >= 0 || patient.LethalPassed)
                    {
                        throw new ValidationException($"{patient.Name} did not die of a failed lethal check.");
                    }

                    var roll = DualRoll.TwoD9(random);
                    var lives = roll >= -patient.Durability;
                    used = lives ? used.Replace(used.Token(patient.TokenId).With(dead: false, unconscious: true, lethalPassed: true)) : used;
                    return Say(used, $" - {patient.Name}'s lethal check {roll} vs {-patient.Durability}: {(lives ? "lives" : "no")}.");
                }

                case "common-9":
                {
                    var wields = pick.Choice == Gundog.UnarmedChoice ? token.WeaponClass == null : pick.Choice == token.WeaponClass;
                    if (!wields)
                    {
                        throw new ValidationException($"{token.Name} does not have that weapon in hand.");
                    }

                    var weapon = Family("shooting").Concat(Family("melee", "toughness"));
                    return Say(Put(used, token, new TokenEffect(pick.ArtId, pick.Key, tokenId, TokenEffect.Reroll, 0, weapon, false)), ".");
                }

                case "common-10":
                    return Say(Put(used, token, new TokenEffect(pick.ArtId, pick.Key, tokenId, TokenEffect.Rate, 10, new[] { pick.Choice }, true)),
                        $" ({Gundog.FindSkill(pick.Choice)?.Name ?? pick.Choice}).");
            }

            if (!Cards.TryGetValue(pick.ArtId, out var card))
            {
                return Say(used, " - the GM rules on what it does.");
            }

            if (pick.ArtId == "sniper-1" && token.Effects.Any(effect => effect.ArtId == "assault-5")
                || pick.ArtId == "assault-5" && token.Effects.Any(effect => effect.ArtId == "sniper-1"))
            {
                throw new ValidationException("Sharp Shooter and Sure Shot do not add up.");
            }

            var on = card.Target == Target.Team
                ? session.Tokens.Where(other => other.Side == token.Side && !other.Dead).ToList()
                : new List<SessionToken> { card.Target == Target.Self ? token : Chosen() ?? (card.Target == Target.Anyone ? token : null) };
            if (on[0] == null || (card.Target == Target.Other && on[0].TokenId == tokenId))
            {
                throw new ValidationException("Choose TARGET and click someone else first.");
            }

            foreach (var one in on)
            {
                used = Put(used, one, new TokenEffect(pick.ArtId, pick.Key, tokenId, card.Kind, card.Amount, card.Skills, card.Round));
            }

            return Say(used, card.Target == Target.Team ? " - the whole team."
                : on[0].TokenId == tokenId ? "." : $" - on {on[0].Name}.");
        }

        private static GmSession Put(GmSession session, SessionToken on, TokenEffect effect)
        {
            var token = session.Token(on.TokenId);
            return session.Replace(token.With(effects: token.Effects.Concat(new[] { effect })));
        }

        public static SessionToken Drop(SessionToken token, TokenEffect effect) =>
            token.With(effects: token.Effects.Where(entry => entry != effect));

        public static TokenEffect Find(SessionToken token, string kind, string skillId = null) =>
            token.Effects.FirstOrDefault(effect => effect.Kind == kind && (skillId == null || effect.Covers(skillId)));

        /// <summary>The skill a palette entry rolls.</summary>
        public static string SkillOf(PaletteEntry entry, SessionToken token, GundogSheet sheet, GundogFightNumbers rules) =>
            entry.Label.StartsWith("ATTACK", StringComparison.Ordinal) ? GmRules.AttackSkill(token, sheet, rules).Skill
                : Gundog.Skills.FirstOrDefault(skill => skill.Name == entry.Label)?.SkillId ?? "";

        /// <summary>What the arts at work add to this token's rate on a skill.</summary>
        public static int Bonus(SessionToken token, string skillId) =>
            token.Effects.Where(effect => effect.Kind == TokenEffect.Rate && effect.Covers(skillId)).Sum(effect => effect.Amount);

        /// <summary>What the arts on both sides add to an attack, apart from the skill's own.</summary>
        public static int AttackBonus(SessionToken attacker, SessionToken target) =>
            attacker.Effects.Where(effect => effect.Kind == TokenEffect.Attacks).Sum(effect => effect.Amount)
            + target.Effects.Where(effect => effect.Kind == TokenEffect.Incoming).Sum(effect => effect.Amount);

        /// <summary>
        /// One dual roll by a token with its arts at work: rerolls, achievement, fumbles softened. The session it
        /// returns has those used up; <see cref="Done"/> ends the ones that last for one check.
        /// </summary>
        public static (GmSession Session, DualRoll Roll) Roll(GmSession session, string tokenId, string skillId, int rate, int level,
            PythonRandom random, List<string> lines)
        {
            var token = session.Token(tokenId);
            rate += Bonus(token, skillId);
            var roll = DualRoll.Roll(rate, level, random);
            bool Takes(string kind, out TokenEffect effect)
            {
                effect = Find(token, kind, skillId);
                if (effect == null)
                {
                    return false;
                }

                token = Drop(token, effect);
                session = session.Replace(token);
                return true;
            }

            void Tell(TokenEffect effect, string what) => lines.Add($"  [{effect.Name}] {what}");
            if (roll.Fumble && Takes(TokenEffect.Steady, out var steady))
            {
                roll = roll.Failed();
                Tell(steady, "the fumble is only a failure.");
            }

            if (!roll.Success && !roll.Fumble && Takes(TokenEffect.Reroll, out var again))
            {
                Tell(again, $"{roll.Percent:00} is rolled again.");
                roll = DualRoll.Roll(rate, level, random);
            }

            if (roll.Success && !roll.Critical && Takes(TokenEffect.Spoil, out var spoil))
            {
                Tell(spoil, $"{roll.Percent:00} must be rolled again.");
                roll = DualRoll.Roll(rate, level, random);
            }

            if (roll.Success && !roll.Critical && Takes(TokenEffect.Achieve, out var better))
            {
                roll = roll.Plus(better.Amount, criticalAt20: true);
                Tell(better, $"achievement +{better.Amount}.");
            }

            if (roll.Success && !roll.Critical && Takes(TokenEffect.Adjust, out var adjust))
            {
                roll = roll.Plus(adjust.Amount, criticalAt20: false);
                Tell(adjust, $"achievement {adjust.Amount:+0;-0}.");
            }

            return (session, roll);
        }

        /// <summary>After a check or an attack: ends what was for one check, and out of a fight what helped it.</summary>
        public static GmSession Done(GmSession session, string tokenId, string skillId, bool knowledge = false)
        {
            var token = session.Token(tokenId);
            return token.Effects.Count == 0 ? session : session.Replace(token.With(effects: token.Effects.Where(effect =>
                !(effect.Kind == TokenEffect.Rate && effect.Covers(skillId) && (!effect.Round || session.Round == 0))
                && !(knowledge && effect.Kind == TokenEffect.Knowledge))));
        }

        /// <summary>A whole check from the palette, with its line in the log.</summary>
        public static (GmSession Session, DualRoll Roll) Check(GmSession session, string tokenId, PaletteEntry entry, int modifier,
            GundogSheet sheet, GundogFightNumbers rules, PythonRandom random)
        {
            var token = session.Token(tokenId);
            var skillId = SkillOf(entry, token, sheet, rules);
            var known = Find(token, TokenEffect.Knowledge) != null && sheet != null && sheet.HasClass
                && !entry.Label.StartsWith("ATTACK", StringComparison.Ordinal);
            var label = entry.Label + (known ? " by Knowledge" : "");
            var bonus = Bonus(token, skillId);
            var rate = (known ? sheet.SkillValue("knowledge") : entry.Rate) - token.ConditionMinus - GmRules.MovePenalty(token) + modifier;
            var lines = new List<string>();
            var (rolled, roll) = Roll(session, tokenId, skillId, rate, known ? 0 : entry.Level, random, lines);
            lines.Add(GmRules.Describe(token.Name, label + GmRules.Extras(token, modifier) + (bonus != 0 ? $" (arts {bonus:+0;-0})" : ""),
                rate + bonus, roll));
            return (Done(rolled.Note(lines.ToArray()), tokenId, skillId, known), roll);
        }

        /// <summary>1D6 for each 《Masters》 on the weapon in hand (always on).</summary>
        public static int Masters(SessionToken token, GundogSheet sheet, PythonRandom random) =>
            (sheet?.Arts ?? new GundogArtPick[0]).Where(pick => pick.ArtId == "grappler-8"
                && (token.WeaponClass == null ? pick.Choice == Gundog.UnarmedChoice : pick.Choice == token.WeaponClass))
                .Sum(_ => new GundogDice(1, 0).Roll(random));

        /// <summary>What lasts one round, gone.</summary>
        public static IEnumerable<TokenEffect> Lasting(SessionToken token) => token.Effects.Where(effect => !effect.Round);

        /// <summary>The fight is over: what lasted a round ends, and a card that never got its roll is given back.</summary>
        public static GmSession GiveBack(GmSession session)
        {
            var back = session.Tokens.SelectMany(Lasting).ToList();
            return session.With(tokens: session.Tokens.Select(token => token.With(effects: new TokenEffect[0],
                artsUsed: token.ArtsUsed.Except(back.Where(effect => effect.OwnerId == token.TokenId).Select(effect => effect.Key)))));
        }
    }
}
