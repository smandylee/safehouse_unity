using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Safehouse.Data;
using Safehouse.UI.Chrome;
using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The SETTINGS screen: where the game keeps its data, and the CLOUD SAVE - signing in to a Safehouse server
    /// and keeping this data folder in step with it (every two minutes while signed in, and on SYNC NOW).
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class SettingsScreenController : MonoBehaviour
    {
        private const float AutoSyncSeconds = 120f;

        private VisualElement _root;
        private Label _labelDataFolder;
        private Button _buttonOpenFolder;
        private Label _labelStatus;

        private VisualElement _cloud;
        private string _server = "skysafehouse.duckdns.org";
        private string _name = "";
        private string _password = "";
        private string _invite = "";
        private string _cloudMessage = "";
        private bool _cloudBad;
        private bool _busy;
        private SyncReport _lastReport;
        private float _nextSync = AutoSyncSeconds;

        private static string DataFolder => GearScreenController.Current?.Session?.Repository?.DataFolder;

        private void OnEnable()
        {
            _root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(_root);
            HelpOverlay.Attach(_root, "settings");
            _root.style.alignItems = Align.Center;
            _root.style.justifyContent = Justify.Center;

            _labelDataFolder = _root.Q<Label>("label-data-folder");
            _buttonOpenFolder = _root.Q<Button>("button-open-folder");
            _labelStatus = _root.Q<Label>("label-status");

            _root.Q<Button>("navtab-character").clicked += () => ScreenNavigator.Go("character");
            _root.Q<Button>("navtab-gear").clicked += () => ScreenNavigator.Go("gear");
            _root.Q<Button>("navtab-traders").clicked += () => ScreenNavigator.Go("traders");
            _root.Q<Button>("navtab-hideout").clicked += () => ScreenNavigator.Go("hideout");
            _root.Q<Button>("navtab-scavenge").clicked += () => ScreenNavigator.Go("scavenge");
            _root.Q<Button>("navtab-quests").clicked += () => ScreenNavigator.Go("quests");
            _root.Q<Button>("navtab-session").clicked += () => ScreenNavigator.Go("session");
            _buttonOpenFolder.clicked += OpenDataFolder;

            var game = Card();
            game.Add(Text("GAME", "text-label"));
            game.Add(Note("Safehouse " + Application.version));
            var window = Row();
            window.Add(Button("FULL SCREEN", () => Screen.SetResolution(
                Display.main.systemWidth, Display.main.systemHeight, FullScreenMode.FullScreenWindow)));
            window.Add(Button("WINDOW", () => Screen.SetResolution(1440, 900, FullScreenMode.Windowed)));
            window.Add(Button("QUIT GAME", Application.Quit, primary: true));
            game.Add(window);
            var dataCard = _labelDataFolder.parent;
            dataCard.parent.Insert(dataCard.parent.IndexOf(dataCard) + 1, game);

            var panel = new FacetedPanel();
            panel.style.width = 460;
            panel.style.flexShrink = 0;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.paddingLeft = panel.style.paddingRight = panel.style.paddingTop = panel.style.paddingBottom = 14;
            _cloud = new ScrollView();
            _cloud.style.flexGrow = 1;
            panel.Add(_cloud);
            _labelDataFolder.GetFirstAncestorOfType<FacetedPanel>().parent.Add(panel);

            ScreenNavigator.Register("settings", Show, Hide);
            Hide();
        }

        private void OnDisable()
        {
            ScreenNavigator.Unregister("settings");
        }

        public void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            Refresh();
        }

        public void Hide()
        {
            _root.style.display = DisplayStyle.None;
        }

        private void Update()
        {
            _nextSync -= Time.unscaledDeltaTime;
            if (_nextSync > 0)
            {
                return;
            }

            _nextSync = AutoSyncSeconds;
            var folder = DataFolder;
            if (folder != null && !_busy && CloudLink.Load(folder).SignedIn)
            {
                _ = Sync(ConflictChoice.Ask, quiet: true);
            }
        }

        private void Refresh()
        {
            _labelDataFolder.text = DataFolder ?? ProfileRepository.DefaultFolder;
            _labelStatus.text = "";
            RenderCloud();
        }

        // ---- the cloud save ----

        private void RenderCloud()
        {
            _cloud.Clear();
            _cloud.Add(Text("CLOUD SAVE", "text-section"));
            _cloud.Add(Note("Keep your characters, stash and hideout on a Safehouse server, to play on another PC and to " +
                "bring them to GM sessions. Play still works without the server; it catches up on the next sync."));

            var folder = DataFolder;
            if (folder == null)
            {
                _cloud.Add(Note("Saving is unavailable, so there is nothing to sync."));
                return;
            }

            var link = CloudLink.Load(folder);
            if (link.SignedIn)
            {
                var card = Card();
                card.Add(Text("SIGNED IN", "text-label"));
                card.Add(Text($"{link.Player}  ·  {link.Server}", "text-mono"));
                card.Add(Note(link.LastSync > 0
                    ? "Last sync " + DateTimeOffset.FromUnixTimeSeconds((long)link.LastSync).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                      + $". Syncs every {AutoSyncSeconds / 60:0} minutes while the game runs."
                    : "Not synced yet."));
                var row = Row();
                row.Add(Button("SYNC NOW", () => _ = Sync(ConflictChoice.Ask), primary: true));
                row.Add(Button("SIGN OUT", () => _ = SignOut()));
                card.Add(row);
                _cloud.Add(card);

                if (_lastReport != null && _lastReport.Conflicts.Count > 0)
                {
                    var clash = Card();
                    clash.Add(Text($"{_lastReport.Conflicts.Count} FILE(S) CHANGED ON BOTH SIDES", "text-danger"));
                    clash.Add(Note("These changed here and on the server (another PC) since the last sync, so neither copy " +
                        "was overwritten. Choose which to keep; the other is saved in the data folder's recovery/."));
                    foreach (var path in _lastReport.Conflicts.Take(8))
                    {
                        clash.Add(Text(Describe(path), "text-mono"));
                    }

                    var choose = Row();
                    choose.Add(Button("USE THE SERVER'S", () => _ = Sync(ConflictChoice.UseServer)));
                    choose.Add(Button("KEEP THIS PC'S", () => _ = Sync(ConflictChoice.KeepLocal)));
                    clash.Add(choose);
                    _cloud.Add(clash);
                }
            }
            else
            {
                var card = Card();
                card.Add(Text("SERVER", "text-label"));
                card.Add(Field(link.Server == null ? _server : link.Server.TrimEnd('/'), value => _server = value));
                card.Add(Text("NAME", "text-label"));
                card.Add(Field(_name.Length == 0 ? link.Player ?? "" : _name, value => _name = value));
                card.Add(Text("PASSWORD", "text-label"));
                card.Add(Field("", value => _password = value, password: true));
                card.Add(Text("INVITE CODE  ·  only to create an account", "text-label"));
                card.Add(Field(_invite, value => _invite = value));
                var row = Row();
                row.Add(Button("SIGN IN", () => _ = SignIn(register: false), primary: true));
                row.Add(Button("CREATE ACCOUNT", () => _ = SignIn(register: true)));
                card.Add(row);
                card.Add(Note("The first sign-in on a PC that already has its own saves may find files on both sides; " +
                    "you will be asked which to keep."));
                _cloud.Add(card);
            }

            if (_cloudMessage.Length > 0)
            {
                var message = Note(_cloudMessage);
                message.EnableInClassList("text-danger", _cloudBad);
                _cloud.Add(message);
            }
        }

        /// <summary>"saves/…json" as the character's name where the file still reads, else the path.</summary>
        private static string Describe(string path)
        {
            if (path == "account.json")
            {
                return "Hideout and character list (account.json)";
            }

            var characters = GearScreenController.Current?.Session?.Characters();
            var id = path.StartsWith("saves/", StringComparison.Ordinal) ? path.Substring(6, 32) : null;
            var match = characters?.FirstOrDefault(profile => profile.ProfileId == id);
            return match != null ? $"Character {match.DisplayName}" : path;
        }

        private async Task SignIn(bool register)
        {
            if (_busy)
            {
                return;
            }

            var folder = DataFolder;
            var name = (_name ?? "").Trim();
            var password = _password ?? "";
            var server = _server; // drawing the panel again puts the remembered address back in the field
            var invite = _invite;
            Busy("Connecting…");
            try
            {
                using (var client = new CloudClient(server))
                {
                    await client.Check();
                    if (register)
                    {
                        await client.Register(name, password, invite);
                    }

                    var player = await client.Login(name, password);
                    var link = CloudLink.Load(folder);
                    link.Attach(client.Server, player, client.Token);
                    link.Save(folder);
                }

                _password = "";
                _busy = false;
                await Sync(ConflictChoice.Ask);
            }
            catch (Exception error) when (error is CloudException || error is StorageException || error is Newtonsoft.Json.JsonException)
            {
                Done(error.Message, bad: true);
            }
        }

        private async Task SignOut()
        {
            var folder = DataFolder;
            var link = CloudLink.Load(folder);
            try
            {
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    await client.Logout();
                }
            }
            catch (CloudException)
            {
                // signing out here still works when the server cannot be reached
            }

            link.Token = null;
            link.Save(folder);
            _lastReport = null;
            Done("Signed out. This PC keeps its saves.");
        }

        private async Task Sync(ConflictChoice choice, bool quiet = false)
        {
            var folder = DataFolder;
            if (_busy || folder == null)
            {
                return;
            }

            var link = CloudLink.Load(folder);
            if (!link.SignedIn)
            {
                return;
            }

            if (!quiet)
            {
                Busy("Syncing…");
            }

            _busy = true;
            try
            {
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    var report = await new CloudSync(folder, client, link).Run(choice);
                    _lastReport = report;
                    var reload = report.ChangedHere ? GearScreenController.Current?.ReloadFromDisk() : null;
                    var expired = report.Problems.Any(problem => problem.Contains("Sign in"));
                    if (expired)
                    {
                        link.Token = null;
                        link.Save(folder);
                    }

                    Done(expired ? "The sign-in has expired. Sign in again."
                        : report.Summary + (report.Problems.Count > 0 ? "\n" + string.Join("\n", report.Problems.Take(4)) : "")
                          + (reload != null ? "\n" + reload : ""),
                        bad: expired || report.Problems.Count > 0 || report.Conflicts.Count > 0, quiet);
                }
            }
            catch (Exception error) when (error is CloudException || error is StorageException || error is System.IO.IOException
                || error is Newtonsoft.Json.JsonException)
            {
                Done(error.Message, bad: true, quiet);
            }
        }

        private void Busy(string message)
        {
            _busy = true;
            _cloudMessage = message;
            _cloudBad = false;
            RenderCloud();
        }

        private void Done(string message, bool bad = false, bool quiet = false)
        {
            _busy = false;
            if (quiet && !bad)
            {
                return; // a background sync that went fine says nothing
            }

            _cloudMessage = message;
            _cloudBad = bad;
            if (_root.style.display != DisplayStyle.None)
            {
                RenderCloud();
            }
        }

        // ---- small builders ----

        private static Label Text(string text, string className)
        {
            var label = new Label(text);
            label.AddToClassList(className);
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private static Label Note(string text)
        {
            var label = Text(text, "text-muted");
            label.style.fontSize = 11;
            label.style.marginTop = 4;
            label.style.marginBottom = 6;
            return label;
        }

        private static VisualElement Card()
        {
            var card = new VisualElement();
            card.AddToClassList("card");
            card.style.paddingLeft = card.style.paddingRight = 12;
            card.style.paddingTop = card.style.paddingBottom = 10;
            card.style.marginBottom = 10;
            return card;
        }

        private static VisualElement Row()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.marginTop = 8;
            return row;
        }

        private static TextField Field(string value, Action<string> changed, bool password = false)
        {
            var field = new TextField { value = value, isPasswordField = password, maxLength = 128 };
            field.AddToClassList("sheet-input");
            field.style.marginTop = 2;
            field.style.marginBottom = 6;
            changed(value);
            field.RegisterValueChangedCallback(change => changed(change.newValue));
            return field;
        }

        private static Button Button(string text, Action action, bool primary = false)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList(primary ? "btn-primary" : "btn-outline");
            button.style.marginRight = 6;
            button.style.height = 28;
            button.style.fontSize = 11;
            return button;
        }

        private void OpenDataFolder()
        {
            var path = DataFolder ?? ProfileRepository.DefaultFolder;
            try
            {
                if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
                }
                else
                {
                    Application.OpenURL($"file://{path}");
                }

                _labelStatus.text = "Opened the data folder.";
            }
            catch (Exception error)
            {
                _labelStatus.text = $"Could not open folder: {error.Message}";
                _labelStatus.EnableInClassList("text-danger", true);
            }
        }
    }
}
