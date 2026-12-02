using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Safehouse.Data;
using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The GM screen: invites, players and the record of what GMs did. It only asks; the server decides, and
    /// refuses anyone whose account is not a GM's whatever this screen shows.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class GmScreenController : MonoBehaviour
    {
        private VisualElement _root;
        private ScrollView _invites;
        private ScrollView _players;
        private ScrollView _record;
        private Label _message;
        private JObject _state;
        private int _uses = 1;
        private bool _busy;
        private string _sure;      // the action waiting for a second click
        private string _secret;    // a code or password shown until the screen is left
        private string _secretFor;

        private void OnEnable()
        {
            _root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(_root);
            HelpOverlay.Attach(_root, "gm");
            AddTab(_root, "gm");
            _root.style.alignItems = Align.Center;
            _root.style.justifyContent = Justify.Center;
            _invites = _root.Q<ScrollView>("gm-invites");
            _players = _root.Q<ScrollView>("gm-players");
            _record = _root.Q<ScrollView>("gm-record");
            _message = _root.Q<Label>("gm-message");
            foreach (var name in new[] { "character", "gear", "hideout", "traders", "scavenge", "quests", "session", "settings" })
            {
                var screen = name;
                _root.Q<Button>("navtab-" + screen).clicked += () => ScreenNavigator.Go(screen);
            }

            ScreenNavigator.Register("gm", Show, Hide);
            Hide();
        }

        private void OnDisable() => ScreenNavigator.Unregister("gm");

        /// <summary>The GM tab in a screen's top bar, for GM accounts only.</summary>
        public static void AddTab(VisualElement root, string screen)
        {
            var session = root.Q<Button>("navtab-session");
            if (session == null || GameAccount.Current == null || !GameAccount.Current.IsGm)
            {
                return;
            }

            var tab = new Button(() => ScreenNavigator.Go("gm")) { name = "navtab-gm", text = "GM" };
            tab.AddToClassList("navtab");
            tab.EnableInClassList("navtab-active", screen == "gm");
            session.parent.Insert(session.parent.IndexOf(session) + 1, tab);
        }

        private void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            Say("");
            Render();
            _ = Load();
        }

        private void Hide()
        {
            _secret = _secretFor = _sure = null; // a code or password is never left on the screen
            _root.style.display = DisplayStyle.None;
        }

        private void Say(string text, bool bad = false)
        {
            _message.text = text;
            _message.EnableInClassList("text-danger", bad);
        }

        // ---- talking to the server ----

        private Task Load() => Ask(async client => _state = await client.Gm("state", null));

        private Task Do(string action, JObject body, Action<JObject> then = null) => Ask(async client =>
        {
            var answer = await client.Gm(action, body);
            then?.Invoke(answer);
            _state = await client.Gm("state", null);
        });

        private async Task Ask(Func<CloudClient, Task> work)
        {
            var account = GameAccount.Current;
            if (_busy || account == null)
            {
                return;
            }

            _busy = true;
            _sure = null;
            try
            {
                var link = CloudLink.Load(account.Folder);
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    await work(client);
                }
            }
            catch (Exception error) when (error is CloudException || error is Newtonsoft.Json.JsonException)
            {
                if (this != null)
                {
                    Say((error as CloudException)?.Status == HttpStatusCode.Unauthorized
                        ? "Not signed in. Go to the title screen and sign in again." : error.Message, true);
                }
            }

            _busy = false;
            if (this != null)
            {
                Render();
            }
        }

        // ---- drawing ----

        private void Render()
        {
            _invites.Clear();
            var row = Row();
            row.Add(Text("For how many people", "text-muted"));
            row.Add(Grow());
            row.Add(Small("−", () => { _uses = Math.Max(1, _uses - 1); Render(); }));
            row.Add(Text(_uses.ToString(), "stepper-value"));
            row.Add(Small("+", () => { _uses = Math.Min(20, _uses + 1); Render(); }));
            _invites.Add(row);
            _invites.Add(Small("MAKE AN INVITE CODE", () => _ = Do("invite", new JObject { ["uses"] = _uses }, answer =>
            {
                _secret = answer.Value<string>("code");
                _secretFor = $"Invite code for {_uses} account(s). It is shown only now: copy it and send it privately.";
            }), true));
            if (_secret != null)
            {
                var card = Card();
                card.Add(Text(_secretFor, "title-note"));
                var field = new TextField { name = "gm-secret", value = _secret, isReadOnly = true };
                field.AddToClassList("sheet-input");
                card.Add(field);
                var secret = _secret;
                card.Add(Small("COPY", () =>
                {
                    GUIUtility.systemCopyBuffer = secret;
                    Say("Copied.");
                }));
                _invites.Add(card);
            }

            if (_state == null)
            {
                _players.Clear();
                _record.Clear();
                return;
            }

            foreach (var invite in _state["invites"].OfType<JObject>())
            {
                var id = invite.Value<long>("id");
                var card = Row();
                card.Add(Text($"Invite, {invite.Value<int>("uses")} use(s) left" + (invite.Value<bool>("gm") ? "  ·  GM" : ""), "text-muted"));
                card.Add(Grow());
                if (!invite.Value<bool>("gm"))
                {
                    card.Add(Sure("CANCEL", "uninvite" + id, () => _ = Do("uninvite", new JObject { ["id"] = id })));
                }

                _invites.Add(card);
            }

            _players.Clear();
            foreach (var player in _state["players"].OfType<JObject>())
            {
                _players.Add(PlayerCard(player));
            }

            _record.Clear();
            foreach (var line in _state["audit"].OfType<JObject>())
            {
                _record.Add(Text($"{When(line.Value<string>("at"))}  {line.Value<string>("who")} {line.Value<string>("what")}", "title-note"));
            }
        }

        private VisualElement PlayerCard(JObject player)
        {
            var name = player.Value<string>("name");
            var card = Card();
            var head = Row();
            head.Add(Text(name, "gm-name"));
            head.Add(Grow());
            head.Add(Text(player.Value<bool>("gm") ? "GM" : player.Value<bool>("blocked") ? "BLOCKED" : "", player.Value<bool>("gm") ? "text-accent" : "text-danger"));
            card.Add(head);
            var seated = player.Value<int>("seated");
            card.Add(Text($"{player.Value<int>("characters")} character(s)" + (seated > 0 ? $", {seated} at a table" : "")
                + $"  ·  joined {When(player.Value<string>("created"))}"
                + (player.Value<string>("seen") is string seen ? $"  ·  last saved {When(seen)}" : ""), "title-note"));

            var actions = Row();
            if (seated > 0)
            {
                actions.Add(Sure("FREE CHARACTERS", "free" + name, () => _ = Do("free", new JObject { ["name"] = name },
                    answer => Say($"{answer.Value<int>("freed")} character(s) of {name} are free again."))));
            }

            if (!player.Value<bool>("gm"))
            {
                actions.Add(Sure("RESET PASSWORD", "reset" + name, () => _ = Do("reset", new JObject { ["name"] = name }, answer =>
                {
                    _secret = answer.Value<string>("password");
                    _secretFor = $"Temporary password for {name}. It is shown only now: send it privately, and have them change it on SETTINGS.";
                })));
                var blocked = player.Value<bool>("blocked");
                actions.Add(Sure(blocked ? "UNBLOCK" : "BLOCK", "block" + name,
                    () => _ = Do("block", new JObject { ["name"] = name, ["blocked"] = !blocked })));
            }

            card.Add(actions);
            return card;
        }

        private static string When(string iso) =>
            DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when)
                ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "?";

        /// <summary>A button that asks once more before it does anything.</summary>
        private Button Sure(string text, string id, Action action) => _sure == id
            ? Small("SURE? " + text, action, true)
            : Small(text, () =>
            {
                _sure = id;
                Render();
            });

        private static VisualElement Row() => new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 6 } };

        private static VisualElement Grow() => new VisualElement { style = { flexGrow = 1 } };

        private static VisualElement Card()
        {
            var card = new VisualElement();
            card.AddToClassList("card");
            card.style.paddingLeft = card.style.paddingRight = 12;
            card.style.paddingTop = card.style.paddingBottom = 10;
            card.style.marginBottom = 8;
            card.style.marginTop = 4;
            return card;
        }

        private static Label Text(string text, string className)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList(className);
            return label;
        }

        private static Button Small(string text, Action action, bool primary = false)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList(primary ? "btn-primary" : "btn-outline");
            button.AddToClassList("btn-small");
            button.style.marginLeft = 0;
            button.style.marginRight = 6;
            return button;
        }
    }
}
