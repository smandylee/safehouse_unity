using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Safehouse.Core
{
    /// <summary>What a square of the point map is (rulebook p124-127): open, a wall, or cover to shoot from.</summary>
    public enum CellTerrain
    {
        Open,
        Wall,
        Cover,

        /// <summary>A closed door: blocks movement and sight until the GM opens it.</summary>
        Door,

        /// <summary>An open door: passable, no cover.</summary>
        OpenDoor,

        /// <summary>A window: no passing through, but it can be seen and shot through, and covers whoever is behind it.</summary>
        Window,
    }

    /// <summary>How a token moves this round (rulebook p125).</summary>
    public enum MoveMethod
    {
        Careful,
        Normal,
        Full,
    }

    /// <summary>
    /// One piece on the table: a player character (linked to a saved profile by <see cref="ProfileId"/>) or an NPC
    /// (an NPC level, a weapon and armor). Durability and conditions are the rulebook's; the profile itself is only
    /// changed when the session is settled.
    /// </summary>
    public sealed class SessionToken
    {
        public const string Party = "party";
        public const string Enemy = "enemy";

        public SessionToken(string tokenId, string name, string side, string profileId, int npcLevel,
            string weaponClass, string caliber, int armorClass, int x, int y, int durability, int maxDurability,
            int lightWound = 0, int seriousWound = 0, int shock = 0, IEnumerable<string> bleeds = null,
            bool dazed = false, bool unconscious = false, bool dead = false, bool lethalPassed = false,
            string moving = null, IEnumerable<string> artsUsed = null, string image = null,
            int actionsLeft = 1, bool acted = false, int moved = 0, int gmModifier = 0,
            bool limited = false, int rounds = 0, int reserve = 0, int fired = 0, bool aided = false,
            IEnumerable<TokenMed> meds = null, IEnumerable<TokenEffect> effects = null)
        {
            Effects = (effects ?? Enumerable.Empty<TokenEffect>()).Take(40).ToList();
            Limited = limited;
            Rounds = Validate.Integer(rounds, "Rounds", 0, 1_000_000);
            Reserve = Validate.Integer(reserve, "Spare rounds", 0, 1_000_000);
            Fired = Validate.Integer(fired, "Rounds fired", 0, 1_000_000);
            Aided = aided;
            Meds = (meds ?? Enumerable.Empty<TokenMed>()).Take(100).ToList();
            ActionsLeft = Validate.Integer(actionsLeft, "Actions left", 0, 9);
            Acted = acted;
            Moved = Validate.Integer(moved, "Squares moved", 0, 100000);
            GmModifier = Validate.Integer(gmModifier, "GM modifier", -200, 200);
            Image = string.IsNullOrEmpty(image) ? null : Validate.Text(image, "Token image", 120);
            Moving = string.IsNullOrEmpty(moving) ? GmRules.Still : moving;
            if (!GmRules.MoveNames.Contains(Moving))
            {
                throw new ValidationException("A token moves carefully, normally, at full speed, or not at all.");
            }

            ArtsUsed = (artsUsed ?? Enumerable.Empty<string>()).Distinct().OrderBy(key => key, StringComparer.Ordinal).ToList();
            TokenId = Validate.Identifier(tokenId, "token_id", instance: true);
            Name = Validate.Text(name, "Token name", CharacterSheet.MaxNameLength);
            if (side != Party && side != Enemy)
            {
                throw new ValidationException("A token is on the party's side or the enemy's.");
            }

            Side = side;
            ProfileId = string.IsNullOrEmpty(profileId) ? null : profileId;
            NpcLevel = Validate.Integer(npcLevel, "NPC level", 0, 5);
            WeaponClass = string.IsNullOrEmpty(weaponClass) ? null : weaponClass;
            Caliber = string.IsNullOrEmpty(caliber) ? null : caliber;
            ArmorClass = Validate.Integer(armorClass, "Armor class", 0, 10);
            X = x;
            Y = y;
            MaxDurability = Validate.Integer(maxDurability, "Max durability", 1, 999);
            Durability = Validate.Integer(durability, "Durability", -999, maxDurability);
            LightWound = Validate.Integer(lightWound, "Light wound", 0, 100);
            SeriousWound = Validate.Integer(seriousWound, "Serious wound", 0, 100);
            Shock = Validate.Integer(shock, "Shock", 0, 100);
            Bleeds = (bleeds ?? Enumerable.Empty<string>()).Select(text => GundogDice.Parse(text).ToString()).ToList();
            Dazed = dazed;
            Unconscious = unconscious;
            Dead = dead;
            LethalPassed = lethalPassed;
        }

        public string TokenId { get; }
        public string Name { get; }
        public string Side { get; }

        /// <summary>The saved character this token is, or null for an NPC.</summary>
        public string ProfileId { get; }

        /// <summary>1-5 for an NPC (rulebook NPC levels); 0 for a player character.</summary>
        public int NpcLevel { get; }

        /// <summary>A gundog_fight.json weapon class, or null for bare hands.</summary>
        public string WeaponClass { get; }

        public string Caliber { get; }
        public int ArmorClass { get; }
        public int X { get; }
        public int Y { get; }
        public int Durability { get; }
        public int MaxDurability { get; }
        public int LightWound { get; }
        public int SeriousWound { get; }
        public int Shock { get; }

        /// <summary>Bleeding, as the dice each one does at the start of a round.</summary>
        public IReadOnlyList<string> Bleeds { get; }

        public bool Dazed { get; }
        public bool Unconscious { get; }
        public bool Dead { get; }
        public bool LethalPassed { get; }

        /// <summary>How the token moved this round: "still", "careful", "normal" or "full" (rulebook p125).</summary>
        public string Moving { get; }

        /// <summary>Arts (<see cref="GundogArtPick.Key"/>) the GM has marked as spent this mission.</summary>
        public IReadOnlyList<string> ArtsUsed { get; }

        /// <summary>A picture file in the save folder's media/tokens, or null for the initials.</summary>
        public string Image { get; }

        /// <summary>Actions it may still take this round: one by the book, more if the GM grants them.</summary>
        public int ActionsLeft { get; }

        /// <summary>It has acted this round. The move is declared before the action, so a player's is over.</summary>
        public bool Acted { get; }

        /// <summary>Squares covered this round, over all its moves.</summary>
        public int Moved { get; }

        /// <summary>What the GM adds to the player's next check or attack; used up by it.</summary>
        public int GmModifier { get; }

        /// <summary>Its ammunition is counted: a player character's. An NPC's is not.</summary>
        public bool Limited { get; }

        /// <summary>Rounds in the weapon; <see cref="Reserve"/> are in spare magazines, <see cref="Fired"/> are gone.</summary>
        public int Rounds { get; }

        public int Reserve { get; }
        public int Fired { get; }

        /// <summary>It has had its one first aid since the last fight.</summary>
        public bool Aided { get; }

        public IReadOnlyList<TokenMed> Meds { get; }

        /// <summary>The arts at work on it.</summary>
        public IReadOnlyList<TokenEffect> Effects { get; }

        public bool IsPc => ProfileId != null;
        public bool Out => Dead || Unconscious;

        /// <summary>Only the largest condition minus applies.</summary>
        public int ConditionMinus => GmArts.Find(this, TokenEffect.NoWounds) != null ? 0
            : Math.Max(LightWound, Math.Max(SeriousWound, Shock));

        public SessionToken With(string name = null, string side = null, int? x = null, int? y = null,
            int? durability = null, int? maxDurability = null, int? lightWound = null, int? seriousWound = null,
            int? shock = null, IEnumerable<string> bleeds = null, bool? dazed = null, bool? unconscious = null,
            bool? dead = null, bool? lethalPassed = null, string weaponClass = null, string caliber = null,
            int? armorClass = null, bool clearWeapon = false, string moving = null, IEnumerable<string> artsUsed = null,
            string image = null, int? actionsLeft = null, bool? acted = null, int? moved = null, int? gmModifier = null,
            int? rounds = null, int? reserve = null, int? fired = null, bool? aided = null, IEnumerable<TokenMed> meds = null,
            IEnumerable<TokenEffect> effects = null)
        {
            var max = maxDurability ?? MaxDurability;
            return new SessionToken(TokenId, name ?? Name, side ?? Side, ProfileId, NpcLevel,
                clearWeapon ? null : weaponClass ?? WeaponClass, clearWeapon ? null : caliber ?? Caliber,
                armorClass ?? ArmorClass, x ?? X, y ?? Y, Math.Min(max, durability ?? Durability), max,
                lightWound ?? LightWound, seriousWound ?? SeriousWound, shock ?? Shock, bleeds ?? Bleeds,
                dazed ?? Dazed, unconscious ?? Unconscious, dead ?? Dead, lethalPassed ?? LethalPassed,
                moving ?? Moving, artsUsed ?? ArtsUsed, image == null ? Image : image,
                actionsLeft ?? ActionsLeft, acted ?? Acted, moved ?? Moved, gmModifier ?? GmModifier,
                Limited, rounds ?? Rounds, reserve ?? Reserve, fired ?? Fired, aided ?? Aided, meds ?? Meds,
                effects ?? Effects);
        }
    }

    /// <summary>
    /// A GM-run table session: a point map (squares of <see cref="Scale"/> metres, walls and cover), the tokens on
    /// it, the round counter and the table log. Saved as it goes; nothing reaches the characters until
    /// <see cref="GmRules.Settle"/>.
    /// </summary>
    public sealed class GmSession
    {
        public const int SchemaVersion = 7;
        public const int MaxSize = 60;
        public const int MaxTokens = 60;
        public const int MaxLog = 400;

        public GmSession(string sessionId, string title, int width, int height, int scale,
            IReadOnlyDictionary<string, CellTerrain> terrain, IEnumerable<SessionToken> tokens, int round,
            IEnumerable<string> log, bool closed, string background = null, TrsTrack trs = null, string notes = null,
            IEnumerable<string> order = null)
        {
            Order = (order ?? Enumerable.Empty<string>()).Take(MaxTokens).ToList();
            Trs = trs;
            Notes = notes ?? "";
            if (Notes.Length > 4000)
            {
                throw new ValidationException("GM notes are limited to 4000 characters.");
            }
            Background = string.IsNullOrEmpty(background) ? null : Validate.Identifier(background, "background map");
            SessionId = Validate.Identifier(sessionId, "session_id", instance: true);
            Title = Validate.Text(title, "Session title", 60);
            Width = Validate.Integer(width, "Board width", 4, MaxSize);
            Height = Validate.Integer(height, "Board height", 4, MaxSize);
            Scale = scale == AreaScale ? scale : Validate.Integer(scale, "Square size", 1, 4);
            Terrain = (terrain ?? new Dictionary<string, CellTerrain>())
                .Where(pair => pair.Value != CellTerrain.Open)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var key in Terrain.Keys)
            {
                var (x, y) = GmRules.Parse(key);
                if (!Inside(x, y))
                {
                    throw new ValidationException($"Terrain square {key} is off the board.");
                }
            }

            Tokens = (tokens ?? Enumerable.Empty<SessionToken>()).ToList();
            if (Tokens.Count > MaxTokens || Tokens.Select(token => token.TokenId).Distinct().Count() != Tokens.Count)
            {
                throw new ValidationException($"At most {MaxTokens} tokens, each with its own id.");
            }

            Round = Validate.Integer(round, "Round", 0, 100000);
            Log = (log ?? Enumerable.Empty<string>()).Reverse().Take(MaxLog).Reverse().ToList();
            Closed = closed;
        }

        public string SessionId { get; }
        public string Title { get; }
        public int Width { get; }
        public int Height { get; }

        /// <summary>Metres per square: 2 by the book, 1-4 allowed.</summary>
        public int Scale { get; }

        /// <summary>Non-open squares, keyed "x,y".</summary>
        public IReadOnlyDictionary<string, CellTerrain> Terrain { get; }

        public IReadOnlyList<SessionToken> Tokens { get; }
        public int Round { get; }
        public IReadOnlyList<string> Log { get; }

        /// <summary>Settled: the characters have been updated and the session is read-only.</summary>
        public bool Closed { get; }

        /// <summary>The map whose picture lies under the grid (a maps.json id), or null for a bare grid.</summary>
        public string Background { get; }

        /// <summary>The TRS track in play, or null.</summary>
        public TrsTrack Trs { get; }

        /// <summary>The GM's notes for the scene: what is here, who says what, what happens next.</summary>
        public string Notes { get; }

        /// <summary>Token ids in this round's initiative order, shown at the table; empty until it is rolled.</summary>
        public IReadOnlyList<string> Order { get; }

        /// <summary>Metres per square of an area map (rulebook p128): 100.</summary>
        public const int AreaScale = 100;

        public bool IsArea => Scale == AreaScale;

        public bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

        public CellTerrain TerrainAt(int x, int y) =>
            Terrain.TryGetValue(GmRules.Key(x, y), out var terrain) ? terrain : CellTerrain.Open;

        public SessionToken Token(string tokenId) =>
            Tokens.FirstOrDefault(token => token.TokenId == tokenId)
            ?? throw new ValidationException("That token is not on the table.");

        public SessionToken TokenAt(int x, int y) => Tokens.FirstOrDefault(token => token.X == x && token.Y == y);

        public GmSession With(string title = null, IReadOnlyDictionary<string, CellTerrain> terrain = null,
            IEnumerable<SessionToken> tokens = null, int? round = null, IEnumerable<string> log = null,
            bool? closed = null, string background = null, TrsTrack trs = null, bool clearTrs = false,
            string notes = null, IEnumerable<string> order = null) =>
            new GmSession(SessionId, title ?? Title, Width, Height, Scale, terrain ?? Terrain, tokens ?? Tokens,
                round ?? Round, log ?? Log, closed ?? Closed, background == null ? Background : background,
                clearTrs ? null : trs ?? Trs, notes ?? Notes, order ?? Order);

        /// <summary>A copy with the token replaced (by id) and these lines added to the log.</summary>
        public GmSession Replace(SessionToken token, IEnumerable<string> lines = null) =>
            With(tokens: Tokens.Select(existing => existing.TokenId == token.TokenId ? token : existing),
                log: Log.Concat(lines ?? Enumerable.Empty<string>()));

        public GmSession Note(params string[] lines) => With(log: Log.Concat(lines));

        public static GmSession Create(string sessionId, string title, int width = 24, int height = 16, int scale = 2) =>
            new GmSession(sessionId, title, width, height, scale, null, null, 0,
                new[] { $"Session \"{title}\" opened. {width}×{height} squares of {scale} m." }, false);
    }

    /// <summary>One line of a token's skill palette: what to roll, at what rate and level.</summary>
    public sealed class PaletteEntry
    {
        public PaletteEntry(string label, int rate, int level)
        {
            Label = label;
            Rate = rate;
            Level = level;
        }

        public string Label { get; }
        public int Rate { get; }
        public int Level { get; }
    }

    /// <summary>
    /// The table rules for a GM session, on the point map: distance in squares, range bands, movement, skill
    /// checks, attacks with the rulebook fight's numbers (gundog_fight.json), the penalty check each round, the
    /// damage-penalty tables, free dice, and settling the session back onto the characters.
    /// </summary>
    public static class GmRules
    {
        public const string Still = "still";
        public const string Careful = "careful";
        public const string Normal = "normal";
        public const string Full = "full";

        public static readonly IReadOnlyList<string> MoveNames = new[] { Still, Careful, Normal, Full };

        /// <summary>The squares a straight line between two squares passes through, ends excluded (Bresenham).</summary>
        public static IReadOnlyList<(int X, int Y)> Line(int x0, int y0, int x1, int y1)
        {
            var cells = new List<(int, int)>();
            int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
            int error = dx + dy, x = x0, y = y0;
            while (!(x == x1 && y == y1))
            {
                var twice = 2 * error;
                if (twice >= dy)
                {
                    error += dy;
                    x += sx;
                }

                if (twice <= dx)
                {
                    error += dx;
                    y += sy;
                }

                if (x == x1 && y == y1)
                {
                    break;
                }

                cells.Add((x, y));
            }

            return cells;
        }

        /// <summary>Whether no wall stands on the straight line between two tokens.</summary>
        public static bool LineOfSight(GmSession session, SessionToken from, SessionToken to) =>
            Line(from.X, from.Y, to.X, to.Y).All(cell =>
                session.TerrainAt(cell.X, cell.Y) != CellTerrain.Wall && session.TerrainAt(cell.X, cell.Y) != CellTerrain.Door);

        /// <summary>
        /// The target is in cover (−20% to hit it, p142) when it stands in a cover square or the last square
        /// before it on the line of fire is one.
        /// </summary>
        public static bool InCover(GmSession session, SessionToken from, SessionToken to)
        {
            if (session.TerrainAt(to.X, to.Y) == CellTerrain.Cover)
            {
                return true;
            }

            var line = Line(from.X, from.Y, to.X, to.Y);
            if (line.Count == 0)
            {
                return false;
            }

            var before = session.TerrainAt(line[line.Count - 1].X, line[line.Count - 1].Y);
            return before == CellTerrain.Cover || before == CellTerrain.Window;
        }

        /// <summary>Every check of a token that moved this round: careful ±0, normal −20, full −60 (p125).</summary>
        public static int MovePenalty(SessionToken token) =>
            GmArts.Find(token, TokenEffect.NoMove) != null ? 0 : token.Moving == Normal ? 20 : token.Moving == Full ? 60 : 0;

        /// <summary>Attacks on a token that made a full move this round are −20% (p125).</summary>
        public static int MovingTargetPenalty(SessionToken token) => token.Moving == Full ? 20 : 0;

        /// <summary>
        /// Moves a token. In round 0 (setting the table) it is simply placed. Once rounds run, the distance decides
        /// the move method - careful, normal or full by the token's move power - and a move past a full move is
        /// refused, as is ending on a wall or another token.
        /// </summary>
        public static GmSession MoveToken(GmSession session, string tokenId, int x, int y, int movePower)
        {
            var token = session.Token(tokenId);
            if (!session.Inside(x, y))
            {
                throw new ValidationException("That square is off the board.");
            }

            var ground = session.TerrainAt(x, y);
            if (ground == CellTerrain.Wall || ground == CellTerrain.Door || ground == CellTerrain.Window)
            {
                throw new ValidationException(ground == CellTerrain.Wall ? "That square is a wall."
                    : ground == CellTerrain.Door ? "That door is closed." : "Nobody stands in a window.");
            }

            if (session.TokenAt(x, y) != null)
            {
                throw new ValidationException("Another token stands there.");
            }

            var squares = Math.Abs(token.X - x) + Math.Abs(token.Y - y);
            if (session.Round == 0 || session.IsArea)
            {
                return session.Replace(token.With(x: x, y: y), new[]
                {
                    session.IsArea ? $"{token.Name} moves {squares} area square(s) ({squares * 100} m)." : $"{token.Name} is placed.",
                });
            }

            if (token.Out || token.Dazed)
            {
                throw new ValidationException($"{token.Name} cannot move.");
            }

            // several moves in one round are one move: their whole distance decides the method
            var total = token.Moved + squares;
            var method = total <= MoveSquares(session, movePower, MoveMethod.Careful) ? Careful
                : total <= MoveSquares(session, movePower, MoveMethod.Normal) ? Normal
                : total <= MoveSquares(session, movePower, MoveMethod.Full) ? Full
                : null;
            if (method == null)
            {
                throw new ValidationException(
                    $"Too far: {squares} squares{(token.Moved > 0 ? $" after {token.Moved} already" : "")}, a full move reaches {MoveSquares(session, movePower, MoveMethod.Full)}.");
            }

            // and it never counts as slower than it already was
            var order = MoveNames.ToList();
            var faster = order.IndexOf(token.Moving) > order.IndexOf(method) ? token.Moving : method;
            return session.Replace(token.With(x: x, y: y, moving: faster, moved: total),
                new[] { $"{token.Name} moves {squares} squares ({squares * session.Scale} m), a {faster} move." });
        }
        private static readonly Regex DiceExpression =
            new Regex(@"^\s*(\d{1,2})\s*[dD]\s*(\d{1,3})\s*([+-]\s*\d{1,3})?\s*$", RegexOptions.Compiled);

        private static readonly Regex CheckExpression =
            new Regex(@"^\s*1\s*[dD]\s*100\s*<=\s*(-?\d{1,3})\s*$", RegexOptions.Compiled);

        public static string Key(int x, int y) => x.ToString(CultureInfo.InvariantCulture) + "," + y.ToString(CultureInfo.InvariantCulture);

        public static (int X, int Y) Parse(string key)
        {
            var parts = (key ?? "").Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y))
            {
                throw new ValidationException($"Not a square: {key}.");
            }

            return (x, y);
        }

        // ---- distance and movement (p124-126) ----

        /// <summary>Squares between two tokens, counted without diagonals; the starting square is not counted.</summary>
        public static int Squares(SessionToken a, SessionToken b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

        public static int Meters(GmSession session, SessionToken a, SessionToken b) => Squares(a, b) * session.Scale;

        /// <summary>Shooting range band by distance: 0-5 m point blank, 6-25 close, 26-50 medium, 51-200 long; beyond is out of range.</summary>
        public static string Band(int meters) =>
            meters <= 5 ? "point_blank" : meters <= 25 ? "close" : meters <= 50 ? "medium" : meters <= 200 ? "long" : null;

        public static string BandName(string band)
        {
            switch (band)
            {
                case "point_blank": return "Point blank";
                case "close": return "Close";
                case "medium": return "Medium";
                case "long": return "Long";
                default: return "Out of range";
            }
        }

        /// <summary>Metres a token may move this round: careful = half (up), normal = move power, full = ×2 + 20.</summary>
        public static int MoveMeters(int movePower, MoveMethod method)
        {
            switch (method)
            {
                case MoveMethod.Careful: return (movePower + 1) / 2;
                case MoveMethod.Full: return movePower * 2 + 20;
                default: return movePower;
            }
        }

        public static int MoveSquares(GmSession session, int movePower, MoveMethod method) =>
            MoveMeters(movePower, method) / session.Scale;

        // ---- tokens ----

        /// <summary>A player character's token: their sheet's durability (scaled by how hurt they are), weapon and armor.</summary>
        public static SessionToken FromProfile(Profile profile, GearData gear, GundogFightNumbers rules, string tokenId,
            int x, int y)
        {
            var worn = profile.Loadout.Items.ToDictionary(item => item.Slot, item => item.ItemId);
            worn.TryGetValue(LoadoutSlots.Primary, out var weaponId);
            worn.TryGetValue(LoadoutSlots.Ammo, out var ammoId);
            gear.Weapons.TryGetValue(weaponId ?? "", out var weapon);
            AmmoStats ammo = null;
            if (weapon != null && ammoId != null)
            {
                gear.Ammo.TryGetValue(ammoId, out ammo);
            }

            var armorIds = profile.Loadout.Items
                .Where(item => item.Slot == LoadoutSlots.Armor || item.Slot == LoadoutSlots.Helmet)
                .Select(item => item.ItemId);
            var classes = gear.ArmorClasses(armorIds);
            var armorClass = Math.Max(classes.TryGetValue("thorax", out var thorax) ? thorax : 0,
                classes.TryGetValue("stomach", out var stomach) ? stomach : 0);
            var maxHealth = CharacterSheet.BodyPartMaxHealth.Sum(pair => pair.Value);
            var max = profile.Gundog.HasClass ? Math.Max(1, profile.Gundog.Durability) : rules.DurabilityFor(maxHealth);
            var current = profile.Status == CharacterSheet.Downed
                ? 0
                : Math.Max(1, (int)Math.Round(max * profile.Health / (double)maxHealth, MidpointRounding.ToEven));
            var weaponClass = weapon != null && ammo != null
                ? (rules.WeaponClasses.ContainsKey(weapon.WeaponClass ?? "") ? weapon.WeaponClass : rules.ScavWeapon.WeaponClass)
                : null;
            var capacity = Supplies.Magazine(weapon?.WeaponClass).Capacity;
            var carried = weaponClass == null ? 0 : Supplies.Rounds(profile, gear);
            var loaded = Math.Min(capacity, carried);
            return new SessionToken(tokenId, profile.DisplayName, SessionToken.Party, profile.ProfileId, 0,
                weaponClass, weaponClass == null ? null : ammo.Caliber, armorClass, x, y, current, max,
                unconscious: current <= 0, limited: weaponClass != null, rounds: loaded, reserve: carried - loaded,
                meds: Supplies.Meds(profile, gear));
        }

        /// <summary>An NPC token at a rulebook NPC level, with a weapon class, calibre and armor.</summary>
        public static SessionToken Npc(string tokenId, string name, int level, string weaponClass, string caliber,
            int armorClass, int durability, int x, int y, string side = SessionToken.Enemy) =>
            new SessionToken(tokenId, name, side, null, level, weaponClass, caliber, armorClass, x, y, durability,
                durability);

        /// <summary>An NPC from a game enemy (a scav or a gear.json mob), as the expedition fights would field it.</summary>
        public static SessionToken FromEnemy(Enemy enemy, GundogFightNumbers rules, string tokenId, int x, int y)
        {
            var weapon = rules.EnemyWeapon(enemy);
            return Npc(tokenId, enemy.Name, rules.EnemyLevel(enemy), weapon.WeaponClass, weapon.Caliber,
                enemy.ArmorClass, rules.DurabilityFor(enemy.Health), x, y);
        }

        // ---- what a token rolls ----

        /// <summary>The token's weapon skill (or Martial Arts bare-handed), after armor and condition minuses.</summary>
        public static (int Rate, int Level, string Skill) AttackSkill(SessionToken token, GundogSheet sheet,
            GundogFightNumbers rules)
        {
            var armor = rules.Armor(token.ArmorClass);
            var weapon = Weapon(token, rules);
            var skill = weapon?.Skill ?? "martial_arts";
            int rate;
            int level;
            if (sheet != null && sheet.HasClass)
            {
                rate = sheet.SkillValue(skill);
                level = sheet.SkillLevels[skill];
            }
            else
            {
                var npc = Npc(token, rules);
                rate = npc.Skill;
                level = npc.SkillLevel;
            }

            rate -= weapon == null ? armor.MeleePenalty : armor.ShootingPenalty;
            return (rate, level, skill);
        }

        /// <summary>
        /// The skill palette for a token: every skill for a classed character, otherwise what an NPC rolls
        /// (attack, Tactics, Toughness, Medicine). Rates include armor penalties on combat skills, not the condition minus.
        /// </summary>
        public static IReadOnlyList<PaletteEntry> Palette(SessionToken token, GundogSheet sheet, GundogFightNumbers rules)
        {
            var attack = AttackSkill(token, sheet, rules);
            var attackName = token.WeaponClass == null
                ? "Martial Arts (bare hands)"
                : $"{Gundog.FindSkill(attack.Skill)?.Name ?? attack.Skill} ({Gundog.WeaponChoiceName(token.WeaponClass)})";
            var entries = new List<PaletteEntry> { new PaletteEntry("ATTACK · " + attackName, attack.Rate, attack.Level) };
            if (sheet != null && sheet.HasClass)
            {
                entries.AddRange(Gundog.Skills.Select(skill =>
                    new PaletteEntry(skill.Name, sheet.SkillValue(skill.SkillId), sheet.SkillLevels[skill.SkillId])));
                return entries;
            }

            var npc = Npc(token, rules);
            entries.Add(new PaletteEntry("Tactics", npc.Tactics, 0));
            entries.Add(new PaletteEntry("Toughness", npc.Toughness, npc.ToughnessLevel));
            entries.Add(new PaletteEntry("Medicine", npc.Medicine, npc.MedicineLevel));
            return entries;
        }

        private static GundogNpc Npc(SessionToken token, GundogFightNumbers rules)
        {
            var level = token.NpcLevel > 0 ? token.NpcLevel : rules.UnsheetedLevel;
            var known = rules.NpcLevels.Keys.OrderBy(key => key).ToList();
            var nearest = known.OrderBy(key => Math.Abs(key - level)).First();
            return rules.NpcLevels[nearest];
        }

        private static (int Rate, int Level) Toughness(SessionToken token, GundogSheet sheet, GundogFightNumbers rules)
        {
            if (sheet != null && sheet.HasClass)
            {
                return (sheet.SkillValue("toughness"), sheet.SkillLevels["toughness"]);
            }

            var npc = Npc(token, rules);
            return (npc.Toughness, npc.ToughnessLevel);
        }

        private static (int Rate, int Level) Tactics(SessionToken token, GundogSheet sheet, GundogFightNumbers rules)
        {
            if (sheet != null && sheet.HasClass)
            {
                // 《Combat Sense》 (always on): Awareness instead, when it is better
                if (sheet.Arts.Any(pick => pick.ArtId == "assault-3") && sheet.SkillValue("awareness") > sheet.SkillValue("tactics"))
                {
                    return (sheet.SkillValue("awareness"), sheet.SkillLevels["awareness"]);
                }

                return (sheet.SkillValue("tactics"), sheet.SkillLevels["tactics"]);
            }

            return (Npc(token, rules).Tactics, 0);
        }

        private static GundogWeaponClass Weapon(SessionToken token, GundogFightNumbers rules) =>
            token.WeaponClass != null && rules.WeaponClasses.TryGetValue(token.WeaponClass, out var weapon) ? weapon : null;

        /// <summary>"Rifle 72% → 34: success, achievement 9" - one dual roll as the log writes it.</summary>
        public static string Describe(string who, string what, int rate, DualRoll roll)
        {
            var outcome = roll.Fumble ? "FUMBLE"
                : roll.Critical ? $"CRITICAL, achievement {roll.Achievement}"
                : roll.Success ? $"success, achievement {roll.Achievement}"
                : "failure";
            return $"{who}: {what} {rate}% → {roll.Percent:00}: {outcome}";
        }

        /// <summary>A skill check from the palette, with the token's condition minus and any GM modifier.</summary>
        public static (DualRoll Roll, string Line) Check(SessionToken token, PaletteEntry entry, int modifier,
            PythonRandom random)
        {
            var rate = entry.Rate - token.ConditionMinus - MovePenalty(token) + modifier;
            var roll = DualRoll.Roll(rate, entry.Level, random);
            return (roll, Describe(token.Name, entry.Label + Extras(token, modifier), rate, roll));
        }

        /// <summary>What changed a check's rate, for the log.</summary>
        public static string Extras(SessionToken token, int modifier) =>
            (modifier != 0 ? $" (mod {modifier:+0;-0})" : "") + (token.ConditionMinus > 0 ? $" (cond −{token.ConditionMinus})" : "")
                + (MovePenalty(token) > 0 ? $" ({token.Moving} move −{MovePenalty(token)})" : "");

        // ---- attacking (p140-147) ----

        /// <summary>
        /// One attack from <paramref name="attackerId"/> on <paramref name="targetId"/>, by the rulebook: range band
        /// from the squares between them, the weapon's band and fire-mode modifiers, −20% into cover, penetration
        /// against the armor value, damage less protection, and a damage-penalty roll at 10+. Bare hands strike only
        /// an adjacent token. The result is applied to the target and written to the log.
        /// </summary>
        public static GmSession Attack(GmSession session, string attackerId, string targetId,
            Func<SessionToken, GundogSheet> sheets, GundogFightNumbers rules, PythonRandom random, int modifier = 0)
        {
            var attacker = session.Token(attackerId);
            var target = session.Token(targetId);
            if (attacker.TokenId == target.TokenId)
            {
                throw new ValidationException("Pick another token as the target.");
            }

            if (attacker.Out)
            {
                throw new ValidationException($"{attacker.Name} cannot act.");
            }

            var lines = new List<string>();
            var meters = Meters(session, attacker, target);
            var skill = AttackSkill(attacker, sheets(attacker), rules);
            if (!LineOfSight(session, attacker, target))
            {
                throw new ValidationException($"A wall blocks the line between {attacker.Name} and {target.Name}.");
            }

            var cover = InCover(session, attacker, target) ? 20 : 0;
            var moving = MovePenalty(attacker) + MovingTargetPenalty(target);
            var arts = GmArts.AttackBonus(attacker, target);
            if (arts != 0)
            {
                modifier += arts;
                lines.Add($"  Arts: {arts:+0;-0}%.");
            }

            var weapon = Weapon(attacker, rules);
            if (weapon == null)
            {
                return Strike(session, attacker, target, skill, modifier - moving, sheets, rules, random, lines);
            }

            if (attacker.Limited && attacker.Rounds <= 0)
            {
                if (Squares(attacker, target) > 1)
                {
                    throw new ValidationException(attacker.Reserve > 0
                        ? $"{attacker.Name}'s weapon is empty: reload first."
                        : $"{attacker.Name} is out of ammunition.");
                }

                var hands = attacker.With(clearWeapon: true);
                return Strike(session, hands, target, AttackSkill(hands, sheets(attacker), rules), modifier - moving, sheets, rules, random, lines);
            }

            var band = Band(meters);
            var rangeMod = band == null ? null : weapon.Range[band];
            if (rangeMod == null)
            {
                throw new ValidationException(
                    $"{Gundog.WeaponChoiceName(attacker.WeaponClass)} cannot reach {meters} m ({BandName(band)}).");
            }

            var mode = rules.FireModes[weapon.Mode];
            var cartridge = rules.Cartridge(attacker.Caliber ?? "");
            var armor = rules.Armor(target.ArmorClass);
            lines.Add($"{attacker.Name} fires on {target.Name} at {meters} m ({BandName(band)}, {weapon.Mode})" +
                (cover > 0 ? ", target in cover" : "") +
                (MovePenalty(attacker) > 0 ? $", after a {attacker.Moving} move" : "") +
                (MovingTargetPenalty(target) > 0 ? ", target running" : "") + ".");
            int hits = 0, crits = 0, spent = 0;
            var penetrated = false;
            var perShot = Math.Max(1, Supplies.Magazine(attacker.WeaponClass).PerAction / mode.Shots.Count);
            foreach (var shot in mode.Shots)
            {
                if (attacker.Limited)
                {
                    if (spent >= attacker.Rounds)
                    {
                        lines.Add("  Click: the magazine is empty.");
                        break;
                    }

                    spent = Math.Min(attacker.Rounds, spent + perShot);
                }

                var rate = skill.Rate + rangeMod.Value + shot - attacker.ConditionMinus - cover - moving + modifier;
                DualRoll roll;
                (session, roll) = GmArts.Roll(session, attackerId, skill.Skill, rate, skill.Level, random, lines);
                lines.Add("  " + Describe(attacker.Name, "shot", rate + GmArts.Bonus(attacker, skill.Skill), roll));
                if (roll.Fumble)
                {
                    lines.Add("  Fumble: the rest of the burst is lost (roll SFT for what went wrong).");
                    break;
                }

                if (!roll.Success)
                {
                    continue;
                }

                hits++;
                if (roll.Critical)
                {
                    crits++;
                    penetrated = true;
                }
                else if (cartridge.Penetration + skill.Level + roll.Achievement >= armor.ArmorValue)
                {
                    penetrated = true;
                }
            }

            session = GmArts.Done(session, attackerId, skill.Skill);
            attacker = session.Token(attackerId);
            target = session.Token(targetId);
            if (attacker.Limited)
            {
                attacker = attacker.With(rounds: attacker.Rounds - spent, fired: attacker.Fired + spent);
                session = session.Replace(attacker);
                lines.Add($"  {spent} rounds fired, {attacker.Rounds} left in the weapon.");
            }

            if (hits == 0)
            {
                lines.Add("  No hits.");
                return session.Note(lines.ToArray());
            }

            var softened = penetrated ? GmArts.Find(target, TokenEffect.Soften) : null;
            if (softened != null)
            {
                target = GmArts.Drop(target, softened);
                lines.Add($"  [{softened.Name}] {target.Name} takes it as if it had not penetrated.");
            }

            var dice = penetrated && softened == null ? cartridge.Penetrating : cartridge.NonPenetrating;
            var rolled = dice.Roll(random) + (mode.HitBonus.TryGetValue(hits, out var bonus) ? bonus.Roll(random) : 0);
            for (var i = 0; i < crits; i++)
            {
                rolled += rules.CriticalBonus.Roll(random);
            }

            rolled += GmArts.Masters(attacker, sheets(attacker), random);
            var rifle = skill.Skill == "rifle" || skill.Skill == "sniping";
            var protection = armor.Protection;
            var pinhole = rifle && protection > 0 ? GmArts.Find(attacker, TokenEffect.Pinhole) : null;
            if (pinhole != null)
            {
                attacker = GmArts.Drop(attacker, pinhole);
                protection = 0;
                lines.Add($"  [{pinhole.Name}] the armor's protection does not count.");
            }

            lines.Add($"  {hits} hit(s), {(penetrated ? "penetrating" : "stopped by armor")}: {rolled} damage" +
                (protection > 0 ? $" − {protection} protection" : "") + ".");
            var maim = rifle && rolled - protection >= 10 ? GmArts.Find(attacker, TokenEffect.Maim) : null;
            if (maim != null)
            {
                attacker = GmArts.Drop(attacker, maim);
                lines.Add($"  [{maim.Name}] damage penalty −5.");
            }

            session = session.Replace(attacker);
            target = Land(target, rolled - protection, penetrated, mode.PenaltyRoll - (maim != null ? 5 : 0), 0, rules.ShootingPenalty,
                sheets(target), rules, random, lines);
            return session.Replace(target, lines);
        }

        private static GmSession Strike(GmSession session, SessionToken attacker, SessionToken target,
            (int Rate, int Level, string Skill) skill, int modifier, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random, List<string> lines)
        {
            if (Squares(attacker, target) > 1)
            {
                throw new ValidationException("Bare hands reach only an adjacent square.");
            }

            var rate = skill.Rate - attacker.ConditionMinus + modifier;
            lines.Add($"{attacker.Name} strikes {target.Name}.");
            var bonus = GmArts.Bonus(attacker, skill.Skill);
            DualRoll roll;
            (session, roll) = GmArts.Roll(session, attacker.TokenId, skill.Skill, rate, skill.Level, random, lines);
            session = GmArts.Done(session, attacker.TokenId, skill.Skill);
            lines.Add("  " + Describe(attacker.Name, "Martial Arts", rate + bonus, roll));
            if (!roll.Success)
            {
                return session.Note(lines.ToArray());
            }

            var armor = rules.Armor(target.ArmorClass);
            var tier = rules.Unarmed.FirstOrDefault(row => skill.Rate < row.BelowRate) ?? rules.Unarmed.Last();
            var penetrated = roll.Critical || skill.Level + roll.Achievement >= armor.ArmorValue;
            var softened = penetrated ? GmArts.Find(target, TokenEffect.Soften) : null;
            if (softened != null)
            {
                target = GmArts.Drop(target, softened);
                lines.Add($"  [{softened.Name}] {target.Name} takes it as if it had not penetrated.");
            }

            var rolled = (penetrated && softened == null ? tier.Penetrating : tier.NonPenetrating).Roll(random) + skill.Level
                + GmArts.Masters(attacker, sheets(attacker), random) + (roll.Critical ? rules.CriticalBonus.Roll(random) : 0);
            lines.Add($"  {(penetrated ? "Penetrating" : "Blunted")}: {rolled} damage" +
                (armor.Protection > 0 ? $" − {armor.Protection} protection" : "") + ".");
            target = Land(target, rolled - armor.Protection, penetrated, 0, tier.Shock, rules.MeleePenalty, null, rules,
                random, lines);
            return session.Replace(target, lines);
        }

        private static SessionToken Land(SessionToken target, int damage, bool penetrated, int penaltyRoll, int shock,
            IReadOnlyDictionary<int, GundogPenalty> table, GundogSheet targetSheet, GundogFightNumbers rules,
            PythonRandom random, List<string> lines)
        {
            if (damage <= 0)
            {
                lines.Add($"  {target.Name} takes nothing.");
                return target;
            }

            target = Hurt(target, damage, lines);
            target = target.With(shock: Math.Max(target.Shock, shock));
            if (damage < 10)
            {
                return target;
            }

            var roll = DualRoll.TwoD9(random) + (penetrated ? 0 : rules.NonPenetratingRoll) + penaltyRoll;
            return ApplyPenalty(target, roll, table, targetSheet, rules, random, lines);
        }

        /// <summary>Takes durability off; at 0 or below the token is knocked out.</summary>
        public static SessionToken Hurt(SessionToken token, int amount, List<string> lines)
        {
            var durability = token.Durability - amount;
            var after = token.With(durability: durability, lethalPassed: false,
                unconscious: token.Unconscious || durability <= 0);
            lines?.Add($"  {token.Name}: durability {token.Durability} → {durability}" + (durability <= 0 ? " (down)" : "") + ".");
            return after;
        }

        /// <summary>The damage-penalty table entry for <paramref name="roll"/>, applied to the token (p145).</summary>
        public static SessionToken ApplyPenalty(SessionToken target, int roll, IReadOnlyDictionary<int, GundogPenalty> table,
            GundogSheet targetSheet, GundogFightNumbers rules, PythonRandom random, List<string> lines)
        {
            lines.Add($"  Damage penalty roll: {roll}.");
            if (roll >= GundogFightNumbers.PenaltyNone)
            {
                lines.Add("  No further effect.");
                return target;
            }

            if (roll <= 0)
            {
                lines.Add($"  {target.Name} is killed outright.");
                return target.With(dead: true);
            }

            if (!table.TryGetValue(roll, out var row))
            {
                return target;
            }

            var effects = new List<string>();
            var extra = row.Extra.Count > 0 ? row.Extra.Roll(random) : 0;
            if (extra > 0)
            {
                effects.Add($"+{extra} damage");
            }

            var bleeds = target.Bleeds.ToList();
            if (row.Bleed.Count > 0)
            {
                bleeds.Add(row.Bleed.ToString());
                effects.Add("bleeding " + row.Bleed);
            }

            if (row.LightWound > target.LightWound)
            {
                effects.Add($"light wound −{row.LightWound}%");
            }

            if (row.SeriousWound > target.SeriousWound)
            {
                effects.Add($"serious wound −{row.SeriousWound}%");
            }

            if (row.Shock > target.Shock)
            {
                effects.Add($"shock −{row.Shock}%");
            }

            if (row.Drop)
            {
                effects.Add("drops what they hold");
            }

            if (row.Unstable)
            {
                effects.Add("acts last next round");
            }

            var after = target.With(lightWound: Math.Max(target.LightWound, row.LightWound),
                seriousWound: Math.Max(target.SeriousWound, row.SeriousWound), shock: Math.Max(target.Shock, row.Shock),
                bleeds: bleeds);
            lines.Add("  " + (effects.Count > 0 ? string.Join(", ", effects) : "no lasting effect") + ".");
            if (extra > 0)
            {
                after = Hurt(after, extra, lines);
            }

            if (row.Daze > 0 && !after.Out)
            {
                var toughness = Toughness(after, targetSheet, rules);
                var check = DualRoll.Roll(toughness.Rate, toughness.Level, random);
                lines.Add("  " + Describe(after.Name, $"Toughness vs daze {row.Daze}", toughness.Rate, check));
                if (check.Fumble)
                {
                    after = after.With(unconscious: true);
                    lines.Add($"  {after.Name} is knocked out.");
                }
                else if (!check.Success || check.Achievement < row.Daze)
                {
                    after = after.With(dazed: true);
                    lines.Add($"  {after.Name} is dazed.");
                }
            }

            return after;
        }

        /// <summary>Rolls a damage-penalty table on its own (the GM's SDPT/MDPT button) and reports the row.</summary>
        public static string RollPenaltyTable(string name, IReadOnlyDictionary<int, GundogPenalty> table, int modifier,
            PythonRandom random)
        {
            var roll = DualRoll.TwoD9(random) + modifier;
            var label = name + (modifier != 0 ? modifier.ToString("+0;-0", CultureInfo.InvariantCulture) : "");
            if (roll >= GundogFightNumbers.PenaltyNone)
            {
                return $"{label}: {roll} → no effect.";
            }

            if (roll <= 0)
            {
                return $"{label}: {roll} → killed outright.";
            }

            var row = table[roll];
            var parts = new List<string>();
            if (row.Extra.Count > 0)
            {
                parts.Add("+" + row.Extra + " damage");
            }

            if (row.LightWound > 0)
            {
                parts.Add($"light wound −{row.LightWound}%");
            }

            if (row.SeriousWound > 0)
            {
                parts.Add($"serious wound −{row.SeriousWound}%");
            }

            if (row.Shock > 0)
            {
                parts.Add($"shock −{row.Shock}%");
            }

            if (row.Bleed.Count > 0)
            {
                parts.Add("bleeding " + row.Bleed);
            }

            if (row.Daze > 0)
            {
                parts.Add($"Toughness check, dazed under {row.Daze}");
            }

            if (row.Unstable)
            {
                parts.Add("acts last");
            }

            if (row.Drop)
            {
                parts.Add("drops weapon");
            }

            return $"{label}: {roll} → " + (parts.Count > 0 ? string.Join(", ", parts) : "no effect") + ".";
        }

        // ---- the round (p134-136) ----

        /// <summary>
        /// Starts the next round: everyone's penalty check (lethal check at durability −1 or less, a Toughness roll to
        /// shake off a daze, bleeding), and last round's light wound and shock wear off.
        /// </summary>
        public static GmSession NextRound(GmSession session, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random)
        {
            var round = session.Round + 1;
            var lines = new List<string> { $"— Round {round} ({round * rules.RoundSeconds} s) —" };
            var tokens = new List<SessionToken>();
            foreach (var token in session.Tokens)
            {
                var body = token.With(lightWound: 0, shock: 0, moving: Still, actionsLeft: 1, acted: false, moved: 0,
                    effects: GmArts.Lasting(token));
                if (body.Dead)
                {
                    tokens.Add(body);
                    continue;
                }

                if (body.Durability <= -1 && !body.LethalPassed)
                {
                    var lethal = DualRoll.TwoD9(random);
                    if (lethal >= -body.Durability)
                    {
                        lines.Add($"{body.Name}: lethal check {lethal} vs {-body.Durability}, survives.");
                        body = body.With(lethalPassed: true);
                    }
                    else
                    {
                        lines.Add($"{body.Name}: lethal check {lethal} vs {-body.Durability}, dies.");
                        tokens.Add(body.With(dead: true));
                        continue;
                    }
                }

                if (body.Dazed && !body.Unconscious)
                {
                    var toughness = Toughness(body, sheets(body), rules);
                    var check = DualRoll.Roll(toughness.Rate, toughness.Level, random);
                    lines.Add(Describe(body.Name, "Toughness to clear daze", toughness.Rate, check));
                    if (check.Success)
                    {
                        body = body.With(dazed: false);
                    }
                }

                var bled = body.Bleeds.Sum(dice => Math.Max(0, GundogDice.Parse(dice).Roll(random)));
                if (bled > 0)
                {
                    lines.Add($"{body.Name} bleeds {bled}.");
                    body = Hurt(body, bled, lines);
                }

                tokens.Add(body);
            }

            return session.With(tokens: tokens, round: round, log: session.Log.Concat(lines), order: Enumerable.Empty<string>());
        }

        /// <summary>
        /// The order both sides act in: the side that won the tactics check first, then by Tactics success rate,
        /// its level, and a 1D9 (p135).
        /// </summary>
        private static GmSession Ordered(GmSession session, string first, List<string> lines,
            Func<SessionToken, GundogSheet> sheets, GundogFightNumbers rules, PythonRandom random)
        {
            var order = session.Tokens.Where(token => !token.Out)
                .Select(token => (Token: token, Tactics: Tactics(token, sheets(token), rules), Die: random.RandRange(9)))
                .OrderBy(entry => entry.Token.Side == first ? 0 : 1).ThenByDescending(entry => entry.Tactics.Rate)
                .ThenByDescending(entry => entry.Tactics.Level).ThenByDescending(entry => entry.Die)
                .Select(entry => entry.Token).ToList();
            lines.Add("  Order: " + string.Join(", ", order.Select(token => token.Name)) + ".");
            return session.With(order: order.Select(token => token.TokenId), log: session.Log.Concat(lines));
        }

        /// <summary>The tactics check: each side's best tactician rolls Tactics; the higher achievement acts first.</summary>
        public static GmSession Initiative(GmSession session, Func<SessionToken, GundogSheet> sheets,
            GundogFightNumbers rules, PythonRandom random)
        {
            SessionToken Leader(string side) => session.Tokens.Where(token => token.Side == side && !token.Out)
                .OrderByDescending(token => Tactics(token, sheets(token), rules).Rate).FirstOrDefault();

            var ours = Leader(SessionToken.Party);
            var theirs = Leader(SessionToken.Enemy);
            if (ours == null || theirs == null)
            {
                throw new ValidationException("Both sides need someone able to act.");
            }

            var lines = new List<string> { "Tactics check:" };
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var a = Tactics(ours, sheets(ours), rules);
                var b = Tactics(theirs, sheets(theirs), rules);
                DualRoll rollA, rollB;
                (session, rollA) = GmArts.Roll(session, ours.TokenId, "tactics", a.Rate, a.Level, random, lines);
                (session, rollB) = GmArts.Roll(session, theirs.TokenId, "tactics", b.Rate, b.Level, random, lines);
                a.Rate += GmArts.Bonus(ours, "tactics");
                b.Rate += GmArts.Bonus(theirs, "tactics");
                lines.Add("  " + Describe(ours.Name, "Tactics", a.Rate, rollA));
                lines.Add("  " + Describe(theirs.Name, "Tactics", b.Rate, rollB));
                if (rollA.Achievement != rollB.Achievement)
                {
                    lines.Add(rollA.Achievement > rollB.Achievement ? "  The party acts first." : "  The enemy acts first.");
                    return Ordered(session, rollA.Achievement > rollB.Achievement ? SessionToken.Party : SessionToken.Enemy,
                        lines, sheets, rules, random);
                }

                lines.Add("  Tie, roll again.");
            }

            lines.Add("  Still tied: the party acts first.");
            return Ordered(session, SessionToken.Party, lines, sheets, rules, random);
        }

        // ---- free dice ----

        /// <summary>
        /// "2D6+3", "1D9", "1D100" or a check "1D100&lt;=60" (a dual roll). Returns the log line; throws on anything else.
        /// </summary>
        public static string Roll(string expression, PythonRandom random)
        {
            var check = CheckExpression.Match(expression ?? "");
            if (check.Success)
            {
                var rate = int.Parse(check.Groups[1].Value, CultureInfo.InvariantCulture);
                return Describe("Dice", "1D100<=" + rate, rate, DualRoll.Roll(rate, 0, random));
            }

            var dice = DiceExpression.Match(expression ?? "");
            if (!dice.Success)
            {
                throw new ValidationException("Dice look like 2D6+3, 1D9, 1D100 or 1D100<=60.");
            }

            var count = int.Parse(dice.Groups[1].Value, CultureInfo.InvariantCulture);
            var sides = int.Parse(dice.Groups[2].Value, CultureInfo.InvariantCulture);
            var plus = dice.Groups[3].Success ? int.Parse(dice.Groups[3].Value.Replace(" ", ""), CultureInfo.InvariantCulture) : 0;
            if (count < 1 || count > 20 || sides < 2 || sides > 100)
            {
                throw new ValidationException("1-20 dice of 2-100 sides.");
            }

            // D9 is the book's: a ten-sided die read 0-9.
            var faces = new List<int>();
            for (var i = 0; i < count; i++)
            {
                faces.Add(sides == 9 ? random.RandInt(0, 9) : random.RandInt(1, sides));
            }

            var total = faces.Sum() + plus;
            return $"Dice: {expression.Trim().ToUpperInvariant()} → [{string.Join(", ", faces)}]" +
                (plus != 0 ? " " + plus.ToString("+0;-0", CultureInfo.InvariantCulture) : "") + $" = {total}";
        }

        // ---- settling ----

        /// <summary>
        /// Writes a player character's token back onto their profile at the end of the session: health from the
        /// token's durability, bleeding as a condition, the status the GM chooses (active brings a downed character
        /// back with at least 1 in head and thorax; downed leaves the thorax at 0), and XP and roubles awarded.
        /// </summary>
        public static Profile Settle(Profile profile, SessionToken token, string status, int xp, int roubles,
            IEnumerable<string> itemIds = null, IReadOnlyDictionary<string, ItemDefinition> catalog = null,
            GearData gear = null)
        {
            var settled = SettleBody(profile, token, status, xp, roubles);
            if (gear != null)
            {
                settled = Supplies.Consume(settled, gear, token.Fired, token.Meds); // what was used up here is gone
            }

            var stash = settled.Stash;
            foreach (var itemId in itemIds ?? Enumerable.Empty<string>())
            {
                if (catalog == null || !catalog.ContainsKey(itemId))
                {
                    throw new ValidationException($"Unknown item: {itemId}.");
                }

                var spot = PlacementRules.FirstFit(stash, catalog, itemId)
                    ?? throw new ValidationException($"{profile.DisplayName}'s stash has no room for {catalog[itemId].Name}.");
                stash = stash.With(stash.Stash.Concat(new[]
                {
                    ItemInstance.Create(Guid.NewGuid().ToString("N"), itemId, spot.X, spot.Y, spot.Rotation),
                }));
            }

            return stash == settled.Stash ? settled : settled.With(stash: stash);
        }

        private static Profile SettleBody(Profile profile, SessionToken token, string status, int xp, int roubles)
        {
            if (status != CharacterSheet.Active && status != CharacterSheet.Downed)
            {
                throw new ValidationException("Settle a character as active or downed.");
            }

            if (xp < 0 || roubles < 0)
            {
                throw new ValidationException("Awards cannot be negative.");
            }

            var max = CharacterSheet.BodyPartMaxHealth.ToDictionary(pair => pair.Key, pair => pair.Value);
            var maxHealth = max.Values.Sum();
            var active = status == CharacterSheet.Active;
            var target = token.Dead || token.Durability <= 0
                ? 0
                : (int)Math.Round(maxHealth * token.Durability / (double)token.MaxDurability, MidpointRounding.ToEven);
            var parts = profile.BodyParts.ToDictionary(pair => pair.Key, pair => pair.Value);
            var current = parts.Values.Sum();
            if (target < current)
            {
                Take(parts, current - target, keepVital: active);
            }
            else if (target > current)
            {
                Give(parts, max, target - current);
            }

            if (active)
            {
                parts["head"] = Math.Max(1, parts["head"]);
                parts["thorax"] = Math.Max(1, parts["thorax"]);
            }
            else
            {
                parts["thorax"] = 0;
            }

            var conditions = profile.Conditions.ToDictionary(pair => pair.Key, pair => pair.Value);
            if (token.Bleeds.Count > 0 && !token.Dead)
            {
                var heavy = token.Bleeds.Any(dice => GundogDice.Parse(dice).Count >= 2);
                var existing = new List<string>(conditions.TryGetValue("thorax", out var list) ? list : new string[0]);
                if (!existing.Contains("heavy_bleed"))
                {
                    existing.Remove("light_bleed");
                    existing.Add(heavy ? "heavy_bleed" : "light_bleed");
                }

                conditions["thorax"] = existing.OrderBy(name => name, StringComparer.Ordinal).ToList();
            }

            var money = (int)Math.Min(CoreLimits.MaxMoney, (long)profile.Money + roubles);
            return profile.With(status: status, bodyParts: parts, conditions: conditions, money: money,
                gundog: GundogGrowth.Award(profile.Gundog, xp));
        }

        private static void Take(Dictionary<string, int> parts, int amount, bool keepVital)
        {
            var total = parts.Values.Sum();
            var left = amount;
            for (var pass = 0; pass < 2 && left > 0 && total > 0; pass++)
            {
                foreach (var name in parts.Keys.ToList())
                {
                    var floor = keepVital && (name == "head" || name == "thorax") ? 1 : 0;
                    var want = pass == 0 ? (int)Math.Round(amount * parts[name] / (double)total, MidpointRounding.ToEven) : left;
                    var taken = Math.Min(Math.Min(want, left), Math.Max(0, parts[name] - floor));
                    parts[name] -= taken;
                    left -= taken;
                }
            }
        }

        private static void Give(Dictionary<string, int> parts, IReadOnlyDictionary<string, int> max, int amount)
        {
            var left = amount;
            foreach (var name in parts.Keys.ToList())
            {
                var given = Math.Min(max[name] - parts[name], left);
                parts[name] += given;
                left -= given;
            }
        }
    }
}
