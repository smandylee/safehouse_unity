using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;
using Safehouse.Data;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// The personnel file. NEW creates a character with a Gundog Revised sheet; EDIT rewrites the open character's.
    /// A dossier card on the left shows who they are and the numbers that matter (durability, movement, CP, XP)
    /// and holds the save button; the sheet itself is split into tabs: profile, class and abilities, skills,
    /// arts, and (for a classed character being edited) growth with XP.
    /// </summary>
    [UnityEngine.RequireComponent(typeof(UIDocument))]
    public sealed class CharacterScreenController : UnityEngine.MonoBehaviour
    {
        private const int BonusPoints = 10;

        private static readonly string[] BudgetAbilities =
            { Gundog.Strength, Gundog.Dexterity, Gundog.Agility, Gundog.Intellect, Gundog.Sense, Gundog.Charisma };

        private static readonly (string Key, string Label)[] IdentityFields =
        {
            ("nationality", "Nationality"), ("gender", "Gender"), ("age", "Age"), ("blood_type", "Blood type"),
            ("height", "Height"), ("weight", "Weight"), ("hair_color", "Hair"), ("eye_color", "Eyes"),
            ("skin_color", "Skin"), ("rank", "Rank"), ("language", "Languages"), ("occupation", "Occupation"),
            ("era", "Era"),
        };

        private enum Tab
        {
            Profile,
            Abilities,
            Skills,
            Arts,
            Growth,
        }

        private static IReadOnlyDictionary<string, ItemDefinition> _catalog;

        private VisualElement _root;
        private ScrollView _scroll;
        private Label _message;
        private VisualElement _dossier;
        private VisualElement _tabs;
        private Label _modeLabel;

        // The sheet being edited. Text lives here (not in the fields) so switching tabs never loses it.
        private readonly Dictionary<string, int> _abilities =
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => Gundog.AbilityDefault);
        private readonly Dictionary<string, int> _levels = Gundog.Skills.ToDictionary(skill => skill.SkillId, skill => 0);
        private readonly List<GundogArtPick> _arts = new List<GundogArtPick>();
        private readonly Dictionary<string, string> _text = new Dictionary<string, string>();
        private List<string> _career = new List<string>();
        private string _name = "";
        private string _main = "assault";
        private string _sub = "scout";
        private int _reward;
        private int _experience;
        private int _extraArts;
        private bool _editing;
        private Tab _tab = Tab.Profile;
        private GundogArt _choosing;

        private static IReadOnlyDictionary<string, ItemDefinition> Catalog => _catalog ?? (_catalog = CatalogLoader.Load());

        private static Profile Current =>
            GearScreenController.Current?.Session is CharacterSession session && !session.Pending ? session.Profile : null;

        private void OnEnable()
        {
            _root = GetComponent<UIDocument>().rootVisualElement;
            Chrome.Backdrop.Apply(_root);
            HelpOverlay.Attach(_root, "character");
            GmScreenController.AddTab(_root, "character");
            _scroll = _root.Q<ScrollView>("character-scroll");
            _message = _root.Q<Label>("character-error");
            _dossier = _root.Q<VisualElement>("dossier");
            _tabs = _root.Q<VisualElement>("sheet-tabs");
            _modeLabel = _root.Q<Label>("dossier-mode");
            _root.Q<Button>("navtab-gear").clicked += () => ScreenNavigator.Go("gear");
            _root.Q<Button>("navtab-hideout").clicked += () => ScreenNavigator.Go("hideout");
            _root.Q<Button>("navtab-traders").clicked += () => ScreenNavigator.Go("traders");
            _root.Q<Button>("navtab-scavenge").clicked += () => ScreenNavigator.Go("scavenge");
            _root.Q<Button>("navtab-settings").clicked += () => ScreenNavigator.Go("settings");
            _root.Q<Button>("navtab-quests").clicked += () => ScreenNavigator.Go("quests");
            _root.Q<Button>("navtab-session").clicked += () => ScreenNavigator.Go("session");
            ScreenNavigator.Register("character", Show, Hide);
            Hide();
        }

        private void OnDisable() => ScreenNavigator.Unregister("character");

        private void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            Switch(Current != null);
        }

        private void Hide() => _root.style.display = DisplayStyle.None;

        // ---- loading ----

        /// <summary>Starts a fresh sheet (NEW) or loads the open character's (EDIT).</summary>
        private void Switch(bool editing)
        {
            var current = Current;
            _editing = editing && current != null;
            if (_editing)
            {
                Load(current);
            }
            else
            {
                Reset();
            }

            if (_tab == Tab.Growth && !CanGrow)
            {
                _tab = Tab.Profile;
            }

            _choosing = null;
            Say("");
            Render();
        }

        private void Reset()
        {
            foreach (var stat in Gundog.Abilities)
            {
                _abilities[stat.StatId] = Gundog.AbilityDefault;
            }

            foreach (var skill in Gundog.Skills)
            {
                _levels[skill.SkillId] = 0;
            }

            _arts.Clear();
            _main = "assault";
            _sub = "scout";
            _reward = 0;
            _experience = 0;
            _extraArts = 0;
            _name = "";
            _text.Clear();
            _career = Enumerable.Repeat("", Gundog.CareerLines).ToList();
        }

        /// <summary>
        /// Copies a character in. A blank (pre-rulebook) sheet starts from the NEW defaults, so saving it gives the
        /// character a class and moves their fights onto the rulebook.
        /// </summary>
        private void Load(Profile profile)
        {
            Reset();
            var sheet = profile.Gundog;
            if (sheet.HasClass)
            {
                foreach (var pair in sheet.Abilities)
                {
                    _abilities[pair.Key] = pair.Value;
                }

                foreach (var pair in sheet.SkillLevels)
                {
                    _levels[pair.Key] = pair.Value;
                }

                _arts.AddRange(sheet.Arts);
                _main = sheet.MainClass;
                _sub = sheet.SubClass;
                _extraArts = sheet.ExtraArts;
            }

            _reward = sheet.RewardPoints;
            _experience = sheet.Experience;
            _name = profile.DisplayName;
            foreach (var pair in profile.Bio)
            {
                _text[pair.Key] = pair.Value;
            }

            _text["rank"] = sheet.Rank;
            _text["language"] = sheet.Language;
            _text["occupation"] = sheet.Occupation;
            _text["era"] = sheet.Era;
            _career = sheet.Career.ToList();
        }

        private string Text(string key) => _text.TryGetValue(key, out var value) ? value.Trim() : "";

        private GundogSheet Sheet(IEnumerable<GundogArtPick> arts) =>
            new GundogSheet(_abilities, _main, _sub, arts, _levels, _career.Select(line => line.Trim()).ToList(),
                _reward, Text("rank"), Text("language"), Text("occupation"), Text("era"), _experience, _extraArts);

        /// <summary>The sheet as it stands, or null (with the reason shown) if it is not valid yet.</summary>
        private GundogSheet SafeSheet()
        {
            try
            {
                return Sheet(_arts);
            }
            catch (ValidationException error)
            {
                Say(error.Message, bad: true);
                return null;
            }
        }

        private Dictionary<string, string> Bio() =>
            CharacterSheet.BioFields.ToDictionary(field => field, field => Text(field));

        private bool CanGrow => _editing && Current != null && Current.Gundog.HasClass;

        // ---- saving ----

        private void Create()
        {
            var session = GearScreenController.Current?.Session;
            if (session == null || !session.Saves)
            {
                Say("Open a save folder on the GEAR screen first.", bad: true);
                return;
            }

            try
            {
                session.CreateCharacter(_name, Bio(), Sheet(_arts), profile => StarterCharacter.Equip(profile, Catalog));
                Say("");
                ScreenNavigator.Go("gear");
            }
            catch (Exception error)
            {
                Say(error.Message, bad: true);
            }
        }

        /// <summary>Writes the edited sheet onto the open character; stash, money and health stay as they are.</summary>
        private void Save()
        {
            var session = GearScreenController.Current?.Session;
            if (session == null)
            {
                Say("Open a save folder on the GEAR screen first.", bad: true);
                return;
            }

            try
            {
                session.EditCharacter(_name, Bio(), Sheet(_arts));
                Load(session.Profile);
                Render();
                Say(session.Saves ? "Saved." : "Applied. There is no save folder, so it lasts until the game closes.");
            }
            catch (Exception error)
            {
                Say(error.Message, bad: true);
            }
        }

        /// <summary>Spends XP on the saved sheet and saves at once; unsaved edits are reloaded from the save.</summary>
        private void Spend(Func<GundogSheet, GundogSheet> spend)
        {
            var session = GearScreenController.Current?.Session;
            if (session == null)
            {
                return;
            }

            try
            {
                var profile = session.Profile;
                session.EditCharacter(profile.DisplayName, profile.Bio, spend(profile.Gundog));
                Load(session.Profile);
                Render();
                Say($"XP spent. {session.Profile.Gundog.Experience} left.");
            }
            catch (Exception error)
            {
                Say(error.Message, bad: true);
            }
        }

        private void Say(string text, bool bad = false)
        {
            _message.text = text;
            _message.EnableInClassList("sheet-message-bad", bad);
        }

        // ---- drawing ----

        private void Render()
        {
            var offset = _scroll.scrollOffset;
            RenderDossier();
            RenderTabs();
            _scroll.Clear();
            switch (_tab)
            {
                case Tab.Profile:
                    RenderProfile();
                    break;
                case Tab.Abilities:
                    RenderAbilities();
                    break;
                case Tab.Skills:
                    RenderSkills();
                    break;
                case Tab.Arts:
                    RenderArts();
                    break;
                case Tab.Growth:
                    RenderGrowth();
                    break;
            }

            _scroll.schedule.Execute(() => _scroll.scrollOffset = offset);
        }

        /// <summary>Redraws after a change, keeping the reader where they were.</summary>
        private void Changed()
        {
            Say("");
            Render();
        }

        private void RenderTabs()
        {
            _tabs.Clear();
            AddTab("PROFILE", Tab.Profile);
            AddTab("CLASS & ABILITIES", Tab.Abilities);
            AddTab("SKILLS", Tab.Skills);
            AddTab("ARTS", Tab.Arts);
            if (CanGrow)
            {
                AddTab("GROWTH", Tab.Growth);
            }
        }

        private void AddTab(string text, Tab tab)
        {
            var button = new Button(() =>
            {
                _tab = tab;
                _choosing = null;
                _scroll.scrollOffset = UnityEngine.Vector2.zero;
                Render();
            })
            { text = text };
            button.AddToClassList("sheet-tab");
            button.EnableInClassList("sheet-tab-active", _tab == tab);
            _tabs.Add(button);
        }

        // ---- the dossier card ----

        private void RenderDossier()
        {
            _dossier.Clear();
            var current = Current;
            _modeLabel.text = _editing ? "EDITING" : "NEW RECRUIT";

            var modes = Row();
            modes.style.marginBottom = 14;
            modes.Add(Toggle("NEW", !_editing, () => Switch(false)));
            if (current != null)
            {
                modes.Add(Toggle("EDIT " + current.DisplayName.ToUpperInvariant(), _editing, () => Switch(true)));
            }

            _dossier.Add(modes);

            var head = Row();
            head.style.alignItems = Align.FlexStart;
            head.style.marginBottom = 14;
            var portrait = new VisualElement();
            portrait.AddToClassList("dossier-portrait");
            var initials = new Label(Initials(_name));
            initials.AddToClassList("dossier-initials");
            portrait.Add(initials);
            head.Add(portrait);

            var who = new VisualElement { style = { flexGrow = 1, flexShrink = 1 } };
            var name = new Label(_name.Trim().Length > 0 ? _name.Trim().ToUpperInvariant() : "UNNAMED");
            name.AddToClassList("dossier-name");
            who.Add(name);
            who.Add(Small($"{Gundog.FindClass(_main).English} / {Gundog.FindClass(_sub).English}", "dossier-class"));
            if (Text("rank").Length > 0)
            {
                who.Add(Small(Text("rank").ToUpperInvariant(), "text-label"));
            }

            head.Add(who);
            _dossier.Add(head);

            var sheet = SafeSheet() ?? GundogSheet.Blank;
            var shape = GundogCarry.Shape(sheet);
            var stats = new VisualElement();
            stats.AddToClassList("dossier-stats");
            stats.Add(Stat("DURABILITY", sheet.Durability.ToString()));
            stats.Add(Stat("MOVEMENT", sheet.Movement.ToString()));
            stats.Add(Stat("CP FRAME", $"{shape.Rows}×{shape.Columns}  ({GundogCarry.Frame(sheet)})"));
            if (_editing && current != null)
            {
                var load = GundogCarry.Load(current, Catalog);
                var penalty = GundogCarry.Penalty(sheet, load);
                stats.Add(Stat("LOAD", penalty > 0 ? $"{load} CP  −{penalty}%" : $"{load} CP", penalty > 0 ? "text-danger" : null));
            }

            stats.Add(Stat("ARTS", $"{_arts.Count} / {Gundog.CreationArts + _extraArts}"));
            stats.Add(Stat("XP", _experience.ToString(), _experience > 0 ? "text-accent" : null));
            _dossier.Add(stats);

            if (current == null)
            {
                _dossier.Add(Small("Your first character. Give them a name, then go through the tabs: class and abilities, skills and " +
                    "arts. CREATE CHARACTER starts the game. They bring a carbine, armor, ammunition and medicine.", "dossier-notice"));
            }

            if (_editing && current != null)
            {
                string notice = null;
                if (current.Status == CharacterSheet.OnExpedition)
                {
                    notice = "Out on an expedition. The sheet can be saved once they are back.";
                }
                else if (current.Status == CharacterSheet.AtTable)
                {
                    notice = "At a GM table. The sheet can be saved once the GM settles the session.";
                }
                else if (!current.Gundog.HasClass)
                {
                    notice = "No class yet: fights by the old rules. Pick a class and save to switch to the rulebook.";
                }

                if (notice != null)
                {
                    var box = Small(notice, "dossier-notice");
                    _dossier.Add(box);
                }
            }

            _dossier.Add(new VisualElement { style = { flexGrow = 1 } });
            var action = new Button(_editing ? (Action)Save : Create) { text = _editing ? "SAVE CHANGES" : "CREATE CHARACTER" };
            action.AddToClassList("btn");
            action.AddToClassList("btn-primary");
            action.AddToClassList("dossier-action");
            _dossier.Add(action);
        }

        private static string Initials(string name)
        {
            var words = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? "?" : string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
        }

        private static VisualElement Stat(string label, string value, string valueClass = null)
        {
            var row = new VisualElement();
            row.AddToClassList("dossier-stat");
            row.Add(Small(label, "text-label"));
            var number = new Label(value);
            number.AddToClassList("dossier-stat-value");
            if (valueClass != null)
            {
                number.AddToClassList(valueClass);
            }

            row.Add(number);
            return row;
        }

        // ---- PROFILE ----

        private void RenderProfile()
        {
            Section("CALLSIGN");
            var name = Input("Name", _name, value => _name = value, wide: true, max: CharacterSheet.MaxNameLength);
            name.RegisterCallback<FocusOutEvent>(_ => RenderDossier());
            _scroll.Add(name);

            Section("IDENTITY");
            var grid = Grid();
            foreach (var (key, label) in IdentityFields)
            {
                var id = key;
                var field = Input(label, Text(id), value => _text[id] = value);
                if (id == "rank")
                {
                    field.RegisterCallback<FocusOutEvent>(_ => RenderDossier());
                }

                grid.Add(field);
            }

            _scroll.Add(grid);

            Section("SERVICE RECORD");
            for (var index = 0; index < Gundog.CareerLines; index++)
            {
                var line = index;
                _scroll.Add(Input($"Entry {index + 1}", _career[line], value => _career[line] = value, wide: true,
                    max: Gundog.MaxLineLength));
            }

            Section("REWARD POINTS");
            var reward = Row();
            reward.Add(Stepper(_reward, value =>
            {
                if (value >= 0 && value <= Gundog.MaxReward)
                {
                    _reward = value;
                    Changed();
                }
            }));
            _scroll.Add(reward);
        }

        // ---- CLASS & ABILITIES ----

        private void RenderAbilities()
        {
            Section("MAIN CLASS");
            _scroll.Add(ClassRow(main: true));
            Section("SUB CLASS");
            _scroll.Add(ClassRow(main: false));

            Section("ABILITIES");
            var spent = BudgetAbilities.Sum(id => _abilities[id] - Gundog.AbilityDefault);
            _scroll.Add(Note($"STR to CHA start at {Gundog.AbilityDefault}; spread {BonusPoints} bonus points " +
                $"({spent} used). Build stays within Strength ± 2. Looks is free."));
            var grid = Grid();
            foreach (var stat in Gundog.Abilities)
            {
                grid.Add(AbilityTile(stat));
            }

            _scroll.Add(grid);
        }

        private VisualElement ClassRow(bool main)
        {
            var row = Grid();
            foreach (var entry in Gundog.Classes)
            {
                var id = entry.ClassId;
                var tile = new Button(() =>
                {
                    if (main)
                    {
                        _main = id;
                    }
                    else
                    {
                        _sub = id;
                    }

                    _arts.RemoveAll(pick =>
                    {
                        var art = Gundog.FindArt(pick.ArtId);
                        return !art.IsCommon && art.ClassId != _main && art.ClassId != _sub;
                    });
                    TrimArts();
                    Changed();
                });
                tile.AddToClassList("class-tile");
                tile.EnableInClassList("class-tile-on", (main ? _main : _sub) == id);
                tile.Add(Small(entry.English, "class-tile-name"));
                var mods = main ? entry.MainModifiers : entry.SubModifiers;
                var best = Gundog.Families[mods.ToList().IndexOf(mods.Max())].Name;
                tile.Add(Small(best.ToUpperInvariant() + " +" + mods.Max(), "class-tile-sub"));
                row.Add(tile);
            }

            return row;
        }

        /// <summary>Drops the newest picks until the arts fit the classes again.</summary>
        private void TrimArts()
        {
            while (_arts.Count > 0)
            {
                try
                {
                    Sheet(_arts);
                    return;
                }
                catch (ValidationException)
                {
                    _arts.RemoveAt(_arts.Count - 1);
                }
            }
        }

        private VisualElement AbilityTile(GundogStat stat)
        {
            var tile = new VisualElement();
            tile.AddToClassList("ability-tile");
            var top = Row();
            top.Add(Small(stat.Short, "ability-short"));
            top.Add(new VisualElement { style = { flexGrow = 1 } });
            if (stat.StatId == Gundog.Build)
            {
                var band = Gundog.BuildRange(_abilities[Gundog.Strength]);
                top.Add(Small($"{band.Min}–{band.Max}", "text-label"));
            }

            tile.Add(top);
            var value = new Label(_abilities[stat.StatId].ToString());
            value.AddToClassList("ability-value");
            tile.Add(value);
            var bottom = Row();
            bottom.Add(Small(stat.Name.ToUpperInvariant(), "text-label"));
            bottom.Add(new VisualElement { style = { flexGrow = 1 } });
            bottom.Add(StepButton("−", () => ChangeAbility(stat.StatId, -1)));
            bottom.Add(StepButton("+", () => ChangeAbility(stat.StatId, 1)));
            tile.Add(bottom);
            return tile;
        }

        private void ChangeAbility(string statId, int delta)
        {
            var next = _abilities[statId] + delta;
            var (low, high) = statId == Gundog.Build
                ? Gundog.BuildRange(_abilities[Gundog.Strength])
                : (Gundog.AbilityMin, Gundog.AbilityMax);
            if (next < low || next > high)
            {
                return;
            }

            _abilities[statId] = next;
            if (statId == Gundog.Strength)
            {
                var band = Gundog.BuildRange(next);
                _abilities[Gundog.Build] = Math.Max(band.Min, Math.Min(band.Max, _abilities[Gundog.Build]));
            }

            foreach (var skill in Gundog.Skills)
            {
                _levels[skill.SkillId] = Math.Min(_levels[skill.SkillId], Cap(skill));
            }

            Changed();
        }

        /// <summary>5, or the lowest ability in the skill's family formula when that is below 5.</summary>
        private int Cap(GundogSkill skill) =>
            Math.Min(Gundog.SkillLevelMax, Gundog.FindFamily(skill.FamilyId).Formula.Min(term => _abilities[term.Ability]));

        // ---- SKILLS ----

        private void RenderSkills()
        {
            var sheet = SafeSheet();
            if (sheet == null)
            {
                return;
            }

            Section("SKILLS");
            _scroll.Add(Note("Skill = class modifiers + base (from abilities) + 10 per level. " +
                "Specialty skills (*) of a class you don't have are −50%."));
            var grid = Grid();
            foreach (var family in Gundog.Families)
            {
                var card = new VisualElement();
                card.AddToClassList("family-card");
                var header = Row();
                header.AddToClassList("family-card-header");
                header.Add(Small(family.Name.ToUpperInvariant(), "family-card-name"));
                header.Add(new VisualElement { style = { flexGrow = 1 } });
                header.Add(Small($"BASE {sheet.BasePercent(family.FamilyId)}%", "text-accent"));
                card.Add(header);
                var formula = string.Join(" + ", family.Formula.Select(term =>
                    Gundog.Abilities.First(stat => stat.StatId == term.Ability).Short + (term.Weight > 1 ? "×" + term.Weight : "")));
                card.Add(Small($"CLASS {sheet.ClassModifiers()[family.FamilyId]}  +  {formula} ({sheet.BaseModifier(family.FamilyId)})",
                    "family-card-formula"));
                foreach (var skill in Gundog.Skills.Where(entry => entry.FamilyId == family.FamilyId))
                {
                    card.Add(SkillRow(sheet, skill));
                }

                grid.Add(card);
            }

            _scroll.Add(grid);
        }

        private VisualElement SkillRow(GundogSheet sheet, GundogSkill skill)
        {
            var row = Row();
            row.AddToClassList("skill-row");
            row.Add(Small(skill.Name + (skill.IsSpecialty ? " *" : ""), "skill-name"));
            var id = skill.SkillId;
            row.Add(StepButton("−", () => ChangeLevel(id, -1)));
            var level = new Label("LV " + sheet.SkillLevels[id]);
            level.AddToClassList("skill-level");
            row.Add(level);
            row.Add(StepButton("+", () => ChangeLevel(id, 1)));
            var value = new Label(sheet.SkillValue(id) + "%");
            value.AddToClassList("skill-value");
            value.EnableInClassList("text-muted", sheet.SpecialtyPenalty(id) > 0);
            row.Add(value);
            return row;
        }

        private void ChangeLevel(string skillId, int delta)
        {
            var next = _levels[skillId] + delta;
            if (next < 0 || next > Cap(Gundog.FindSkill(skillId)))
            {
                return;
            }

            _levels[skillId] = next;
            Changed();
        }

        // ---- ARTS ----

        private void RenderArts()
        {
            Section("ARTS");
            var sheet = SafeSheet() ?? GundogSheet.Blank;
            var slots = sheet.ArtSlots();
            var limit = Gundog.CreationArts + _extraArts;
            var learned = _extraArts > 0 ? $"  ·  {_extraArts} learned with XP" : "";
            _scroll.Add(Note(_main == _sub
                ? $"{_arts.Count} / {limit} arts{learned}."
                : $"Main {slots.Main}/{Gundog.CreationMainArts}  ·  Sub {slots.Sub}/{Gundog.CreationSubArts}  ·  " +
                  $"Common {slots.Common}  ·  Total {_arts.Count}/{limit}{learned}. Common arts can fill either slot. " +
                  "Each art is once per expedition; one-shot arts fire on their own in a hard fight."));

            if (_arts.Count > 0)
            {
                Section("TAKEN");
                foreach (var pick in _arts.ToList())
                {
                    _scroll.Add(TakenRow(pick));
                }
            }

            if (_choosing != null)
            {
                _scroll.Add(ChoiceRow(_choosing));
            }

            ArtGroup("MAIN · " + Gundog.FindClass(_main).English, Gundog.FindClass(_main).Arts);
            if (_sub != _main)
            {
                ArtGroup("SUB · " + Gundog.FindClass(_sub).English, Gundog.FindClass(_sub).Arts);
            }

            ArtGroup("COMMON", Gundog.CommonArts);
        }

        private VisualElement TakenRow(GundogArtPick pick)
        {
            var art = Gundog.FindArt(pick.ArtId);
            var row = Row();
            row.AddToClassList("taken-row");
            var removed = pick;
            row.Add(StepButton("×", () =>
            {
                _arts.Remove(removed);
                Changed();
            }));
            var choice = pick.Choice.Length == 0 ? ""
                : "  (" + (art.Choice == GundogArtChoice.Weapon
                    ? Gundog.WeaponChoiceName(pick.Choice)
                    : Gundog.FindSkill(pick.Choice)?.Name ?? pick.Choice) + ")";
            row.Add(Small(art.Name.ToUpperInvariant() + choice, "taken-name"));
            row.Add(Small(art.Timing, "art-timing"));
            var summary = Small(art.Summary, "taken-summary");
            row.Add(summary);
            return row;
        }

        private void ArtGroup(string caption, IEnumerable<GundogArt> arts)
        {
            Section(caption);
            var grid = Grid();
            foreach (var art in arts)
            {
                var chosen = art;
                var tile = new Button(() => ToggleArt(chosen));
                tile.AddToClassList("art-tile");
                tile.EnableInClassList("art-tile-on", _arts.Any(pick => pick.ArtId == art.ArtId));
                var top = Row();
                top.Add(Small(art.Name.ToUpperInvariant(), "art-name"));
                top.Add(new VisualElement { style = { flexGrow = 1 } });
                top.Add(Small(art.Timing, "art-timing"));
                tile.Add(top);
                tile.Add(Small(art.Summary, "art-summary"));
                grid.Add(tile);
            }

            _scroll.Add(grid);
        }

        private void ToggleArt(GundogArt art)
        {
            if (art.Choice != GundogArtChoice.None)
            {
                _choosing = art;
                Changed();
                return;
            }

            if (_arts.RemoveAll(pick => pick.ArtId == art.ArtId) == 0)
            {
                TryAdd(new GundogArtPick(art.ArtId));
            }
            else
            {
                Changed();
            }
        }

        /// <summary>A choice art: pick the weapon or skill it names, then ADD.</summary>
        private VisualElement ChoiceRow(GundogArt art)
        {
            var row = Row();
            row.AddToClassList("choice-row");
            row.Add(Small(art.Name.ToUpperInvariant(), "taken-name"));
            Func<string> read;
            if (art.Choice == GundogArtChoice.Weapon)
            {
                var weapons = Gundog.WeaponChoices;
                var weapon = Dropdown(weapons.Select(entry => entry.Name).ToList());
                row.Add(weapon);
                read = () => weapons[Math.Max(0, weapon.index)].Id;
            }
            else
            {
                var skills = Gundog.Skills
                    .Where(skill => art.Choice != GundogArtChoice.SpecialtySkill || skill.IsSpecialty).ToList();
                var dropdown = Dropdown(skills.Select(skill => skill.Name).ToList());
                row.Add(dropdown);
                read = () => skills[Math.Max(0, dropdown.index)].SkillId;
            }

            var add = new Button(() =>
            {
                _choosing = null;
                TryAdd(new GundogArtPick(art.ArtId, read()));
            })
            { text = "ADD" };
            add.AddToClassList("btn");
            add.AddToClassList("btn-primary");
            add.AddToClassList("btn-small");
            row.Add(add);
            var cancel = new Button(() =>
            {
                _choosing = null;
                Changed();
            })
            { text = "CANCEL" };
            cancel.AddToClassList("btn");
            cancel.AddToClassList("btn-outline");
            cancel.AddToClassList("btn-small");
            row.Add(cancel);
            return row;
        }

        private void TryAdd(GundogArtPick pick)
        {
            try
            {
                Sheet(_arts.Concat(new[] { pick }));
                _arts.Add(pick);
                Changed();
            }
            catch (ValidationException error)
            {
                Render();
                Say(error.Message, bad: true);
            }
        }

        // ---- GROWTH ----

        private void RenderGrowth()
        {
            var current = Current;
            if (current == null || !current.Gundog.HasClass)
            {
                return;
            }

            var sheet = current.Gundog;
            var banner = Row();
            banner.AddToClassList("xp-banner");
            var xp = new Label(sheet.Experience.ToString());
            xp.AddToClassList("xp-value");
            banner.Add(xp);
            var about = new VisualElement { style = { flexShrink = 1 } };
            about.Add(Small("UNSPENT XP", "text-label"));
            about.Add(Small($"Extracting alive earns {GundogGrowth.ExtractionAward} (objective {GundogGrowth.ExtractXp} + " +
                $"survival {GundogGrowth.SurvivedXp}). Spending saves at once; unsaved edits are reloaded.", "text-muted"));
            banner.Add(about);
            _scroll.Add(banner);

            Section("ABILITY  ·  " + GundogGrowth.AbilityCost + " XP");
            var abilities = Gundog.Abilities.ToList();
            var ability = Dropdown(abilities.Select(stat => $"{stat.Name}  {sheet.Abilities[stat.StatId]}").ToList());
            _scroll.Add(GrowthRow(ability, "RAISE",
                () => Spend(saved => GundogGrowth.RaiseAbility(saved, abilities[Math.Max(0, ability.index)].StatId))));

            Section("SKILL  ·  XP = NEW LEVEL");
            var skills = Gundog.Skills.ToList();
            var skill = Dropdown(skills.Select(entry =>
            {
                var level = sheet.SkillLevels[entry.SkillId];
                return level >= sheet.SkillLevelCap(entry.SkillId)
                    ? $"{entry.Name}  LV {level} (max)"
                    : $"{entry.Name}  LV {level} → {level + 1}  ({GundogGrowth.SkillCost(level + 1)} XP)";
            }).ToList());
            _scroll.Add(GrowthRow(skill, "TRAIN",
                () => Spend(saved => GundogGrowth.RaiseSkill(saved, skills[Math.Max(0, skill.index)].SkillId))));

            Section("ART  ·  " + GundogGrowth.ArtCost + " XP");
            var arts = Gundog.FindClass(sheet.MainClass).Arts
                .Concat(sheet.SubClass == sheet.MainClass ? Enumerable.Empty<GundogArt>() : Gundog.FindClass(sheet.SubClass).Arts)
                .Concat(Gundog.CommonArts)
                .Where(art => art.Choice == GundogArtChoice.None && sheet.Arts.All(pick => pick.ArtId != art.ArtId))
                .ToList();
            if (arts.Count > 0)
            {
                var art = Dropdown(arts.Select(entry => entry.Name).ToList());
                _scroll.Add(GrowthRow(art, "LEARN",
                    () => Spend(saved => GundogGrowth.LearnArt(saved, new GundogArtPick(arts[Math.Max(0, art.index)].ArtId)))));
            }

            _scroll.Add(Note("Arts that name a weapon or skill: learn a slot here with any art, or add them on the ARTS tab and save."));
        }

        private static VisualElement GrowthRow(DropdownField picker, string action, Action spend)
        {
            var row = Row();
            row.AddToClassList("growth-row");
            row.Add(picker);
            var button = new Button(spend) { text = action };
            button.AddToClassList("btn");
            button.AddToClassList("btn-primary");
            button.AddToClassList("btn-small");
            row.Add(button);
            return row;
        }

        // ---- small widgets ----

        private void Section(string text)
        {
            var row = Row();
            row.AddToClassList("sheet-section-row");
            var label = new Label(text);
            label.AddToClassList("text-section");
            row.Add(label);
            var line = new VisualElement();
            line.AddToClassList("divider-h");
            line.style.marginLeft = 10;
            row.Add(line);
            _scroll.Add(row);
        }

        private static VisualElement Row() =>
            new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };

        private static VisualElement Grid() =>
            new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };

        private static Label Small(string text, string className)
        {
            var label = new Label(text);
            if (className != null)
            {
                label.AddToClassList(className);
            }

            return label;
        }

        private static Label Note(string text)
        {
            var label = Small(text, "sheet-note");
            return label;
        }

        private static Button StepButton(string text, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("step-btn");
            return button;
        }

        private static Button Toggle(string text, bool on, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList("btn-small");
            button.AddToClassList(on ? "btn-primary" : "btn-outline");
            button.style.marginRight = 6;
            return button;
        }

        private VisualElement Stepper(int value, Action<int> write)
        {
            var row = Row();
            row.AddToClassList("stepper");
            row.Add(StepButton("−", () => write(value - 1)));
            var label = new Label(value.ToString());
            label.AddToClassList("stepper-value");
            row.Add(label);
            row.Add(StepButton("+", () => write(value + 1)));
            return row;
        }

        private static DropdownField Dropdown(List<string> choices)
        {
            var dropdown = new DropdownField(choices, 0);
            dropdown.AddToClassList("sheet-dropdown");
            return dropdown;
        }

        /// <summary>A labelled text input whose value is written back as it is typed.</summary>
        private static VisualElement Input(string label, string value, Action<string> write, bool wide = false,
            int max = Gundog.MaxLineLength)
        {
            var block = new VisualElement();
            block.AddToClassList("field-block");
            block.EnableInClassList("field-block-wide", wide);
            block.Add(Small(label.ToUpperInvariant(), "text-label"));
            var field = new TextField { maxLength = max };
            field.AddToClassList("sheet-input");
            field.SetValueWithoutNotify(value ?? "");
            field.RegisterValueChangedCallback(change => write(change.newValue));
            block.Add(field);
            return block;
        }
    }
}
