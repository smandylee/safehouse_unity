using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;
using Safehouse.Data;
using UnityEngine;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The QUESTS screen. Shows the open character's quest line with one trader at a time: each quest is a
    /// self-contained card (name, status, objectives, reward, a TURN IN button) - no selection state to track,
    /// since a quest needs no separate "accept" step (see <see cref="QuestRules"/>). Every turn-in is built by
    /// <see cref="QuestRules.TurnIn"/> and committed - saved - before the screen shows it, exactly as on the
    /// TRADERS screen.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class QuestsScreenController : MonoBehaviour
    {
        private Dictionary<string, ItemDefinition> _catalog;
        private IReadOnlyList<TraderDefinition> _traders = new TraderDefinition[0];
        private IReadOnlyDictionary<string, MapDefinition> _maps = new Dictionary<string, MapDefinition>();
        private IReadOnlyList<QuestDefinition> _quests = new QuestDefinition[0];
        private IReadOnlyDictionary<string, MobStats> _mobs = new Dictionary<string, MobStats>();
        private string _loadProblem;
        private IconLibrary _icons;
        private VisualElement _root;

        private TraderDefinition _trader;

        private VisualElement _picker;
        private Label _labelMoney;
        private VisualElement _questList;
        private Label _labelQuestCount;
        private Label _labelStatus;

        private CharacterSession Session => GearScreenController.Current?.Session;
        private Profile Profile => Session?.Profile;

        private void OnEnable()
        {
            _catalog = CatalogLoader.Load();
            _icons = new IconLibrary();
            try
            {
                _traders = TraderLoader.Load(_catalog);
            }
            catch (GameDataException error)
            {
                _loadProblem = error.Message;
            }

            try
            {
                _maps = MapLoader.LoadMaps(_catalog);
            }
            catch (GameDataException error)
            {
                _loadProblem = _loadProblem ?? error.Message;
            }

            try
            {
                _mobs = GearLoader.Load(_catalog).Mobs;
                _quests = QuestLoader.Load(_catalog, _traders, _maps);
            }
            catch (GameDataException error)
            {
                _loadProblem = _loadProblem ?? error.Message;
            }

            _root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(_root);
            HelpOverlay.Attach(_root, "quests");
            GmScreenController.AddTab(_root, "quests");
            _root.style.alignItems = Align.Center;
            _root.style.justifyContent = Justify.Center;

            _picker = _root.Q<VisualElement>("trader-picker");
            _labelMoney = _root.Q<Label>("label-roubles");
            _questList = _root.Q<VisualElement>("quest-list");
            _labelQuestCount = _root.Q<Label>("label-quest-count");
            _labelStatus = _root.Q<Label>("label-quest-status");

            _root.Q<Button>("navtab-character").clicked += () => ScreenNavigator.Go("character");
            _root.Q<Button>("navtab-gear").clicked += () => ScreenNavigator.Go("gear");
            _root.Q<Button>("navtab-hideout").clicked += () => ScreenNavigator.Go("hideout");
            _root.Q<Button>("navtab-traders").clicked += () => ScreenNavigator.Go("traders");
            _root.Q<Button>("navtab-scavenge").clicked += () => ScreenNavigator.Go("scavenge");
            _root.Q<Button>("navtab-settings").clicked += () => ScreenNavigator.Go("settings");
            _root.Q<Button>("navtab-session").clicked += () => ScreenNavigator.Go("session");

            BuildTraderButtons();
            ScreenNavigator.Register("quests", Show, Hide);
            Hide(); // the GEAR screen is the one showing when the scene starts
        }

        private void OnDisable()
        {
            ScreenNavigator.Unregister("quests");
        }

        // ---- showing and hiding ----

        public void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            Refresh();
        }

        public void Hide()
        {
            _root.style.display = DisplayStyle.None;
        }

        /// <summary>Redraws everything from the open character: money, and the selected trader's quest line.</summary>
        private void Refresh()
        {
            var profile = Profile;
            _labelMoney.text = profile == null ? "—" : GearScreenController.Spaced(profile.Money);
            if (_traders.Count == 0)
            {
                SetStatus(_loadProblem ?? "Trader data is not loaded.", error: true);
                return;
            }

            if (profile == null)
            {
                SetStatus("Open a character on the GEAR screen first.", error: true);
                _questList.Clear();
                return;
            }

            if (_trader == null)
            {
                _trader = _traders[0];
            }

            foreach (var button in _picker.Children())
            {
                button.EnableInClassList("trader-btn-active", button.name == "trader-" + _trader.TraderId);
            }

            BuildQuestList();
            SetStatus("");
        }

        // ---- the traders ----

        private void BuildTraderButtons()
        {
            _picker.Clear();
            foreach (var trader in _traders)
            {
                var button = new Button { name = "trader-" + trader.TraderId };
                button.AddToClassList("trader-btn");
                var portrait = _icons.GetTrader(trader.TraderId);
                if (portrait != null)
                {
                    var face = new Image { image = portrait, scaleMode = ScaleMode.ScaleAndCrop, pickingMode = PickingMode.Ignore };
                    face.AddToClassList("trader-btn-face");
                    button.Add(face);
                }

                var label = new Label(trader.Name.ToUpperInvariant()) { pickingMode = PickingMode.Ignore };
                label.AddToClassList("trader-btn-name");
                button.Add(label);

                var id = trader.TraderId;
                button.clicked += () => SelectTrader(id);
                _picker.Add(button);
            }
        }

        /// <summary>Switches to a trader's quest line. Returns false for one that does not exist.</summary>
        public bool SelectTrader(string traderId)
        {
            var trader = _traders.FirstOrDefault(candidate => candidate.TraderId == traderId);
            if (trader == null)
            {
                return false;
            }

            _trader = trader;
            if (Profile != null)
            {
                Refresh();
            }

            return true;
        }

        public string SelectedTraderId => _trader?.TraderId;

        // ---- the quest line ----

        /// <summary>The number of quests shown for the selected trader. For tests.</summary>
        public int QuestCount => _trader == null ? 0 : _quests.Count(quest => quest.TraderId == _trader.TraderId);

        private void BuildQuestList()
        {
            _questList.Clear();
            var forTrader = _quests.Where(quest => quest.TraderId == _trader.TraderId).ToList();
            _labelQuestCount.text = forTrader.Count.ToString();
            foreach (var quest in forTrader)
            {
                _questList.Add(MakeQuestCard(quest));
            }
        }

        private VisualElement MakeQuestCard(QuestDefinition quest)
        {
            var profile = Profile;
            var card = new VisualElement { name = "quest-" + quest.QuestId };
            card.AddToClassList("quest-card");

            var completed = profile.Quests.CompletedQuestIds.Contains(quest.QuestId);
            var available = QuestRules.IsAvailable(profile, quest);
            var locked = !completed && !available;

            var header = new VisualElement();
            header.AddToClassList("quest-card-header");
            var name = new Label(quest.Name) { pickingMode = PickingMode.Ignore };
            name.AddToClassList("quest-card-name");
            header.Add(name);

            var status = new Label(completed ? "DONE" : locked ? "LOCKED" : "AVAILABLE") { pickingMode = PickingMode.Ignore };
            status.AddToClassList("quest-card-status");
            status.AddToClassList(completed ? "quest-card-status-done" : locked ? "quest-card-status-locked" : "quest-card-status-available");
            header.Add(status);
            card.Add(header);

            if (!string.IsNullOrEmpty(quest.Description))
            {
                var desc = new Label(quest.Description) { pickingMode = PickingMode.Ignore };
                desc.AddToClassList("quest-card-desc");
                card.Add(desc);
            }

            if (locked)
            {
                var prereq = _quests.FirstOrDefault(candidate => candidate.QuestId == quest.RequiresQuestId);
                var note = new Label($"Requires: {prereq?.Name ?? quest.RequiresQuestId}") { pickingMode = PickingMode.Ignore };
                note.AddToClassList("quest-card-note");
                card.Add(note);
                return card;
            }

            for (var index = 0; index < quest.Objectives.Count; index++)
            {
                var met = QuestRules.ObjectiveMet(profile, quest, index);
                var row = new Label((met ? "✓ " : "○ ") + Describe(quest, index)) { pickingMode = PickingMode.Ignore };
                row.AddToClassList("quest-card-objective");
                row.AddToClassList(met ? "quest-card-objective-met" : "quest-card-objective-unmet");
                card.Add(row);
            }

            var reward = new Label(DescribeReward(quest)) { pickingMode = PickingMode.Ignore };
            reward.AddToClassList("quest-card-reward");
            card.Add(reward);

            if (completed)
            {
                return card;
            }

            var button = new Button { text = "TURN IN" };
            button.AddToClassList("btn");
            button.AddToClassList("btn-primary");
            var ready = QuestRules.TurnInError(profile, quest) == null;
            button.SetEnabled(ready);
            var questId = quest.QuestId;
            button.clicked += () => TryTurnIn(questId);
            card.Add(button);
            return card;
        }

        private string Describe(QuestDefinition quest, int index)
        {
            var objective = quest.Objectives[index];
            switch (objective.Kind)
            {
                case QuestObjectiveKinds.DeliverItem:
                    var have = Profile.Stash.Stash.Count(item => item.ItemId == objective.ItemId);
                    var itemName = _catalog.TryGetValue(objective.ItemId, out var item) ? item.Name : objective.ItemId;
                    return $"Deliver {itemName} ({System.Math.Min(have, objective.Count)}/{objective.Count})";
                case QuestObjectiveKinds.ExtractFromMap:
                    var mapName = _maps.TryGetValue(objective.MapId, out var map) ? map.Name : objective.MapId;
                    return $"Extract from {mapName}";
                case QuestObjectiveKinds.SpendWithTrader:
                    return $"Spend {TradingRules.Roubles(objective.MinSpent)} with {TraderName(objective.TraderId)}";
                case QuestObjectiveKinds.ReachStanding:
                    return $"Reach standing {objective.MinStanding} with {TraderName(objective.TraderId)}";
                case QuestObjectiveKinds.Kill:
                    var target = objective.Enemy == QuestObjectiveKinds.AnyEnemy ? "enemies"
                        : objective.Enemy == Enemy.ScavId ? "Scavs"
                        : _mobs.TryGetValue(objective.Enemy, out var mob) ? mob.Name : objective.Enemy;
                    var where = objective.MapId == null ? ""
                        : " on " + (_maps.TryGetValue(objective.MapId, out var killMap) ? killMap.Name : objective.MapId);
                    var done = Profile.Quests.KillsFor(quest.QuestId, index);
                    return $"Kill {target}{where} and extract ({done}/{objective.Count})";
                default:
                    return objective.Kind;
            }
        }

        private string TraderName(string traderId) =>
            _traders.FirstOrDefault(trader => trader.TraderId == traderId)?.Name ?? traderId;

        private string DescribeReward(QuestDefinition quest)
        {
            var parts = new List<string>();
            if (quest.RewardMoney > 0)
            {
                parts.Add(TradingRules.Roubles(quest.RewardMoney));
            }

            if (quest.RewardStanding != 0)
            {
                parts.Add((quest.RewardStanding > 0 ? "+" : "") + quest.RewardStanding + " standing");
            }

            foreach (var itemId in quest.RewardItemIds)
            {
                parts.Add(_catalog.TryGetValue(itemId, out var item) ? item.Name : itemId);
            }

            return parts.Count == 0 ? "No reward" : "Reward: " + string.Join(", ", parts);
        }

        // ---- turning in ----

        /// <summary>Turns in a quest. Returns why it could not, or null; nothing changes on a refusal.</summary>
        public string TryTurnIn(string questId)
        {
            if (Session == null)
            {
                return Fail("Open a character on the GEAR screen first.");
            }

            var quest = _quests.FirstOrDefault(candidate => candidate.QuestId == questId);
            if (quest == null)
            {
                return Fail("That quest no longer exists.");
            }

            Profile result;
            try
            {
                result = QuestRules.TurnIn(Session.Profile, quest, _catalog);
            }
            catch (ValidationException error)
            {
                return Fail(error.Message);
            }

            try
            {
                Session.Commit(result);
            }
            catch (StorageException error)
            {
                return Fail(error.Message);
            }

            Refresh();
            SetStatus($"Turned in {quest.Name}.");
            return null;
        }

        private string Fail(string message)
        {
            SetStatus(message, error: true);
            return message;
        }

        private void SetStatus(string text, bool error = false)
        {
            _labelStatus.text = text;
            _labelStatus.EnableInClassList("trade-status-error", error);
        }

        /// <summary>The status line. For tests.</summary>
        public string StatusText => _labelStatus?.text;
    }
}
