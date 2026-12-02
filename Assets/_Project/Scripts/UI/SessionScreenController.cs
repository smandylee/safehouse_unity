using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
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
            Door,
            Window,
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

        // ---- the online table (see TableProtocol): null while playing on this PC alone ----
        private TableClient _table;
        private TableProtocol.TableView _view;
        private long _version;
        private string _joinCode = "";
        private bool _connecting;

        /// <summary>At a table on the server, with its state received.</summary>
        private bool Online => _table != null && _view != null;

        /// <summary>The GM decides everything: offline, or the one who opened the online table.</summary>
        private bool IsGm => !Online || _view.IsGm;

        private bool IsPlayer => Online && !_view.IsGm;

        /// <summary>Whether this person may act with the token: the GM with any, a player with their own.</summary>
        private bool Mine(SessionToken token) => IsGm || _view.Own.Contains(token.TokenId);
        private int _modifier;
        private string _dice = "2D6";
        private string _title = "New session";
        private int _width = 24;
        private int _height = 16;
        private string _itemSearch = "";
        private UnityEngine.AudioSource _music;
        private UnityEngine.AudioSource _effects;
        private string _playing;
        private string _cutinText = "";
        private float _volume = 0.6f;
        private VisualElement _overlay;
        private string _speakerId;
        private TextField _chat;
        private DropdownField _speaker;
        private readonly Dictionary<string, UnityEngine.Texture2D> _pictures = new Dictionary<string, UnityEngine.Texture2D>();
        private bool _area;
        private bool _urban = true;
        private int _light;
        private int _ground;
        private int _alert;
        private string _trsTitle = "Infiltration";
        private int _trsLimit = 5;
        private readonly List<(string Skill, int Modifier, int Cells)> _trsRanges = new List<(string, int, int)>
        {
            ("field_ops", 0, 4), ("detect", 0, 4), ("urban_ops", -10, 4), ("sleight", -10, 5), ("athletics", -20, 5),
        };
        private readonly Dictionary<string, List<string>> _rewards = new Dictionary<string, List<string>>();
        private static Dictionary<string, ItemDefinition> _catalog;
        private static Dictionary<string, MapDefinition> _maps;

        private static Dictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());

        private static Dictionary<string, MapDefinition> Maps => _maps ?? (_maps = MapLoader.LoadMaps(Catalog));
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
            HelpOverlay.Attach(_root, "session");
            GmScreenController.AddTab(_root, "session");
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
            var chatRow = Row();
            chatRow.AddToClassList("session-chat");
            _speaker = new DropdownField(new List<string> { "GM" }, 0);
            _speaker.AddToClassList("sheet-dropdown");
            _speaker.style.width = 140;
            chatRow.Add(_speaker);
            _chat = new TextField { maxLength = 300 };
            _chat.AddToClassList("sheet-input");
            _chat.style.flexGrow = 1;
            _chat.RegisterCallback<KeyDownEvent>(key =>
            {
                if (key.keyCode == UnityEngine.KeyCode.Return || key.keyCode == UnityEngine.KeyCode.KeypadEnter)
                {
                    Send();
                }
            }, TrickleDown.TrickleDown);
            chatRow.Add(_chat);
            chatRow.Add(Small("SEND", Send, primary: true));
            _log.parent.Add(chatRow);
            _music = gameObject.AddComponent<UnityEngine.AudioSource>();
            _music.loop = true;
            _music.playOnAwake = false;
            _effects = gameObject.AddComponent<UnityEngine.AudioSource>();
            _effects.playOnAwake = false;
            _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
            _overlay.AddToClassList("stage-overlay");
            _root.Q(className: "gear-root").Add(_overlay);
            ScreenNavigator.Register("session", Show, Hide);
            Hide();
        }

        private void OnDisable()
        {
            ScreenNavigator.Unregister("session");
            _table?.Dispose();
            _table = null;
        }

        private void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            LoadProfiles();
            Render();
        }

        private void Hide()
        {
            _root.style.display = DisplayStyle.None;
            _music?.Stop();
            _playing = null;
        }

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
            token.ProfileId == null ? null
            : _view != null && _view.Profiles.TryGetValue(token.ProfileId, out var seated) ? seated.Gundog
            : _profiles.TryGetValue(token.ProfileId, out var profile) ? profile.Gundog : null;

        private static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>Applies a change to the session and saves it; a refused change shows why and changes nothing.</summary>
        private void Change(Func<GmSession, GmSession> change)
        {
            if (_session == null)
            {
                return;
            }

            if (Online)
            {
                ChangeOnline(change);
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

        // ---- the online table ----

        /// <summary>The GM's change, sent to the server; shown at once, then replaced by the server's answer.</summary>
        private void ChangeOnline(Func<GmSession, GmSession> change)
        {
            if (!IsGm)
            {
                Say("Only the GM can do that.", bad: true);
                return;
            }

            try
            {
                if (_session.Closed)
                {
                    throw new ValidationException("This session is settled and read-only.");
                }

                var next = change(_session);
                _session = next;
                Say("");
                _ = SendTable(TableProtocol.Set(_version, next));
                _version++; // the server counts each accepted change, so the next one builds on this
            }
            catch (ValidationException error)
            {
                Say(error.Message, bad: true);
            }

            Render();
        }

        /// <summary>A player's action: the server checks it is theirs, rolls it, and everyone sees the result.</summary>
        private void Act(TableCommand command) => _ = SendTable(TableProtocol.Act(command));

        private async Task SendTable(JObject message)
        {
            try
            {
                await _table.Send(message);
            }
            catch (CloudException error)
            {
                Say(error.Message, bad: true);
            }
        }

        private CloudLink Link => Session?.Repository == null ? null : CloudLink.Load(Session.Repository.DataFolder);

        /// <summary>
        /// Syncs the cloud save, then connects: the server must have this PC's latest characters and sessions
        /// before a table uses them. A file changed on both sides stops it - settle that on SETTINGS first.
        /// </summary>
        private async Task Connect()
        {
            await SyncCloud();
            var link = Link;
            _table = await TableClient.Connect(link.Server, link.Token);
            _table.Received += OnTable;
            _table.Closed += OnTableClosed;
        }

        private bool _syncing;

        /// <summary>
        /// Brings this PC's saves in step with the server (throws <see cref="CloudException"/> if a file changed on
        /// both sides, or the sync failed) and reloads the open character if the server had news for it.
        /// </summary>
        private async Task SyncCloud()
        {
            var folder = Session.Repository.DataFolder;
            var link = CloudLink.Load(folder);
            _syncing = true;
            try
            {
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    var report = await new CloudSync(folder, client, link).Run();
                    if (report.ChangedHere)
                    {
                        GearScreenController.Current?.ReloadFromDisk();
                        LoadProfiles();
                    }

                    if (report.Conflicts.Count > 0 || report.Problems.Count > 0)
                    {
                        throw new CloudException(report.Conflicts.Count > 0
                            ? "Some saves changed both here and on the server. Choose which to keep on SETTINGS → CLOUD SAVE first."
                            : string.Join("\n", report.Problems.Take(3)));
                    }
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        /// <summary>
        /// After the table wrote to this PC's characters on the server (sitting down locks them, settling writes the
        /// result), fetch that at once instead of waiting for the next automatic sync.
        /// </summary>
        private async void SyncSoon()
        {
            if (_syncing || Session?.Repository == null)
            {
                return;
            }

            try
            {
                await SyncCloud();
                Render();
            }
            catch (CloudException error)
            {
                Say(error.Message, bad: true);
            }
        }

        /// <summary>The GM puts the open session on the server and gets a code for the players.</summary>
        private async void OpenOnline()
        {
            if (_connecting || _session == null)
            {
                return;
            }

            _connecting = true;
            Say("Syncing and opening the table…");
            Render();
            try
            {
                var id = _session.SessionId;
                await Connect();
                _session = Repository.List().FirstOrDefault(entry => entry.SessionId == id) ?? _session; // as synced
                await _table.Send(TableProtocol.Open(_session));
            }
            catch (Exception error) when (error is CloudException || error is StorageException || error is ValidationException)
            {
                DropTable(error.Message);
            }

            _connecting = false;
        }

        private async void JoinOnline()
        {
            var code = (_joinCode ?? "").Trim().ToUpperInvariant();
            if (_connecting || code.Length == 0)
            {
                return;
            }

            _connecting = true;
            Say("Syncing and joining…");
            Render();
            try
            {
                await Connect();
                await _table.Send(TableProtocol.Join(code));
            }
            catch (Exception error) when (error is CloudException || error is StorageException)
            {
                DropTable(error.Message);
            }

            _connecting = false;
        }

        /// <summary>Brings one of this PC's characters to the table, as it is saved now.</summary>
        private async void SitOnline(Profile profile)
        {
            try
            {
                await SyncCloud(); // the server's copy is what sits, so it must be this one
                var now = Session.Repository.Load(profile.ProfileId);
                await SendTable(TableProtocol.Sit(now));
            }
            catch (Exception error) when (error is CloudException || error is StorageException)
            {
                Say(error.Message, bad: true);
            }
        }

        private void LeaveOnline()
        {
            _ = _table?.Send(TableProtocol.Leave());
            DropTable("You left the table. The session's log reaches this PC with the next cloud sync.");
        }

        private void DropTable(string message)
        {
            if (_table != null)
            {
                _table.Received -= OnTable;
                _table.Closed -= OnTableClosed;
                _table.Dispose();
            }

            _table = null;
            _view = null;
            _session = null;
            _selectedId = _targetId = null;
            _settling = false;
            Say(message, bad: !message.StartsWith("You left", StringComparison.Ordinal));
            Render();
        }

        private void OnTableClosed(string reason) => DropTable(reason);

        private void OnTable(JObject message)
        {
            switch (message.Value<string>("type"))
            {
                case "state":
                    TableProtocol.TableView view;
                    try
                    {
                        view = TableProtocol.ReadState(message);
                    }
                    catch (Exception error) when (error is ValidationException || error is InvalidCastException
                        || error is Newtonsoft.Json.JsonException)
                    {
                        Say("The table sent something this game cannot read: " + error.Message, bad: true);
                        return;
                    }

                    if (_view != null && _view.Code == view.Code && view.Version < _view.Version)
                    {
                        return; // an older state that arrived late
                    }

                    var before = _view?.Session.Log;
                    var ownedBefore = _view?.Own.Count ?? 0;
                    var closedBefore = _view?.Session.Closed ?? false;
                    if (before == null)
                    {
                        Say(""); // in: "Syncing and joining…" is done
                    }

                    _view = view;
                    _version = view.Version;
                    _session = view.Session;
                    if (_selectedId != null && _session.Tokens.All(token => token.TokenId != _selectedId))
                    {
                        _selectedId = null;
                    }

                    if (_selectedId == null && IsPlayer)
                    {
                        _selectedId = view.Own.FirstOrDefault();
                    }

                    if (view.Own.Count > ownedBefore || (view.Session.Closed && !closedBefore))
                    {
                        SyncSoon(); // a character sat down (now locked) or the table was settled
                    }

                    if (!view.IsGm && before != null)
                    {
                        foreach (var line in NewLines(before, view.Session.Log))
                        {
                            PlayStage(line);
                        }
                    }

                    Render();
                    return;
                case "error":
                    Say(message.Value<string>("message"), bad: true);
                    return;
            }
        }

        /// <summary>The log lines added since <paramref name="before"/> (the log keeps its last 400 lines).</summary>
        private static IEnumerable<string> NewLines(IReadOnlyList<string> before, IReadOnlyList<string> after)
        {
            if (before.Count == 0)
            {
                return after;
            }

            var anchor = Math.Min(3, before.Count);
            for (var end = after.Count; end >= anchor; end--)
            {
                var matches = true;
                for (var k = 1; k <= anchor && matches; k++)
                {
                    matches = after[end - k] == before[before.Count - k];
                }

                if (matches)
                {
                    return after.Skip(end);
                }
            }

            return Enumerable.Empty<string>();
        }

        /// <summary>
        /// A GM's stage line, played on a player's screen: screen effects always, music, sounds and cut-ins
        /// when this PC has a file of that name in the same media folder.
        /// </summary>
        private void PlayStage(string line)
        {
            const string mark = "[STAGE] ";
            if (!line.StartsWith(mark, StringComparison.Ordinal))
            {
                return;
            }

            var what = line.Substring(mark.Length);
            if (what == "Flash.")
            {
                Flash();
            }
            else if (what == "Shake.")
            {
                Shake();
            }
            else if (what == "BGM stops.")
            {
                _music.Stop();
                _playing = null;
            }
            else if (what.StartsWith("BGM: ", StringComparison.Ordinal) && MediaFiles("bgm", AudioTypes).Contains(what.Substring(5)))
            {
                PlayMusic(what.Substring(5));
            }
            else if (what.StartsWith("Sound: ", StringComparison.Ordinal) && MediaFiles("sfx", AudioTypes).Contains(what.Substring(7)))
            {
                PlayEffect(what.Substring(7));
            }
            else if (what.StartsWith("Cut-in: ", StringComparison.Ordinal))
            {
                var rest = what.Substring(8);
                var quote = rest.IndexOf(" \"", StringComparison.Ordinal);
                var file = quote < 0 ? rest : rest.Substring(0, quote);
                var text = quote < 0 ? "" : rest.Substring(quote + 2).TrimEnd('"');
                // the line may hold anything a player typed: only a picture listed in the folder is ever opened
                CutIn(MediaFiles("cutins", ImageTypes).Contains(file) ? file : null, text); // without the picture file the line still crosses the screen
            }
        }

        /// <summary>The top of the left column while at an online table.</summary>
        private void RenderTableHeader()
        {
            _left.Add(Caption("ONLINE TABLE"));
            if (_view == null)
            {
                _left.Add(Muted(_connecting ? "Connecting…" : "Waiting for the table…"));
                _left.Add(Small("CANCEL", LeaveOnline));
                return;
            }

            var code = new Label(_view.Code);
            code.AddToClassList("text-section");
            code.style.fontSize = 28;
            code.style.letterSpacing = 4;
            _left.Add(code);
            _left.Add(Muted(IsGm
                ? "You are the GM. Players join with this code (SESSION → JOIN). Their actions are rolled by the server."
                : $"GM: {_view.GmName}. Bring a character, then act with it: move, check, attack, arts, and talk below."));
            _left.Add(Small("LEAVE THE TABLE", LeaveOnline));
        }

        /// <summary>Under the session list while offline: put this session online, or join someone's table.</summary>
        private void RenderOnlineEntry()
        {
            _left.Add(Caption("ONLINE"));
            var link = Link;
            if (link == null || !link.SignedIn)
            {
                _left.Add(Muted("Sign in on the title screen (SETTINGS → TO THE TITLE SCREEN) to run or join a table with other players."));
                return;
            }

            if (_session != null && !_session.Closed)
            {
                _left.Add(Small("OPEN THIS SESSION ONLINE", OpenOnline, primary: true));
            }

            var join = Row();
            join.style.marginTop = 4;
            var field = new TextField { value = _joinCode, maxLength = 6 };
            field.AddToClassList("sheet-input");
            field.style.width = 110;
            field.RegisterValueChangedCallback(change => _joinCode = change.newValue);
            join.Add(field);
            join.Add(Small("JOIN", JoinOnline));
            _left.Add(join);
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

            if (_table != null)
            {
                RenderTableHeader();
                if (_view != null)
                {
                    RenderLeftTable();
                }

                return;
            }

            if (GameAccount.Current != null && !GameAccount.Current.IsGm)
            {
                _session = null; // only a GM runs sessions; everyone else joins one
                RenderOnlineEntry();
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
                    var made = GmSession.Create(NewId(), string.IsNullOrWhiteSpace(_title) ? "Session" : _title.Trim(),
                        _width, _height, _area ? GmSession.AreaScale : 2);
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
            var size = Row();
            size.style.marginTop = 4;
            size.Add(Tag("SIZE", "text-label"));
            size.Add(new VisualElement { style = { flexGrow = 1 } });
            size.Add(Step("−", () =>
            {
                _width = Math.Max(8, _width - 4);
                _height = Math.Max(6, _height - 2);
                Render();
            }));
            size.Add(Tag($"{_width}×{_height}", "stepper-value"));
            size.Add(Step("+", () =>
            {
                _width = Math.Min(GmSession.MaxSize, _width + 4);
                _height = Math.Min(GmSession.MaxSize, _height + 2);
                Render();
            }));
            _left.Add(size);
            var kindRow = Row();
            kindRow.Add(Tag("MAP", "text-label"));
            kindRow.Add(new VisualElement { style = { flexGrow = 1 } });
            kindRow.Add(Small(_area ? "AREA · 100 m" : "POINT · 2 m", () =>
            {
                _area = !_area;
                Render();
            }));
            _left.Add(kindRow);
            RenderOnlineEntry();
            RenderLeftTable();
        }

        /// <summary>The tokens on the table, and (for the GM) what can be added to it.</summary>
        private void RenderLeftTable()
        {
            if (_session == null)
            {
                _left.Add(Muted("Start a session to set the table."));
                return;
            }

            _left.Add(Caption("TOKENS"));
            foreach (var token in _session.Tokens.OrderBy(token => Turn(token) ?? int.MaxValue)
                .ThenBy(token => token.Side).ThenBy(token => token.Name))
            {
                _left.Add(TokenCard(token));
            }

            if (_session.Closed)
            {
                return;
            }

if (IsGm)
            {
                _left.Add(Caption("BACKGROUND"));
                var maps = Maps.Values.OrderBy(map => map.Name).ToList();
                var choices = new[] { "None (grid only)" }.Concat(maps.Select(map => map.Name)).ToList();
                var current = maps.FindIndex(map => map.MapId == _session.Background) + 1;
                var background = new DropdownField(choices, Math.Max(0, current));
                background.AddToClassList("sheet-dropdown");
                background.style.width = StyleKeyword.Auto;
                background.RegisterValueChangedCallback(_ => Change(session =>
                    session.With(background: background.index <= 0 ? "" : maps[background.index - 1].MapId)));
                _left.Add(background);
            }

            _left.Add(Caption(IsPlayer ? "BRING A CHARACTER" : "ADD A CHARACTER"));
            var free = _profiles.Values.Where(profile => _session.Tokens.All(token => token.ProfileId != profile.ProfileId)
                    && (profile.Status != CharacterSheet.AtTable || Online))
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
                pcRow.Add(Small("ADD", () => AddCharacter(free[Math.Max(0, pcs.index)])));
                _left.Add(pcRow);
            }

            if (IsPlayer)
            {
                return;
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

        /// <summary>A character onto the table: offline straight in, online through the server (which keeps its sheet).</summary>
        private void AddCharacter(Profile profile)
        {
            if (Online)
            {
                SitOnline(profile);
                return;
            }

            Change(session =>
            {
                var (x, y) = GmTable.FreeSquare(session, left: true);
                var token = GmRules.FromProfile(profile, Gear, Rules, NewId(), x, y);
                return session.With(tokens: session.Tokens.Concat(new[] { token }),
                    log: session.Log.Concat(new[] { $"{token.Name} joins the table." }));
            });
        }

        private static SessionToken MakeNpc(GmSession session, int index)
        {
            var (x, y) = GmTable.FreeSquare(session, left: false);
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
        /// <summary>The token's place in this round's order, from 1; null if the order is not rolled.</summary>
        private int? Turn(SessionToken token)
        {
            var index = _session.Order.ToList().IndexOf(token.TokenId);
            return index < 0 ? (int?)null : index + 1;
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
            top.Add(Tag((Turn(token) is int turn ? turn + ". " : "") + token.Name.ToUpperInvariant(), "token-card-name"));
            if (Online && _view.Seats.TryGetValue(token.TokenId, out var player))
            {
                top.Add(Tag("  " + player, "text-label"));
            }
            top.Add(new VisualElement { style = { flexGrow = 1 } });
            if (_session.Round > 0 && !token.Out)
            {
                top.Add(Tag(token.ActionsLeft > 0 ? $"ACT {token.ActionsLeft}  " : "DONE  ", "text-label"));
            }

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

            if (IsPlayer && _tool != Tool.Move && _tool != Tool.Target)
            {
                _tool = Tool.Move;
            }

            foreach (var tool in IsPlayer ? new[] { Tool.Move, Tool.Target } : (Tool[])Enum.GetValues(typeof(Tool)))
            {
                var chosen = tool;
                _tools.Add(Small(tool.ToString().ToUpperInvariant(), () =>
                {
                    _tool = chosen;
                    Render();
                }, primary: _tool == tool));
            }

            _tools.Add(new VisualElement { style = { flexGrow = 1 } });
            if (!IsPlayer)
            {
                _tools.Add(Small("INITIATIVE", () => Change(session => GmRules.Initiative(session, SheetOf, Rules, _random))));
                _tools.Add(Small("NEXT ROUND", () => Change(session => GmRules.NextRound(session, SheetOf, Rules, _random)),
                    primary: true));
                if (_session.Round > 0)
                {
                    _tools.Add(Small("END COMBAT", () => Change(GmTable.EndFight)));
                }
            }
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
            var picture = _session.Background == null ? null : RaidArt.Map(_session.Background);
            _board.style.backgroundImage = picture == null ? new StyleBackground(StyleKeyword.None) : new StyleBackground(picture);
            if (picture != null)
            {
                BackgroundScale.Set(_board.style, UnityEngine.ScaleMode.ScaleAndCrop);
                var shade = new VisualElement { pickingMode = PickingMode.Ignore };
                shade.AddToClassList("board-shade");
                _board.Add(shade);
            }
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
                    cell.EnableInClassList("board-door", terrain == CellTerrain.Door);
                    cell.EnableInClassList("board-door-open", terrain == CellTerrain.OpenDoor);
                    cell.EnableInClassList("board-window", terrain == CellTerrain.Window);
                    cell.style.left = x * size;
                    cell.style.top = y * size;
                    cell.style.width = size;
                    cell.style.height = size;
                    if (selected != null && _tool == Tool.Move && !selected.Out && _session.Round > 0)
                    {
                        var squares = Math.Abs(selected.X - x) + Math.Abs(selected.Y - y);
                        var total = squares + selected.Moved;
                        var done = IsPlayer && selected.Acted;
                        cell.EnableInClassList("board-reach", !done && squares > 0 && total <= reach.Normal);
                        cell.EnableInClassList("board-reach-far", !done && squares > 0 && total > reach.Normal && total <= reach.Full);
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
                var face = Picture(token.Image);
                if (face != null)
                {
                    piece.style.backgroundImage = new StyleBackground(face);
                    BackgroundScale.Set(piece.style, UnityEngine.ScaleMode.ScaleAndCrop);
                    piece.AddToClassList("board-token-picture");
                }

                var initials = new Label(face == null ? Initials(token.Name) : "") { pickingMode = PickingMode.Ignore };
                initials.AddToClassList("board-token-label");
                initials.style.fontSize = Math.Max(8, size / 3);
                piece.Add(initials);
                _board.Add(piece);
            }
        }

        /// <summary>Squares a token can cover at a normal move and at a full move (move power = AGI + Athletics LV).</summary>
        private (int Normal, int Full) Move(SessionToken token)
        {
            var power = MovePower(token);
            return (GmRules.MoveSquares(_session, power, MoveMethod.Normal),
                GmRules.MoveSquares(_session, power, MoveMethod.Full));
        }

        /// <summary>Move power: AGI + Athletics LV for a classed character, 8 for anyone else.</summary>
        private int MovePower(SessionToken token)
        {
            var sheet = SheetOf(token);
            return sheet != null && sheet.HasClass ? sheet.Movement : 8;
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
                case Tool.Door:
                case Tool.Window:
                case Tool.Erase:
                    if (occupant != null)
                    {
                        Say("A token stands there.", bad: true);
                        return;
                    }

                    var kind = _tool == Tool.Wall ? CellTerrain.Wall : _tool == Tool.Cover ? CellTerrain.Cover
                        : _tool == Tool.Door ? CellTerrain.Door : _tool == Tool.Window ? CellTerrain.Window : CellTerrain.Open;
                    Change(session =>
                    {
                        var terrain = session.Terrain.ToDictionary(pair => pair.Key, pair => pair.Value);
                        var key = GmRules.Key(x, y);
                        terrain.TryGetValue(key, out var existing);
                        if (kind == CellTerrain.Door && existing == CellTerrain.Door)
                        {
                            terrain[key] = CellTerrain.OpenDoor; // a click on a closed door opens it
                        }
                        else if (kind == CellTerrain.Door && existing == CellTerrain.OpenDoor)
                        {
                            terrain[key] = CellTerrain.Door; // and on an open one shuts it
                        }
                        else if (kind == CellTerrain.Open || existing == kind)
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

                    var mover = _session.Token(_selectedId);
                    if (IsPlayer)
                    {
                        if (!Mine(mover))
                        {
                            Say("You can only move your own character.", bad: true);
                            return;
                        }

                        Act(new TableCommand(TableCommand.Move, mover.TokenId, x: x, y: y));
                        return;
                    }

                    Change(session => GmRules.MoveToken(session, mover.TokenId, x, y, MovePower(mover)));
                    return;
            }
        }

        /// <summary>Says the chat line as the chosen speaker, or rolls it if it is a command.</summary>
        private void Send()
        {
            var text = _chat.value;
            if (string.IsNullOrWhiteSpace(text) || _session == null)
            {
                return;
            }

            var speaker = _speakerId;
            if (IsPlayer)
            {
                var own = speaker != null && _view.Own.Contains(speaker) ? speaker : _view.Own.FirstOrDefault();
                if (own == null)
                {
                    Say("Bring a character to the table first.", bad: true);
                    return;
                }

                Act(new TableCommand(TableCommand.Say, own, text: text));
            }
            else
            {
                Change(session => GmChat.Say(session, speaker, text, SheetOf, Rules, _random));
            }

            _chat.SetValueWithoutNotify("");
            _chat.schedule.Execute(() => _chat.Focus());
        }

        /// <summary>Who can be speaking: any token for the GM, a player's own ones for a player.</summary>
        private List<SessionToken> SpeakerTokens() =>
            _session?.Tokens.Where(Mine).ToList() ?? new List<SessionToken>();

        private void RenderSpeakers()
        {
            var tokens = SpeakerTokens();
            var names = new List<string> { IsPlayer ? "Me" : "GM" };
            names.AddRange(tokens.Select(token => token.Name));
            _speaker.choices = names;
            var index = tokens.FindIndex(token => token.TokenId == _speakerId);
            if (index < 0)
            {
                _speakerId = null;
            }

            _speaker.SetValueWithoutNotify(names[index + 1]);
            _speaker.UnregisterValueChangedCallback(OnSpeaker);
            _speaker.RegisterValueChangedCallback(OnSpeaker);
        }

        private void OnSpeaker(ChangeEvent<string> change)
        {
            var index = _speaker.index;
            var tokens = SpeakerTokens();
            _speakerId = index <= 0 || index > tokens.Count ? null : tokens[index - 1].TokenId;
        }

        /// <summary>The save folder's media/tokens: pictures a token can wear.</summary>
        private static string MediaFolder =>
            Session?.Repository == null ? null : System.IO.Path.Combine(Session.Repository.DataFolder, "media", "tokens");

        private static List<string> PictureFiles()
        {
            var folder = MediaFolder;
            if (folder == null || !System.IO.Directory.Exists(folder))
            {
                return new List<string>();
            }

            return System.IO.Directory.GetFiles(folder)
                .Where(path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                .Select(System.IO.Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private UnityEngine.Texture2D Picture(string file)
        {
            if (string.IsNullOrEmpty(file) || MediaFolder == null)
            {
                return null;
            }

            if (_pictures.TryGetValue(file, out var cached))
            {
                return cached;
            }

            UnityEngine.Texture2D texture = null;
            var path = System.IO.Path.Combine(MediaFolder, System.IO.Path.GetFileName(file));
            if (System.IO.File.Exists(path))
            {
                texture = new UnityEngine.Texture2D(2, 2);
                if (!UnityEngine.ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(path)))
                {
                    texture = null;
                }
            }

            _pictures[file] = texture;
            return texture;
        }

        private void RenderLog()
        {
            RenderSpeakers();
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
                label.EnableInClassList("session-log-secret", line.StartsWith(GmChat.SecretMark, StringComparison.Ordinal));
                label.EnableInClassList("session-log-say", !line.StartsWith(" ", StringComparison.Ordinal)
                    && line.Contains(": ") && !line.Contains("% → "));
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
                if (IsPlayer)
                {
                    _right.Add(Muted("Click your character to act with it. MOVE then click a square to move; TARGET then " +
                        "click who to attack. Talk and roll dice (2D6, 1D100<=50, a skill name) in the line under the log."));
                    return;
                }

                _right.Add(Muted("Click a token on the board or in the list. MOVE moves the selected token; TARGET " +
                    "picks who it attacks; WALL / COVER paint the map (cover is −20% to hit)."));
                RenderStage();
                RenderNotes();
                RenderArea();
                RenderTrs();
                RenderDice();
                _right.Add(Caption("END OF SESSION"));
                if (Online)
                {
                    _right.Add(Muted("Settling writes each character's result into its player's save on the server; " +
                        "their games pick it up on their next sync."));
                }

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
                $"  ·  armor class {token.ArmorClass}" +
                (token.Moving != GmRules.Still ? $"  ·  {token.Moving} move this round (−{GmRules.MovePenalty(token)}% checks)" : "")));

            if (IsGm)
            {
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
            }
            _right.Add(Bar(token));
            if (IsPlayer)
            {
                _right.Add(Muted(State(token) + (token.Dazed ? ", dazed" : "") + (token.Bleeds.Count > 0 ? $", bleeding ×{token.Bleeds.Count}" : "")
                    + (token.ConditionMinus > 0 ? $", wounds −{token.ConditionMinus}%" : "")));
            }

            if (IsGm)
            {
                var conditions = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 6 } };
                conditions.Add(Flag("DAZED", token.Dazed, () => token.With(dazed: !token.Dazed)));
                conditions.Add(Flag("DOWN", token.Unconscious, () => token.With(unconscious: !token.Unconscious)));
                conditions.Add(Flag("DEAD", token.Dead, () => token.With(dead: !token.Dead)));
                conditions.Add(Flag($"BLEED ×{token.Bleeds.Count}", token.Bleeds.Count > 0, () => token.With(bleeds: new string[0])));
                conditions.Add(Flag($"WOUNDS −{token.ConditionMinus}%", token.ConditionMinus > 0,
                    () => token.With(lightWound: 0, seriousWound: 0, shock: 0)));
                _right.Add(conditions);
            }

            if (_session.Round > 0)
            {
                _right.Add(Muted($"This round: {token.ActionsLeft} action(s) left, {token.Moved} square(s) moved" +
                    (token.GmModifier != 0 ? $", GM {token.GmModifier:+0;-0}% on the next roll" : "") + "."));
            }

            if (token.Effects.Count > 0)
            {
                _right.Add(Muted("Arts at work: " + string.Join(", ", token.Effects.Select(effect => effect.Name)) + "."));
            }

            if (IsGm)
            {
                var turnRow = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
                turnRow.Add(Small("+1 ACTION", () => Change(session =>
                {
                    var current = session.Token(token.TokenId);
                    return session.Replace(current.With(actionsLeft: Math.Min(9, current.ActionsLeft + 1)),
                        new[] { $"GM: {current.Name} gets another action." });
                })));
                turnRow.Add(Small("NEW TURN", () => Change(session => GmTable.Refresh(session, token.TokenId))));
                _right.Add(turnRow);
                if (Online && token.IsPc)
                {
                    var odds = Row();
                    odds.Add(Tag("PLAYER'S NEXT ROLL", "text-label"));
                    odds.Add(new VisualElement { style = { flexGrow = 1 } });
                    foreach (var step in new[] { -10, 10 })
                    {
                        var amount = step;
                        if (amount > 0)
                        {
                            odds.Add(Tag(token.GmModifier.ToString("+0;-0;0"), "stepper-value"));
                        }

                        odds.Add(Step(amount > 0 ? "+" : "−", () => Change(session =>
                        {
                            var current = session.Token(token.TokenId);
                            return session.Replace(current.With(gmModifier: Math.Max(-200, Math.Min(200, current.GmModifier + amount))));
                        })));
                    }

                    _right.Add(odds);
                }
            }

            if (Mine(token))
            {
                var bonus = IsPlayer ? token.GmModifier : _modifier;
                _right.Add(Caption("ATTACK"));
                var target = _targetId == null ? null : _session.Tokens.FirstOrDefault(entry => entry.TokenId == _targetId);
                if (target == null)
                {
                    _right.Add(Muted("Choose TARGET, then click who to attack."));
                }
                else
                {
                    var meters = GmRules.Meters(_session, token, target);
                    var sight = GmRules.LineOfSight(_session, token, target);
                    _right.Add(Muted($"Target {target.Name}: {GmRules.Squares(token, target)} squares, {meters} m " +
                        $"({GmRules.BandName(GmRules.Band(meters))})" +
                        (!sight ? ", NO LINE OF SIGHT" : GmRules.InCover(_session, token, target) ? ", in cover −20%" : "") +
                        (GmRules.MovingTargetPenalty(target) > 0 ? ", running −20%" : "") + "."));
                    var attack = Row();
                    if (IsGm)
                    {
                        attack.Add(ModifierStepper());
                    }

                    attack.Add(new VisualElement { style = { flexGrow = 1 } });
                    attack.Add(Small("ATTACK", () =>
                    {
                        if (IsPlayer)
                        {
                            Act(new TableCommand(TableCommand.Attack, token.TokenId, targetId: target.TokenId));
                            return;
                        }

                        Change(session => GmTable.Spend(GmRules.Attack(session, token.TokenId, target.TokenId, SheetOf, Rules,
                            _random, _modifier), token.TokenId));
                    }, primary: true));
                    _right.Add(attack);
                }

                RenderSupplies(token, target);
                _right.Add(Caption("CHECKS"));
                foreach (var entry in GmRules.Palette(token, sheet, Rules))
                {
                    var chosen = entry;
                    var row = new Button(() =>
                    {
                        if (IsPlayer)
                        {
                            Act(new TableCommand(TableCommand.Check, token.TokenId, label: chosen.Label));
                            return;
                        }

                        Change(session => GmArts.Check(session, token.TokenId, chosen, _modifier,
                            SheetOf(token), Rules, _random).Session);
                    });
                    row.AddToClassList("palette-row");
                    row.Add(Tag(entry.Label, "palette-name"));
                    row.Add(new VisualElement { style = { flexGrow = 1 } });
                    row.Add(Tag($"{entry.Rate - token.ConditionMinus - GmRules.MovePenalty(token) + bonus + GmArts.Bonus(token, GmArts.SkillOf(entry, token, sheet, Rules))}%", "palette-rate"));
                    _right.Add(row);
                }

                if (sheet != null && sheet.Arts.Count > 0)
                {
                    _right.Add(Caption("ARTS  ·  ONCE PER MISSION"));
                    foreach (var pick in sheet.Arts)
                    {
                        var art = Gundog.FindArt(pick.ArtId);
                        var key = pick.Key;
                        var spent = token.ArtsUsed.Contains(key);
                        var row = new Button(() =>
                        {
                            if (IsPlayer)
                            {
                                Act(new TableCommand(TableCommand.Art, token.TokenId, targetId: target?.TokenId, artKey: key));
                                return;
                            }

                            Change(session =>
                        {
                            var current = session.Token(token.TokenId);
                            return !spent ? GmArts.Play(session, token.TokenId, pick, target?.TokenId, _random)
                                : session.Replace(current.With(artsUsed: current.ArtsUsed.Where(entry => entry != key)),
                                    new[] { $"GM: {current.Name} may use {art.Name} again." });
                        });
                        });
                        row.AddToClassList("palette-row");
                        row.EnableInClassList("palette-spent", spent);
                        row.tooltip = art.Summary;
                        row.Add(Tag((spent ? "USED  " : "") + art.Name + (pick.Choice.Length > 0 ? $" ({pick.Choice})" : ""), "palette-name"));
                        row.Add(new VisualElement { style = { flexGrow = 1 } });
                        row.Add(Tag(GmArts.IsPassive(pick.ArtId) ? "Always on"
                            : art.Timing + (GmArts.Automatic(pick.ArtId) ? "" : "  ·  GM"), "art-timing"));
                        _right.Add(row);
                    }
                }

                RenderDice();
            }
            if (IsGm)
            {
                _right.Add(Caption("PICTURE"));
                var files = PictureFiles();
                if (files.Count == 0)
                {
                    _right.Add(Muted("Put .png / .jpg files in " + (MediaFolder ?? "media/tokens") + " to give tokens pictures."));
                }
                else
                {
                    var pictures = new DropdownField(new[] { "Initials" }.Concat(files).ToList(), Math.Max(0, files.IndexOf(token.Image) + 1));
                    pictures.AddToClassList("sheet-dropdown");
                    pictures.style.width = StyleKeyword.Auto;
                    pictures.RegisterValueChangedCallback(_ => Change(session => session.Replace(
                        session.Token(token.TokenId).With(image: pictures.index <= 0 ? "" : files[pictures.index - 1]))));
                    _right.Add(pictures);
                }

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
        }

        // ---- staging: music, sound effects, cut-ins and screen effects ----

        private static string Media(string kind) =>
            Session?.Repository == null ? null : System.IO.Path.Combine(Session.Repository.DataFolder, "media", kind);

        private static List<string> MediaFiles(string kind, params string[] extensions)
        {
            var folder = Media(kind);
            if (folder == null || !System.IO.Directory.Exists(folder))
            {
                return new List<string>();
            }

            return System.IO.Directory.GetFiles(folder)
                .Where(path => extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                .Select(System.IO.Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static readonly string[] AudioTypes = { ".ogg", ".wav", ".mp3" };
        private static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg" };

        /// <summary>The GM's stage: background music, a sound effect, a cut-in with a line, and screen effects.</summary>
        private void RenderStage()
        {
            _right.Add(Caption("STAGE"));
            var tracks = MediaFiles("bgm", AudioTypes);
            var effects = MediaFiles("sfx", AudioTypes);
            var cutins = MediaFiles("cutins", ImageTypes);
            if (tracks.Count + effects.Count + cutins.Count == 0)
            {
                _right.Add(Muted("Put music in " + (Media("bgm") ?? "media/bgm") + ", sounds in media/sfx and cut-in " +
                    "pictures in media/cutins (ogg / wav / mp3, png / jpg)."));
            }

            if (tracks.Count > 0)
            {
                var row = Row();
                var pick = new DropdownField(tracks, Math.Max(0, tracks.IndexOf(_playing)));
                pick.AddToClassList("sheet-dropdown");
                pick.style.width = 150;
                row.Add(pick);
                row.Add(Small("PLAY", () => Stage($"BGM: {tracks[Math.Max(0, pick.index)]}",
                    () => PlayMusic(tracks[Math.Max(0, pick.index)])), primary: true));
                row.Add(Small("STOP", () => Stage("BGM stops.", () =>
                {
                    _music.Stop();
                    _playing = null;
                })));
                _right.Add(row);
                var volume = Row();
                volume.Add(Tag("VOLUME", "text-label"));
                volume.Add(new VisualElement { style = { flexGrow = 1 } });
                volume.Add(Step("−", () => SetVolume(_volume - 0.1f)));
                volume.Add(Tag(((int)Math.Round(_volume * 100)).ToString() + "%", "stepper-value"));
                volume.Add(Step("+", () => SetVolume(_volume + 0.1f)));
                _right.Add(volume);
            }

            if (effects.Count > 0)
            {
                var row = Row();
                var pick = new DropdownField(effects, 0);
                pick.AddToClassList("sheet-dropdown");
                pick.style.width = 150;
                row.Add(pick);
                row.Add(Small("SOUND", () => Stage($"Sound: {effects[Math.Max(0, pick.index)]}",
                    () => PlayEffect(effects[Math.Max(0, pick.index)]))));
                _right.Add(row);
            }

            if (cutins.Count > 0)
            {
                var row = Row();
                var pick = new DropdownField(cutins, 0);
                pick.AddToClassList("sheet-dropdown");
                pick.style.width = 150;
                row.Add(pick);
                var line = new TextField { value = _cutinText, maxLength = 80 };
                line.AddToClassList("sheet-input");
                line.style.flexGrow = 1;
                line.RegisterValueChangedCallback(change => _cutinText = change.newValue);
                row.Add(line);
                _right.Add(row);
                _right.Add(Small("CUT-IN", () =>
                {
                    var file = cutins[Math.Max(0, pick.index)];
                    var text = _cutinText.Trim();
                    Stage($"Cut-in: {file}" + (text.Length > 0 ? $" \"{text}\"" : ""), () => CutIn(file, text));
                }, primary: true));
            }

            var screen = Row();
            screen.style.marginTop = 4;
            screen.Add(Small("FLASH", () => Stage("Flash.", Flash)));
            screen.Add(Small("SHAKE", () => Stage("Shake.", Shake)));
            _right.Add(screen);
        }

        /// <summary>Runs an effect and writes it to the log (once networked, the log line is what plays it everywhere).</summary>
        private void Stage(string line, Action effect)
        {
            effect();
            Change(session => session.Note("[STAGE] " + line));
        }

        private void SetVolume(float volume)
        {
            _volume = Math.Max(0f, Math.Min(1f, volume));
            _music.volume = _volume;
            _effects.volume = _volume;
            Render();
        }

        private void PlayMusic(string file)
        {
            _playing = file;
            StartCoroutine(LoadClip(System.IO.Path.Combine(Media("bgm"), file), clip =>
            {
                _music.clip = clip;
                _music.volume = _volume;
                _music.Play();
            }));
        }

        private void PlayEffect(string file) =>
            StartCoroutine(LoadClip(System.IO.Path.Combine(Media("sfx"), file), clip => _effects.PlayOneShot(clip, _volume)));

        private System.Collections.IEnumerator LoadClip(string path, Action<UnityEngine.AudioClip> play)
        {
            var type = path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? UnityEngine.AudioType.MPEG
                : path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? UnityEngine.AudioType.WAV
                : UnityEngine.AudioType.OGGVORBIS;
            using (var request = UnityEngine.Networking.UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type))
            {
                yield return request.SendWebRequest();
                if (request.result != UnityEngine.Networking.UnityWebRequest.Result.Success)
                {
                    Say("Could not play " + System.IO.Path.GetFileName(path) + ": " + request.error, bad: true);
                    yield break;
                }

                play(UnityEngine.Networking.DownloadHandlerAudioClip.GetContent(request));
            }
        }

        /// <summary>A picture and a line slide across the screen, hold, and fade.</summary>
        private void CutIn(string file, string text)
        {
            var picture = file == null ? null : LoadPicture(System.IO.Path.Combine(Media("cutins"), file));
            var band = new VisualElement { pickingMode = PickingMode.Ignore };
            band.AddToClassList("cutin-band");
            var image = new VisualElement { pickingMode = PickingMode.Ignore };
            image.AddToClassList("cutin-image");
            if (picture != null)
            {
                image.style.backgroundImage = new StyleBackground(picture);
                BackgroundScale.Set(image.style, UnityEngine.ScaleMode.ScaleToFit);
            }

            band.Add(image);
            if (text.Length > 0)
            {
                var label = new Label(text) { pickingMode = PickingMode.Ignore };
                label.AddToClassList("cutin-text");
                band.Add(label);
            }

            _overlay.Add(band);
            band.schedule.Execute(() => band.AddToClassList("cutin-in")).StartingIn(30);
            band.schedule.Execute(() => band.AddToClassList("cutin-out")).StartingIn(2600);
            band.schedule.Execute(() => band.RemoveFromHierarchy()).StartingIn(3300);
        }

        private static UnityEngine.Texture2D LoadPicture(string path)
        {
            if (!System.IO.File.Exists(path))
            {
                return null;
            }

            var texture = new UnityEngine.Texture2D(2, 2);
            return UnityEngine.ImageConversion.LoadImage(texture, System.IO.File.ReadAllBytes(path)) ? texture : null;
        }

        private void Flash()
        {
            var flash = new VisualElement { pickingMode = PickingMode.Ignore };
            flash.AddToClassList("stage-flash");
            _overlay.Add(flash);
            flash.schedule.Execute(() => flash.AddToClassList("stage-flash-out")).StartingIn(60);
            flash.schedule.Execute(() => flash.RemoveFromHierarchy()).StartingIn(700);
        }

        private void Shake()
        {
            var target = _root.Q(className: "gear-root");
            var offsets = new[] { 10, -9, 7, -6, 4, -2, 0 };
            for (var step = 0; step < offsets.Length; step++)
            {
                var x = offsets[step];
                target.schedule.Execute(() => target.style.translate = new Translate(x, 0)).StartingIn(step * 45);
            }
        }

        /// <summary>The GM's notes for the scene, saved when the field loses focus.</summary>
        private void RenderNotes()
        {
            _right.Add(Caption("NOTES"));
            var notes = new TextField { value = _session.Notes, multiline = true, maxLength = 4000 };
            notes.AddToClassList("sheet-input");
            notes.AddToClassList("session-notes");
            notes.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (notes.value != _session.Notes)
                {
                    Change(session => session.With(notes: notes.value));
                }
            });
            _right.Add(notes);
        }

        /// <summary>Area-map detection: both sides' team checks under the chosen conditions.</summary>
        private void RenderArea()
        {
            _right.Add(Caption("DETECTION  ·  AREA MAP"));
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            row.Add(Small(_urban ? "URBAN" : "FIELD", () =>
            {
                _urban = !_urban;
                Render();
            }));
            row.Add(Small(AreaConditions.LightNames[_light], () =>
            {
                _light = (_light + 1) % 4;
                Render();
            }));
            row.Add(Small(AreaConditions.GroundNames[_ground + 1], () =>
            {
                _ground = _ground == 1 ? -1 : _ground + 1;
                Render();
            }));
            row.Add(Small(AreaConditions.AlertNames[_alert + 1], () =>
            {
                _alert = _alert == 1 ? -1 : _alert + 1;
                Render();
            }));
            row.Add(Small("DETECT", () => Change(session =>
                AreaRules.Detect(session, new AreaConditions(_urban, _light, _ground, _alert), SheetOf, Rules, _random)), primary: true));
            _right.Add(row);
        }

        /// <summary>The TRS: a builder while none runs, the track with everyone's marker while one does.</summary>
        private void RenderTrs()
        {
            var track = _session.Trs;
            if (track == null)
            {
                _right.Add(Caption("TRS  ·  TARGET RANGE SYSTEM"));
                var title = new TextField { value = _trsTitle, maxLength = 60 };
                title.AddToClassList("sheet-input");
                title.RegisterValueChangedCallback(change => _trsTitle = change.newValue);
                _right.Add(title);
                var skills = Gundog.Skills.ToList();
                for (var index = 0; index < _trsRanges.Count; index++)
                {
                    var slot = index;
                    var range = _trsRanges[slot];
                    var row = Row();
                    row.style.marginTop = 4;
                    row.Add(Tag($"R-{_trsRanges.Count - slot}", "text-label"));
                    var skill = new DropdownField(skills.Select(entry => entry.Name).ToList(),
                        Math.Max(0, skills.FindIndex(entry => entry.SkillId == range.Skill)));
                    skill.AddToClassList("sheet-dropdown");
                    skill.style.width = 130;
                    skill.style.marginLeft = 6;
                    skill.RegisterValueChangedCallback(_ =>
                        _trsRanges[slot] = (skills[Math.Max(0, skill.index)].SkillId, _trsRanges[slot].Modifier, _trsRanges[slot].Cells));
                    row.Add(skill);
                    row.Add(Step("−", () =>
                    {
                        _trsRanges[slot] = (_trsRanges[slot].Skill, _trsRanges[slot].Modifier - 10, _trsRanges[slot].Cells);
                        Render();
                    }));
                    row.Add(Tag(range.Modifier.ToString("+0;-0;±0"), "skill-level"));
                    row.Add(Step("+", () =>
                    {
                        _trsRanges[slot] = (_trsRanges[slot].Skill, _trsRanges[slot].Modifier + 10, _trsRanges[slot].Cells);
                        Render();
                    }));
                    row.Add(Step(range.Cells.ToString(), () =>
                    {
                        _trsRanges[slot] = (_trsRanges[slot].Skill, _trsRanges[slot].Modifier, _trsRanges[slot].Cells == 4 ? 5 : 4);
                        Render();
                    }));
                    _right.Add(row);
                }

                var start = Row();
                start.style.marginTop = 6;
                start.Add(Tag("LIMIT", "text-label"));
                start.Add(Step("−", () =>
                {
                    _trsLimit = Math.Max(1, _trsLimit - 1);
                    Render();
                }));
                start.Add(Tag(_trsLimit.ToString(), "stepper-value"));
                start.Add(Step("+", () =>
                {
                    _trsLimit = Math.Min(10, _trsLimit + 1);
                    Render();
                }));
                start.Add(new VisualElement { style = { flexGrow = 1 } });
                start.Add(Small("START TRS", () => Change(session => TrsRules.Start(session,
                    string.IsNullOrWhiteSpace(_trsTitle) ? "TRS" : _trsTitle.Trim(),
                    _trsRanges.Select(range => new TrsRange(range.Skill, range.Modifier, range.Cells)), _trsLimit)), primary: true));
                _right.Add(start);
                return;
            }

            _right.Add(Caption($"TRS  ·  {track.Title.ToUpperInvariant()}  ·  LIMIT {track.Elapsed}/{track.Limit}"));
            for (var index = 0; index < track.Ranges.Count; index++)
            {
                var range = track.Ranges[index];
                var row = Row();
                row.style.marginBottom = 3;
                row.Add(Tag($"{TrsRules.RangeName(track, index)}  {Gundog.FindSkill(range.Skill).Name} {range.Modifier:+0;-0;±0}", "trs-label"));
                for (var cell = 0; cell < range.Cells; cell++)
                {
                    var box = new VisualElement();
                    box.AddToClassList("trs-cell");
                    var here = track.Runners.Where(runner => !runner.Done && runner.Range == index && runner.Cell == cell)
                        .Select(runner => Initials(_session.Token(runner.TokenId).Name)).ToList();
                    if (here.Count > 0)
                    {
                        box.AddToClassList("trs-cell-on");
                        box.Add(Tag(string.Join(" ", here), "trs-marker"));
                    }

                    row.Add(box);
                }

                _right.Add(row);
            }

            foreach (var runner in track.Runners)
            {
                var token = _session.Tokens.FirstOrDefault(entry => entry.TokenId == runner.TokenId);
                if (token == null)
                {
                    continue;
                }

                var row = Row();
                row.Add(Tag(token.Name, "palette-name"));
                row.Add(new VisualElement { style = { flexGrow = 1 } });
                if (runner.Done)
                {
                    row.Add(Tag("CLEAR", "text-accent"));
                }
                else if (runner.Stopped || track.TimeUp || token.Out)
                {
                    row.Add(Tag("STOPPED", "text-label"));
                }
                else
                {
                    var id = runner.TokenId;
                    row.Add(Small(runner.Rolls > 0 ? $"ROLL (−{10 * runner.Rolls})" : "ROLL",
                        () => Change(session => TrsRules.Roll(session, id, SheetOf, Rules, _random))));
                }

                _right.Add(row);
            }

            var actions = Row();
            actions.style.marginTop = 6;
            if (!track.TimeUp)
            {
                actions.Add(Small("NEXT LIMIT", () => Change(TrsRules.NextLimit), primary: true));
            }

            actions.Add(Small("END TRS", () => Change(TrsRules.End)));
            _right.Add(actions);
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

        /// <summary>The weapon's rounds and RELOAD, and the medicine the token carries, for the target or itself.</summary>
        private void RenderSupplies(SessionToken token, SessionToken target)
        {
            if (token.Limited)
            {
                var ammo = Row();
                ammo.Add(Tag($"AMMO {token.Rounds} + {token.Reserve}", token.Rounds == 0 ? "text-danger" : "text-label"));
                ammo.Add(new VisualElement { style = { flexGrow = 1 } });
                ammo.Add(Small("RELOAD", () =>
                {
                    if (IsPlayer)
                    {
                        Act(new TableCommand(TableCommand.Reload, token.TokenId));
                        return;
                    }

                    Change(session => GmTable.Spend(GmTable.Reload(session, token.TokenId), token.TokenId));
                }));
                _right.Add(ammo);
            }

            var carried = token.Meds.Where(med => med.Left > 0).ToList();
            if (carried.Count == 0)
            {
                return;
            }

            var patient = target != null && GmRules.Squares(token, target) <= 1 ? target : token;
            _right.Add(Caption("MEDICINE  ·  ON " + (patient == token ? "SELF" : patient.Name.ToUpperInvariant())));
            foreach (var med in carried)
            {
                var itemId = med.ItemId;
                var row = new Button(() =>
                {
                    if (IsPlayer)
                    {
                        Act(new TableCommand(TableCommand.Aid, token.TokenId, targetId: patient.TokenId, artKey: itemId));
                        return;
                    }

                    Change(session => GmTable.Spend(GmTable.Aid(session, token.TokenId, patient.TokenId, itemId, SheetOf, Rules,
                        _random, _modifier), token.TokenId));
                });
                row.AddToClassList("palette-row");
                row.Add(Tag(Catalog.TryGetValue(itemId, out var item) ? item.Name : itemId, "palette-name"));
                row.Add(new VisualElement { style = { flexGrow = 1 } });
                row.Add(Tag((med.Kit ? "Medicine" : $"bleed −{med.Stops}D6") + $"  ×{med.Left}", "art-timing"));
                _right.Add(row);
            }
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
            if (IsPlayer)
            {
                return;
            }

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
                if (!_rewards.ContainsKey(id))
                {
                    _rewards[id] = new List<string>();
                }

                foreach (var itemId in _rewards[id].ToList())
                {
                    var given = Row();
                    var item = itemId;
                    given.Add(Step("×", () =>
                    {
                        _rewards[id].Remove(item);
                        Render();
                    }));
                    given.Add(Tag(Catalog.TryGetValue(item, out var definition) ? definition.Name : item, "palette-name"));
                    _right.Add(given);
                }

                var matches = _itemSearch.Trim().Length < 2
                    ? new List<ItemDefinition>()
                    : Catalog.Values.Where(definition => definition.Name.IndexOf(_itemSearch.Trim(),
                            StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(definition => definition.Name.Length).Take(30).ToList();
                if (matches.Count > 0)
                {
                    var give = Row();
                    var pick = new DropdownField(matches.Select(definition =>
                        $"{definition.Name}  ({definition.Width}×{definition.Height})").ToList(), 0);
                    pick.AddToClassList("sheet-dropdown");
                    pick.style.width = 230;
                    give.Add(pick);
                    give.Add(Small("GIVE", () =>
                    {
                        _rewards[id].Add(matches[Math.Max(0, pick.index)].ItemId);
                        Render();
                    }));
                    _right.Add(give);
                }
            }

            _right.Add(Caption("FIND AN ITEM TO GIVE"));
            var search = new TextField { value = _itemSearch, maxLength = 40 };
            search.AddToClassList("sheet-input");
            search.RegisterCallback<FocusOutEvent>(_ =>
            {
                _itemSearch = search.value;
                Render();
            });
            _right.Add(search);
            _right.Add(Muted("Type part of a name and click away; a GIVE picker appears under each character."));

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

            if (Online)
            {
                // the server writes every result into its owner's cloud save, all or none
                _ = SendTable(TableProtocol.Settle(_session.Tokens.Where(token => token.IsPc).Select(token =>
                {
                    var choice = _settle.TryGetValue(token.TokenId, out var entry)
                        ? entry
                        : (Status: token.Out ? CharacterSheet.Downed : CharacterSheet.Active, Xp: 0, Roubles: 0);
                    return new TableProtocol.SettleEntry(token.TokenId, choice.Status, choice.Xp, choice.Roubles,
                        _rewards.TryGetValue(token.TokenId, out var items) ? items : null);
                }).ToList()));
                _settling = false;
                _settle.Clear();
                _rewards.Clear();
                Say("Settling on the server…");
                Render();
                return;
            }

            try
            {
                var away = _session.Tokens.FirstOrDefault(token => token.IsPc && !session.Repository.Exists(token.ProfileId));
                if (away != null)
                {
                    throw new ValidationException($"{away.Name} is not a character on this PC: this table was played online. " +
                        "Open it online again to settle it.");
                }

                var settled = new List<string>();
                foreach (var token in _session.Tokens.Where(token => token.IsPc))
                {
                    var profile = session.Repository.Load(token.ProfileId);
                    if (profile.Status == CharacterSheet.AtTable)
                    {
                        throw new ValidationException($"{profile.DisplayName} is at an online GM table; settle that table online.");
                    }

                    if (profile.Status == CharacterSheet.OnExpedition)
                    {
                        throw new ValidationException($"{profile.DisplayName} is out on an expedition; bring them back first.");
                    }

                    var choice = _settle.TryGetValue(token.TokenId, out var entry)
                        ? entry
                        : (Status: token.Out ? CharacterSheet.Downed : CharacterSheet.Active, Xp: 0, Roubles: 0);
                    var items = _rewards.TryGetValue(token.TokenId, out var rewards) ? rewards : new List<string>();
                    var after = GmRules.Settle(profile, token, choice.Status, choice.Xp, choice.Roubles, items, Catalog, Gear);
                    if (session.Profile.ProfileId == after.ProfileId)
                    {
                        session.Commit(after);
                    }
                    else
                    {
                        session.Repository.Save(after);
                    }

                    settled.Add($"{after.DisplayName}: {choice.Status}, +{choice.Xp} XP, +{choice.Roubles:N0} roubles" +
                        (items.Count > 0 ? ", " + string.Join(", ", items.Select(item => Catalog[item].Name)) : "") + ".");
                }

                var closed = _session.With(closed: true, log: _session.Log.Concat(new[] { "— Session settled —" }).Concat(settled));
                Repository.Save(closed);
                _session = closed;
                _settling = false;
                _settle.Clear();
                _rewards.Clear();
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
