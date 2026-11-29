using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;
using Safehouse.Data;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The SESSION screen: a GM-run Gundog Revised table on one screen. The GM opens or starts a session, puts
    /// player characters and NPCs on a point map (2 m squares, walls and cover), moves them, rolls their checks from
    /// a skill palette, resolves attacks by the rulebook (<see cref="GmRules"/>), runs the rounds, and at the end
    /// settles the session back onto the characters - which is how a downed character comes back.
    /// </summary>
    [UnityEngine.RequireComponent(typeof(UIDocument))]
    public sealed class SessionScreenController : UnityEngine.MonoBehaviour
    {
        private enum Tool
        {
            Move,
            Target,
            Wall,
            Cover,
            Erase,
        }

        private static readonly (string Name, int Level)[] NpcPresets =
        {
            ("Scav", 2), ("Guard", 3), ("Raider", 3), ("Boss", 4),
        };

        private VisualElement _root;
        private ScrollView _left;
        private VisualElement _tools;
        private VisualElement _board;
        private ScrollView _log;
        private ScrollView _right;
        private Label _rightTitle;
        private Label _round;
        private Label _message;

        private GmSession _session;
        private string _selectedId;
        private string _targetId;
        private Tool _tool = Tool.Move;
        private bool _settling;
        private int _modifier;
        private string _dice = "2D6";
        private string _title = "New session";
        private readonly PythonRandom _random = PythonRandom.Create();
        private readonly Dictionary<string, Profile> _profiles = new Dictionary<string, Profile>();
        private readonly Dictionary<string, (string Status, int Xp, int Roubles)> _settle =
            new Dictionary<string, (string Status, int Xp, int Roubles)>();

        private static GearData _gear;
        private static CombatNumbers _combat;

        private static GearData Gear => _gear ?? (_gear = GearLoader.Load(CatalogLoader.Load()));
        private static CombatNumbers Combat => _combat ?? (_combat = CombatLoader.Load());
        private static GundogFightNumbers Rules => Combat.Rulebook;

        private static CharacterSession Session => GearScreenController.Current?.Session;

        private void OnEnable()
        {
            _root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(_root);
            _left = _root.Q<ScrollView>("session-left");
            _tools = _root.Q<VisualElement>("session-tools");
            _board = _root.Q<VisualElement>("session-board");
            _log = _root.Q<ScrollView>("session-log");
            _right = _root.Q<ScrollView>("session-right");
            _rightTitle = _root.Q<Label>("session-right-title");
            _round = _root.Q<Label>("session-round");
            _message = _root.Q<Label>("session-message");
            _root.Q<Button>("navtab-character").clicked += () => ScreenNavigator.Go("character");
            _root.Q<Button>("navtab-gear").clicked += () => ScreenNavigator.Go("gear");
            _root.Q<Button>("navtab-hideout").clicked += () => ScreenNavigator.Go("hideout");
            _root.Q<Button>("navtab-traders").clicked += () => ScreenNavigator.Go("traders");
            _root.Q<Button>("navtab-scavenge").clicked += () => ScreenNavigator.Go("scavenge");
            _root.Q<Button>("navtab-quests").clicked += () => ScreenNavigator.Go("quests");
            _root.Q<Button>("navtab-settings").clicked += () => ScreenNavigator.Go("settings");
            ScreenNavigator.Register("session", Show, Hide);
            Hide();
        }

        private void OnDisable() => ScreenNavigator.Unregister("session");

        private void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            LoadProfiles();
            Render();
        }

        private void Hide() => _root.style.display = DisplayStyle.None;

        // ---- data ----

        private static GmSessionRepository Repository =>
            Session?.Repository == null ? null : new GmSessionRepository(Session.Repository.DataFolder);

        private void LoadProfiles()
        {
            _profiles.Clear();
            if (Session == null)
            {
                return;
            }

            foreach (var profile in Session.Characters())
            {
                _profiles[profile.ProfileId] = profile;
            }
        }

        private GundogSheet SheetOf(SessionToken token) =>
            token.ProfileId != null && _profiles.TryGetValue(token.ProfileId, out var profile) ? profile.Gundog : null;

        private static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>Applies a change to the session and saves it; a refused change shows why and changes nothing.</summary>
        private void Change(Func<GmSession, GmSession> change)
        {
            if (_session == null)
            {
                return;
            }

            try
            {
                if (_session.Closed)
                {
                    throw new ValidationException("This session is settled and read-only.");
                }

                var next = change(_session);
                Repository?.Save(next);
                _session = next;
                Say("");
            }
            catch (Exception error) when (error is ValidationException || error is StorageException)
            {
                Say(error.Message, bad: true);
            }

            Render();
        }

        private void Say(string text, bool bad = false)
        {
            _message.text = text;
            _message.EnableInClassList("sheet-message-bad", bad);
        }

        // ---- drawing ----

        private void Render()
        {
            RenderLeft();
            RenderTools();
            RenderBoard();
            RenderLog();
            RenderRight();
            _round.text = _session == null ? "" : _session.Closed ? "SETTLED" : $"ROUND {_session.Round}";
        }

        // ---- left: sessions and tokens ----

        private void RenderLeft()
        {
            _left.Clear();
            if (Session == null || !Session.Saves)
            {
                _left.Add(Muted("Open a save folder on the GEAR screen first."));
                return;
            }

            _left.Add(Caption("SESSION"));
            var sessions = Repository.List();
            if (sessions.Count > 0)
            {
                if (_session == null)
                {
                    _session = sessions[0];
                }

                var names = sessions.Select(entry => (entry.Closed ? "[settled] " : "") + entry.Title).ToList();
                var index = sessions.ToList().FindIndex(entry => entry.SessionId == _session.SessionId);
                var picker = new DropdownField(names, Math.Max(0, index));
                picker.AddToClassList("sheet-dropdown");
                picker.style.width = StyleKeyword.Auto;
                picker.RegisterValueChangedCallback(_ =>
                {
                    _session = sessions[Math.Max(0, picker.index)];
                    _selectedId = _targetId = null;
                    _settling = false;
                    Render();
                });
                _left.Add(picker);
            }

            var create = Row();
            create.style.marginTop = 6;
            var title = new TextField { value = _title, maxLength = 60 };
            title.AddToClassList("sheet-input");
            title.style.flexGrow = 1;
            title.RegisterValueChangedCallback(change => _title = change.newValue);
            create.Add(title);
            create.Add(Small("NEW", () =>
            {
                try
                {
                    var made = GmSession.Create(NewId(), string.IsNullOrWhiteSpace(_title) ? "Session" : _title.Trim());
                    Repository.Save(made);
                    _session = made;
                    _selectedId = _targetId = null;
                    _settling = false;
                    Say("");
                }
                catch (Exception error) when (error is ValidationException || error is StorageException)
                {
                    Say(error.Message, bad: true);
                }

                Render();
            }, primary: true));
            _left.Add(create);

            if (_session == null)
            {
                _left.Add(Muted("Start a session to set the table."));
                return;
            }

            _left.Add(Caption("TOKENS"));
            foreach (var token in _session.Tokens.OrderBy(token => token.Side).ThenBy(token => token.Name))
            {
                _left.Add(TokenCard(token));
            }

            if (_session.Closed)
            {
                return;
            }

            _left.Add(Caption("ADD A CHARACTER"));
            var free = _profiles.Values.Where(profile => _session.Tokens.All(token => token.ProfileId != profile.ProfileId))
                .OrderBy(profile => profile.DisplayName).ToList();
            if (free.Count == 0)
            {
                _left.Add(Muted("Every character is on the table."));
            }
            else
            {
                var pcRow = Row();
                var pcs = new DropdownField(free.Select(profile =>
                    profile.DisplayName + (profile.Status == CharacterSheet.Downed ? " (down)" : "")).ToList(), 0);
                pcs.AddToClassList("sheet-dropdown");
                pcs.style.width = 190;
                pcRow.Add(pcs);
                pcRow.Add(Small("ADD", () => Change(session =>
                {
                    var profile = free[Math.Max(0, pcs.index)];
                    var (x, y) = FreeSquare(session, left: true);
                    var token = GmRules.FromProfile(profile, Gear, Rules, NewId(), x, y);
                    return session.With(tokens: session.Tokens.Concat(new[] { token }),
                        log: session.Log.Concat(new[] { $"{token.Name} joins the table." }));
                })));
                _left.Add(pcRow);
            }

            _left.Add(Caption("ADD AN NPC"));
            var npcRow = Row();
            var presets = new DropdownField(NpcPresets.Select(preset => $"{preset.Name} (Lv{preset.Level})")
                .Concat(Gear.Mobs.Values.OrderBy(mob => mob.Name).Select(mob => mob.Name)).ToList(), 0);
            presets.AddToClassList("sheet-dropdown");
            presets.style.width = 190;
            npcRow.Add(presets);
            npcRow.Add(Small("ADD", () => Change(session => session.With(
                tokens: session.Tokens.Concat(new[] { MakeNpc(session, Math.Max(0, presets.index)) }),
                log: session.Log.Concat(new[] { $"{presets.value} enters." })))));
            _left.Add(npcRow);
        }

        private static SessionToken MakeNpc(GmSession session, int index)
        {
            var (x, y) = FreeSquare(session, left: false);
            var count = session.Tokens.Count(token => !token.IsPc) + 1;
            if (index < NpcPresets.Length)
            {
                var preset = NpcPresets[index];
                var weapon = Rules.MobWeapons.Count > 0
                    ? Rules.MobWeapons[Math.Min(Rules.MobWeapons.Count - 1, Math.Max(0, preset.Level - 2))]
                    : Rules.ScavWeapon;
                var durability = Rules.DurabilityFor(preset.Level >= 4 ? 700 : preset.Level == 3 ? 450 : 300);
                return GmRules.Npc(NewId(), $"{preset.Name} {count}", preset.Level, weapon.WeaponClass, weapon.Caliber,
                    Math.Min(6, preset.Level), durability, x, y);
            }

            var enemy = Enemy.FromMob(Gear.Mobs.Values.OrderBy(entry => entry.Name).ElementAt(index - NpcPresets.Length));
            return GmRules.FromEnemy(enemy, Rules, NewId(), x, y);
        }

        /// <summary>The first open square near the left (party) or right (enemy) edge.</summary>
        private static (int X, int Y) FreeSquare(GmSession session, bool left)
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

        private VisualElement TokenCard(SessionToken token)
        {
            var card = new Button(() =>
            {
                _selectedId = token.TokenId;
                Render();
            });
            card.AddToClassList("token-card");
            card.EnableInClassList("token-card-on", token.TokenId == _selectedId);
            card.EnableInClassList("token-card-target", token.TokenId == _targetId);
            var top = Row();
            var dot = new VisualElement();
            dot.AddToClassList("token-dot");
            dot.AddToClassList(token.Side == SessionToken.Party ? "token-party" : "token-enemy");
            top.Add(dot);
            top.Add(Tag(token.Name.ToUpperInvariant(), "token-card-name"));
            top.Add(new VisualElement { style = { flexGrow = 1 } });
            top.Add(Tag(State(token), token.Out ? "text-danger" : "text-label"));
            card.Add(top);
            card.Add(Bar(token));
            return card;
        }

        private static string State(SessionToken token) =>
            token.Dead ? "DEAD" : token.Unconscious ? "DOWN" : token.Dazed ? "DAZED"
            : $"{token.Durability}/{token.MaxDurability}";

        private static VisualElement Bar(SessionToken token)
        {
            var track = new VisualElement();
            track.AddToClassList("token-bar");
            var fill = new VisualElement();
            fill.AddToClassList("token-bar-fill");
            var ratio = Math.Max(0f, Math.Min(1f, token.Durability / (float)token.MaxDurability));
            fill.style.width = new Length(ratio * 100f, LengthUnit.Percent);
            fill.EnableInClassList("token-bar-low", ratio <= 0.5f);
            track.Add(fill);
            return track;
        }

        // ---- centre: tools, board, log ----

        private void RenderTools()
        {
            _tools.Clear();
            if (_session == null || _session.Closed)
            {
                return;
            }

            foreach (Tool tool in Enum.GetValues(typeof(Tool)))
            {
                var chosen = tool;
                _tools.Add(Small(tool.ToString().ToUpperInvariant(), () =>
                {
                    _tool = chosen;
                    Render();
                }, primary: _tool == tool));
            }

            _tools.Add(new VisualElement { style = { flexGrow = 1 } });
            _tools.Add(Small("INITIATIVE", () => Change(session => GmRules.Initiative(session, SheetOf, Rules, _random))));
            _tools.Add(Small("NEXT ROUND", () => Change(session => GmRules.NextRound(session, SheetOf, Rules, _random)),
                primary: true));
        }

        private void RenderBoard()
        {
            _board.Clear();
            if (_session == null)
            {
                return;
            }

            var size = Math.Max(14, Math.Min(680 / _session.Width, 460 / _session.Height));
            _board.style.width = size * _session.Width;
            _board.style.height = size * _session.Height;
            var selected = _selectedId == null ? null : _session.Tokens.FirstOrDefault(token => token.TokenId == _selectedId);
            var reach = selected == null ? (Normal: 0, Full: 0) : Move(selected);
            for (var y = 0; y < _session.Height; y++)
            {
                for (var x = 0; x < _session.Width; x++)
                {
                    var cx = x;
                    var cy = y;
                    var cell = new VisualElement();
                    cell.AddToClassList("board-cell");
                    var terrain = _session.TerrainAt(x, y);
                    cell.EnableInClassList("board-wall", terrain == CellTerrain.Wall);
                    cell.EnableInClassList("board-cover", terrain == CellTerrain.Cover);
                    cell.style.left = x * size;
                    cell.style.top = y * size;
                    cell.style.width = size;
                    cell.style.height = size;
                    if (selected != null && _tool == Tool.Move && !selected.Out)
                    {
                        var squares = Math.Abs(selected.X - x) + Math.Abs(selected.Y - y);
                        cell.EnableInClassList("board-reach", squares > 0 && squares <= reach.Normal);
                        cell.EnableInClassList("board-reach-far", squares > reach.Normal && squares <= reach.Full);
                    }

                    cell.RegisterCallback<ClickEvent>(_ => ClickCell(cx, cy));
                    _board.Add(cell);
                }
            }

            foreach (var token in _session.Tokens)
            {
                var piece = new VisualElement { pickingMode = PickingMode.Ignore };
                piece.AddToClassList("board-token");
                piece.AddToClassList(token.Side == SessionToken.Party ? "token-party" : "token-enemy");
                piece.EnableInClassList("board-token-on", token.TokenId == _selectedId);
                piece.EnableInClassList("board-token-target", token.TokenId == _targetId);
                piece.EnableInClassList("board-token-out", token.Out);
                var inset = Math.Max(2, size / 10);
                var radius = new StyleLength((size - inset * 2) / 2f);
                piece.style.left = token.X * size + inset;
                piece.style.top = token.Y * size + inset;
                piece.style.width = size - inset * 2;
                piece.style.height = size - inset * 2;
                piece.style.borderTopLeftRadius = radius;
                piece.style.borderTopRightRadius = radius;
                piece.style.borderBottomLeftRadius = radius;
                piece.style.borderBottomRightRadius = radius;
                var initials = new Label(Initials(token.Name)) { pickingMode = PickingMode.Ignore };
                initials.AddToClassList("board-token-label");
                initials.style.fontSize = Math.Max(8, size / 3);
                piece.Add(initials);
                _board.Add(piece);
            }
        }

        /// <summary>Squares a token can cover at a normal move and at a full move (move power = AGI + Athletics LV).</summary>
        private (int Normal, int Full) Move(SessionToken token)
        {
            var sheet = SheetOf(token);
            var power = sheet != null && sheet.HasClass ? sheet.Movement : 8;
            return (GmRules.MoveSquares(_session, power, MoveMethod.Normal),
                GmRules.MoveSquares(_session, power, MoveMethod.Full));
        }

        private void ClickCell(int x, int y)
        {
            if (_session == null)
            {
                return;
            }

            var occupant = _session.TokenAt(x, y);
            switch (_tool)
            {
                case Tool.Wall:
                case Tool.Cover:
                case Tool.Erase:
                    if (occupant != null)
                    {
                        Say("A token stands there.", bad: true);
                        return;
                    }

                    var kind = _tool == Tool.Wall ? CellTerrain.Wall : _tool == Tool.Cover ? CellTerrain.Cover : CellTerrain.Open;
                    Change(session =>
                    {
                        var terrain = session.Terrain.ToDictionary(pair => pair.Key, pair => pair.Value);
                        var key = GmRules.Key(x, y);
                        if (kind == CellTerrain.Open || (terrain.TryGetValue(key, out var existing) && existing == kind))
                        {
                            terrain.Remove(key);
                        }
                        else
                        {
                            terrain[key] = kind;
                        }

                        return session.With(terrain: terrain);
                    });
                    return;
                case Tool.Target:
                    if (occupant != null)
                    {
                        _targetId = occupant.TokenId == _selectedId ? null : occupant.TokenId;
                        Render();
                    }

                    return;
                default:
                    if (occupant != null)
                    {
                        _selectedId = occupant.TokenId;
                        Render();
                        return;
                    }

                    if (_selectedId == null)
                    {
                        return;
                    }

                    if (_session.TerrainAt(x, y) == CellTerrain.Wall)
                    {
                        Say("That square is a wall.", bad: true);
                        return;
                    }

                    var mover = _session.Token(_selectedId);
                    var squares = Math.Abs(mover.X - x) + Math.Abs(mover.Y - y);
                    var reach = Move(mover);
                    var how = squares <= reach.Normal ? "a normal move" : squares <= reach.Full ? "a full move" : "beyond a full move";
                    Change(session => session.Replace(mover.With(x: x, y: y),
                        new[] { $"{mover.Name} moves {squares} squares ({squares * session.Scale} m, {how})." }));
                    return;
            }
        }

        private void RenderLog()
        {
            _log.Clear();
            if (_session == null)
            {
                return;
            }

            foreach (var line in _session.Log.Skip(Math.Max(0, _session.Log.Count - 80)))
            {
                var label = new Label(line);
                label.AddToClassList("session-log-line");
                label.EnableInClassList("session-log-head", line.StartsWith("—", StringComparison.Ordinal));
                _log.Add(label);
            }

            _log.schedule.Execute(() => _log.scrollOffset = new UnityEngine.Vector2(0, float.MaxValue));
        }

        // ---- right: the selected token ----

        private void RenderRight()
        {
            _right.Clear();
            if (_session == null)
            {
                _rightTitle.text = "TOKEN";
                return;
            }

            if (_settling || _session.Closed)
            {
                RenderSettle();
                return;
            }

            var token = _selectedId == null ? null : _session.Tokens.FirstOrDefault(entry => entry.TokenId == _selectedId);
            if (token == null)
            {
                _rightTitle.text = "TABLE";
                _right.Add(Muted("Click a token on the board or in the list. MOVE moves the selected token; TARGET " +
                    "picks who it attacks; WALL / COVER paint the map (cover is −20% to hit)."));
                RenderDice();
                _right.Add(Caption("END OF SESSION"));
                _right.Add(Small("SETTLE THE SESSION", () =>
                {
                    _settling = true;
                    Render();
                }, primary: true));
                return;
            }

            _rightTitle.text = token.Name.ToUpperInvariant();
            var sheet = SheetOf(token);
            _right.Add(Muted((token.IsPc ? "Player character" : $"NPC level {token.NpcLevel}") + "  ·  " +
                (token.WeaponClass == null ? "bare hands" : Gundog.WeaponChoiceName(token.WeaponClass) + " " + (token.Caliber ?? "")) +
                $"  ·  armor class {token.ArmorClass}"));

            var durability = Row();
            durability.Add(Tag($"DURABILITY {token.Durability}/{token.MaxDurability}", "token-card-name"));
            durability.Add(new VisualElement { style = { flexGrow = 1 } });
            foreach (var step in new[] { -5, -1, 1, 5 })
            {
                var amount = step;
                durability.Add(Step(step > 0 ? "+" + step : step.ToString(), () => Change(session =>
                {
                    var next = Math.Min(token.MaxDurability, token.Durability + amount);
                    return session.Replace(token.With(durability: next, unconscious: next <= 0 || token.Unconscious && amount < 0),
                        new[] { $"GM: {token.Name} durability {token.Durability} → {next}." });
                })));
            }

            _right.Add(durability);
            _right.Add(Bar(token));
            var conditions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 6 } };
            conditions.Add(Flag("DAZED", token.Dazed, () => token.With(dazed: !token.Dazed)));
            conditions.Add(Flag("DOWN", token.Unconscious, () => token.With(unconscious: !token.Unconscious)));
            conditions.Add(Flag("DEAD", token.Dead, () => token.With(dead: !token.Dead)));
            conditions.Add(Flag($"BLEED ×{token.Bleeds.Count}", token.Bleeds.Count > 0, () => token.With(bleeds: new string[0])));
            conditions.Add(Flag($"WOUNDS −{token.ConditionMinus}%", token.ConditionMinus > 0,
                () => token.With(lightWound: 0, seriousWound: 0, shock: 0)));
            _right.Add(conditions);

            _right.Add(Caption("ATTACK"));
            var target = _targetId == null ? null : _session.Tokens.FirstOrDefault(entry => entry.TokenId == _targetId);
            if (target == null)
            {
                _right.Add(Muted("Choose TARGET, then click who to attack."));
            }
            else
            {
                var meters = GmRules.Meters(_session, token, target);
                _right.Add(Muted($"Target {target.Name}: {GmRules.Squares(token, target)} squares, {meters} m " +
                    $"({GmRules.BandName(GmRules.Band(meters))})" +
                    (_session.TerrainAt(target.X, target.Y) == CellTerrain.Cover ? ", in cover −20%" : "") + "."));
                var attack = Row();
                attack.Add(ModifierStepper());
                attack.Add(new VisualElement { style = { flexGrow = 1 } });
                attack.Add(Small("ATTACK", () => Change(session =>
                    GmRules.Attack(session, token.TokenId, target.TokenId, SheetOf, Rules, _random, _modifier)), primary: true));
                _right.Add(attack);
            }

            _right.Add(Caption("CHECKS"));
            foreach (var entry in GmRules.Palette(token, sheet, Rules))
            {
                var chosen = entry;
                var row = new Button(() => Change(session =>
                    session.Note(GmRules.Check(session.Token(token.TokenId), chosen, _modifier, _random).Line)));
                row.AddToClassList("palette-row");
                row.Add(Tag(entry.Label, "palette-name"));
                row.Add(new VisualElement { style = { flexGrow = 1 } });
                row.Add(Tag($"{entry.Rate - token.ConditionMinus + _modifier}%", "palette-rate"));
                _right.Add(row);
            }

            RenderDice();
            _right.Add(Caption("GM"));
            var gm = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            gm.Add(Small(token.Side == SessionToken.Party ? "MAKE ENEMY" : "MAKE ALLY", () => Change(session =>
                session.Replace(token.With(side: token.Side == SessionToken.Party ? SessionToken.Enemy : SessionToken.Party)))));
            gm.Add(Small("REMOVE", () =>
            {
                _selectedId = null;
                Change(session => session.With(tokens: session.Tokens.Where(entry => entry.TokenId != token.TokenId),
                    log: session.Log.Concat(new[] { $"{token.Name} leaves the table." })));
            }));
            _right.Add(gm);
        }

        private Button Flag(string text, bool on, Func<SessionToken> toggled)
        {
            var button = Small(text, () => Change(session =>
            {
                var after = toggled();
                return session.Replace(after, new[] { $"GM: {after.Name} {text.ToLowerInvariant()} {(on ? "cleared" : "set")}." });
            }), primary: on);
            button.style.marginBottom = 4;
            return button;
        }

        private VisualElement ModifierStepper()
        {
            var row = Row();
            row.Add(Tag("MOD", "text-label"));
            row.Add(Step("−", () =>
            {
                _modifier -= 10;
                Render();
            }));
            row.Add(Tag(_modifier.ToString("+0;-0;0"), "stepper-value"));
            row.Add(Step("+", () =>
            {
                _modifier += 10;
                Render();
            }));
            return row;
        }

        private void RenderDice()
        {
            _right.Add(Caption("DICE"));
            var tables = Row();
            tables.style.flexWrap = Wrap.Wrap;
            tables.Add(Small("SDPT", () => Change(session =>
                session.Note(GmRules.RollPenaltyTable("SDPT", Rules.ShootingPenalty, 0, _random)))));
            tables.Add(Small("SDPT+5", () => Change(session =>
                session.Note(GmRules.RollPenaltyTable("SDPT", Rules.ShootingPenalty, 5, _random)))));
            tables.Add(Small("MDPT", () => Change(session =>
                session.Note(GmRules.RollPenaltyTable("MDPT", Rules.MeleePenalty, 0, _random)))));
            _right.Add(tables);
            var free = Row();
            free.style.marginTop = 6;
            var field = new TextField { value = _dice, maxLength = 20 };
            field.AddToClassList("sheet-input");
            field.style.flexGrow = 1;
            field.RegisterValueChangedCallback(change => _dice = change.newValue);
            free.Add(field);
            free.Add(Small("ROLL", () => Change(session => session.Note(GmRules.Roll(_dice, _random))), primary: true));
            _right.Add(free);
        }

        // ---- settling ----

        private void RenderSettle()
        {
            _rightTitle.text = _session.Closed ? "SETTLED" : "SETTLE";
            if (_session.Closed)
            {
                _right.Add(Muted("This session was settled onto the characters and is read-only."));
                return;
            }

            _right.Add(Muted("Write the table back onto the characters: health from durability, bleeding, " +
                "whether they are fit to go out again, and what they earned. This closes the session."));
            foreach (var token in _session.Tokens.Where(token => token.IsPc))
            {
                if (!_settle.ContainsKey(token.TokenId))
                {
                    _settle[token.TokenId] = (token.Out ? CharacterSheet.Downed : CharacterSheet.Active, 0, 0);
                }

                var entry = _settle[token.TokenId];
                var id = token.TokenId;
                _right.Add(Caption(token.Name.ToUpperInvariant() + "  ·  " + State(token)));
                var status = Row();
                status.Add(Small("ACTIVE", () =>
                {
                    _settle[id] = (CharacterSheet.Active, _settle[id].Xp, _settle[id].Roubles);
                    Render();
                }, primary: entry.Status == CharacterSheet.Active));
                status.Add(Small("DOWNED", () =>
                {
                    _settle[id] = (CharacterSheet.Downed, _settle[id].Xp, _settle[id].Roubles);
                    Render();
                }, primary: entry.Status == CharacterSheet.Downed));
                _right.Add(status);
                _right.Add(Award("XP", entry.Xp, 1, value => _settle[id] = (_settle[id].Status, value, _settle[id].Roubles)));
                _right.Add(Award("ROUBLES", entry.Roubles, 5000,
                    value => _settle[id] = (_settle[id].Status, _settle[id].Xp, value)));
            }

            var actions = Row();
            actions.style.marginTop = 12;
            actions.Add(Small("BACK", () =>
            {
                _settling = false;
                Render();
            }));
            actions.Add(Small("SETTLE AND CLOSE", Settle, primary: true));
            _right.Add(actions);
        }

        private VisualElement Award(string label, int value, int step, Action<int> write)
        {
            var row = Row();
            row.Add(Tag(label, "text-label"));
            row.Add(new VisualElement { style = { flexGrow = 1 } });
            row.Add(Step("−", () =>
            {
                write(Math.Max(0, value - step));
                Render();
            }));
            row.Add(Tag(value.ToString("N0"), "stepper-value"));
            row.Add(Step("+", () =>
            {
                write(value + step);
                Render();
            }));
            return row;
        }

        private void Settle()
        {
            var session = Session;
            if (session?.Repository == null)
            {
                return;
            }

            try
            {
                var settled = new List<string>();
                foreach (var token in _session.Tokens.Where(token => token.IsPc))
                {
                    var profile = session.Repository.Load(token.ProfileId);
                    if (profile.Status == CharacterSheet.OnExpedition)
                    {
                        throw new ValidationException($"{profile.DisplayName} is out on an expedition; bring them back first.");
                    }

                    var choice = _settle.TryGetValue(token.TokenId, out var entry)
                        ? entry
                        : (Status: token.Out ? CharacterSheet.Downed : CharacterSheet.Active, Xp: 0, Roubles: 0);
                    var after = GmRules.Settle(profile, token, choice.Status, choice.Xp, choice.Roubles);
                    if (session.Profile.ProfileId == after.ProfileId)
                    {
                        session.Commit(after);
                    }
                    else
                    {
                        session.Repository.Save(after);
                    }

                    settled.Add($"{after.DisplayName}: {choice.Status}, +{choice.Xp} XP, +{choice.Roubles:N0} roubles.");
                }

                var closed = _session.With(closed: true, log: _session.Log.Concat(new[] { "— Session settled —" }).Concat(settled));
                Repository.Save(closed);
                _session = closed;
                _settling = false;
                _settle.Clear();
                LoadProfiles();
                Say("Settled. The characters are updated.");
            }
            catch (Exception error) when (error is ValidationException || error is StorageException)
            {
                Say(error.Message, bad: true);
            }

            Render();
        }

        // ---- small widgets ----

        private static string Initials(string name)
        {
            var words = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? "?" : string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
        }

        private static VisualElement Row() =>
            new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

        private static Label Tag(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            return label;
        }

        private static Label Muted(string text) => Tag(text, "sheet-note");

        private static Label Caption(string text)
        {
            var label = Tag(text, "text-section");
            label.AddToClassList("session-caption");
            return label;
        }

        private static Button Small(string text, Action action, bool primary = false)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList("btn-small");
            button.AddToClassList(primary ? "btn-primary" : "btn-outline");
            button.style.marginRight = 4;
            return button;
        }

        private static Button Step(string text, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("step-btn");
            return button;
        }
    }
}
