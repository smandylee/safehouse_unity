using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Safehouse.Data;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The first screen of the game: sign in, make an account, or carry on with the one used last. It syncs the
    /// account's saves before the game opens them, and only lets someone play offline whose saves are on this PC.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class TitleScreenController : MonoBehaviour
    {
        public const string SceneName = "Title";
        public const string GameScene = "Gear";
        public const string DefaultServer = "skysafehouse.duckdns.org";

        private static string ServerKey => ProfileRepository.PrefsKey("Safehouse.Server");
        private static string PlayerKey => ProfileRepository.PrefsKey("Safehouse.Player");

        private enum Page
        {
            Continue,
            SignIn,
            Create,
            Conflict,
            Trouble,
        }

        private VisualElement _panel;
        private Page _page;
        private GameAccount _account;
        private string _server;
        private string _name = "";
        private string _password = "";
        private string _repeat = "";
        private string _invite = "";
        private string _message = "";
        private bool _bad;
        private bool _busy;

        private static string BaseFolder => ProfileRepository.DefaultFolder;

        private void OnEnable()
        {
            var root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(root);
            root.style.alignItems = Align.Center;
            root.style.justifyContent = Justify.Center;
            root.Q<Label>("title-version").text = "Safehouse " + Application.version;
            _panel = root.Q<VisualElement>("title-panel");

            GameAccount.Current = null;
            _server = PlayerPrefs.GetString(ServerKey, DefaultServer);
            _name = PlayerPrefs.GetString(PlayerKey, "");
            var known = GameAccount.Known(BaseFolder);
            _account = known.FirstOrDefault(account => account.Player.Equals(_name, StringComparison.OrdinalIgnoreCase)
                && SameServer(account.Server, _server))
                ?? (_name.Length == 0 ? known.FirstOrDefault(account => account.SignedIn) : null);
            _page = _account != null && _account.SignedIn ? Page.Continue : _account != null || known.Count > 0 ? Page.SignIn : Page.Create;
            Render();
        }

        private static bool SameServer(string one, string other)
        {
            try
            {
                return CloudClient.Normalize(one) == CloudClient.Normalize(other);
            }
            catch (CloudException)
            {
                return false;
            }
        }

        // ---- drawing ----

        private void Render()
        {
            _panel.Clear();
            switch (_page)
            {
                case Page.Continue:
                    Heading("WELCOME BACK");
                    _panel.Add(Text(_account.Player, "title-player"));
                    Action("CONTINUE", () => _ = Resume(), true);
                    Action("USE ANOTHER ACCOUNT", () => Show(Page.SignIn));
                    break;
                case Page.SignIn:
                    Heading("SIGN IN");
                    Input("NAME", "title-field-name", _name, value => _name = value);
                    Input("PASSWORD", "title-field-password", _password, value => _password = value, true);
                    Server();
                    Action("SIGN IN", () => _ = SignIn(false), true);
                    Action("CREATE A NEW ACCOUNT", () => Show(Page.Create));
                    break;
                case Page.Create:
                    Heading("CREATE AN ACCOUNT");
                    Input("NAME  ·  3 to 24 letters, digits, - or _", "title-field-name", _name, value => _name = value);
                    Input("PASSWORD  ·  at least 8 characters, used nowhere else", "title-field-password", _password, value => _password = value, true);
                    Input("PASSWORD AGAIN", "title-field-repeat", _repeat, value => _repeat = value, true);
                    Input("INVITE CODE  ·  from whoever runs the server", "title-field-invite", _invite, value => _invite = value);
                    Server();
                    Action("CREATE ACCOUNT", () => _ = SignIn(true), true);
                    Action("I ALREADY HAVE AN ACCOUNT", () => Show(Page.SignIn));
                    break;
                case Page.Conflict:
                    Heading("SAVES CHANGED ON BOTH SIDES");
                    _panel.Add(Text($"{_account.Report.Conflicts.Count} file(s) changed on this PC and on the server (another PC) since " +
                        "they were last in step. Choose which to keep; the one replaced here is kept in the save folder's recovery folder.", "title-note"));
                    Action("USE THE SERVER'S", () => _ = Settle(ConflictChoice.UseServer), true);
                    Action("KEEP THIS PC'S", () => _ = Settle(ConflictChoice.KeepLocal));
                    break;
                case Page.Trouble:
                    Heading("CANNOT SYNC");
                    Action("TRY AGAIN", () => _ = Resume(), true);
                    if (_account.HasSaves)
                    {
                        Action("PLAY OFFLINE", Enter);
                    }

                    Action("BACK", () => Show(_account.SignedIn ? Page.Continue : Page.SignIn));
                    break;
            }

            var message = Text(_message, "title-message");
            message.name = "title-message";
            message.EnableInClassList("text-danger", _bad);
            _panel.Add(message);
            Action("QUIT", Application.Quit);
            _panel.SetEnabled(!_busy);
        }

        private void Show(Page page)
        {
            _page = page;
            _password = _repeat = "";
            Say("");
        }

        private void Say(string text, bool bad = false)
        {
            _message = text;
            _bad = bad;
            Render();
        }

        private void Heading(string text) => _panel.Add(Text(text, "title-heading"));

        private static Label Text(string text, string className)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(className);
            return label;
        }

        private void Input(string caption, string name, string value, Action<string> changed, bool password = false)
        {
            _panel.Add(Text(caption, "text-label"));
            var field = new TextField { name = name, value = value, isPasswordField = password, maxLength = 128 };
            field.AddToClassList("sheet-input");
            field.AddToClassList("title-field");
            field.RegisterValueChangedCallback(change => changed(change.newValue));
            field.RegisterCallback<KeyDownEvent>(key =>
            {
                if (key.keyCode == KeyCode.Return || key.keyCode == KeyCode.KeypadEnter)
                {
                    _ = SignIn(_page == Page.Create);
                }
            }, TrickleDown.TrickleDown);
            _panel.Add(field);
        }

        private void Server() => Input("SERVER", "title-field-server", _server, value => _server = value);

        private void Action(string text, Action clicked, bool primary = false)
        {
            var button = new Button(clicked) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList(primary ? "btn-primary" : "btn-outline");
            button.AddToClassList("title-button");
            _panel.Add(button);
        }

        // ---- signing in ----

        private async Task SignIn(bool register)
        {
            if (_busy)
            {
                return;
            }

            if (register && _password != _repeat)
            {
                Say("The two passwords are not the same.", true);
                return;
            }

            var made = false;
            await Try(register ? "Creating the account…" : "Signing in…", async () =>
            {
                _account = await GameAccount.SignIn(BaseFolder, _server, (_name ?? "").Trim(), _password ?? "", (_invite ?? "").Trim(), register);
                made = true;
                PlayerPrefs.SetString(ServerKey, _server);
                PlayerPrefs.SetString(PlayerKey, _account.Player);
                PlayerPrefs.Save();
            });
            if (made)
            {
                _password = _repeat = "";
                Arrive();
            }
        }

        private async Task Resume()
        {
            var done = false;
            await Try("Syncing…", async () =>
            {
                await _account.Sync(ConflictChoice.Ask);
                done = true;
            });
            if (done)
            {
                Arrive();
            }
        }

        private async Task Settle(ConflictChoice choice)
        {
            var done = false;
            await Try("Syncing…", async () =>
            {
                await _account.Sync(choice);
                done = true;
            });
            if (done)
            {
                Arrive();
            }
        }

        private async Task Try(string busy, Func<Task> work)
        {
            if (_busy)
            {
                return;
            }

            _busy = true;
            Say(busy);
            try
            {
                await work();
                _busy = false;
            }
            catch (Exception error) when (error is CloudException || error is StorageException || error is IOException
                || error is UnauthorizedAccessException || error is Newtonsoft.Json.JsonException)
            {
                _busy = false;
                if (this == null)
                {
                    return; // the game was closed meanwhile
                }

                var refused = (error as CloudException)?.Status;
                if (_account != null && _page != Page.SignIn && _page != Page.Create)
                {
                    _page = refused == HttpStatusCode.Unauthorized ? Page.SignIn : Page.Trouble;
                }
                else if (refused == null && error is CloudException && _page == Page.SignIn)
                {
                    // out of reach: an account whose saves are here can still be played
                    var here = GameAccount.Known(BaseFolder).FirstOrDefault(account => account.HasSaves && account.SignedIn
                        && account.Player.Equals((_name ?? "").Trim(), StringComparison.OrdinalIgnoreCase) && SameServer(account.Server, _server));
                    if (here != null)
                    {
                        _account = here;
                        _page = Page.Trouble;
                    }
                }

                Say(refused == HttpStatusCode.Unauthorized && _page == Page.SignIn && _password.Length == 0
                    ? "The sign-in has expired. Sign in again." : error.Message, true);
            }
        }

        /// <summary>Synced: into the game, unless something about the saves has to be settled first.</summary>
        private void Arrive()
        {
            if (this == null)
            {
                return;
            }

            if (_account.Report.Conflicts.Count > 0)
            {
                _page = Page.Conflict;
                Say("");
            }
            else if (_account.Report.Problems.Count > 0)
            {
                // without all of its saves the account would look like a new one
                _page = Page.Trouble;
                Say(string.Join("\n", _account.Report.Problems.Take(3)), true);
            }
            else
            {
                Enter();
            }
        }

        private void Enter()
        {
            GameAccount.Current = _account;
            SceneManager.LoadScene(GameScene);
        }
    }
}
