using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;
using Safehouse.Data;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>
    /// Creates a character with a Gundog Revised sheet (NEW), or edits the open character's (EDIT): abilities,
    /// classes, skill levels and arts, with the skill values, durability and movement worked out the way the
    /// rulebook does.
    /// </summary>
    [UnityEngine.RequireComponent(typeof(UIDocument))]
    public sealed class CharacterScreenController : UnityEngine.MonoBehaviour
    {
        private const int BonusPoints = 10;
        private static readonly string[] BudgetAbilities =
            { Gundog.Strength, Gundog.Dexterity, Gundog.Agility, Gundog.Intellect, Gundog.Sense, Gundog.Charisma };

        private VisualElement _root;
        private ScrollView _scroll;
        private Label _error;
        private readonly Dictionary<string, int> _abilities =
            Gundog.Abilities.ToDictionary(stat => stat.StatId, stat => Gundog.AbilityDefault);
        private readonly Dictionary<string, int> _levels = Gundog.Skills.ToDictionary(skill => skill.SkillId, skill => 0);
        private readonly Dictionary<string, Label> _abilityLabels = new Dictionary<string, Label>();
        private readonly Dictionary<string, TextField> _identity = new Dictionary<string, TextField>();
        private readonly List<TextField> _career = new List<TextField>();
        private readonly List<GundogArtPick> _arts = new List<GundogArtPick>();
        private TextField _name;
        private string _main = "assault";
        private string _sub = "scout";
        private VisualElement _skills;
        private VisualElement _artRow;
        private VisualElement _artChoice;
        private VisualElement _artList;
        private VisualElement _mainRow;
        private VisualElement _subRow;
        private Label _budget;
        private Label _buildBand;
        private Label _derived;
        private int _reward;
        private Label _rewardLabel;
        private bool _editing;
        private int _experience;
        private int _extraArts;
        private string _loadedName = "";
        private readonly Dictionary<string, string> _loadedText = new Dictionary<string, string>();
        private List<string> _loadedCareer = new List<string>();

        private void OnEnable()
        {
            _root = GetComponent<UIDocument>().rootVisualElement;
            _scroll = _root.Q<ScrollView>("character-scroll");
            _error = _root.Q<Label>("character-error");
            _root.Q<Button>("navtab-gear").clicked += () => ScreenNavigator.Go("gear");
            _root.Q<Button>("navtab-hideout").clicked += () => ScreenNavigator.Go("hideout");
            _root.Q<Button>("navtab-traders").clicked += () => ScreenNavigator.Go("traders");
            _root.Q<Button>("navtab-scavenge").clicked += () => ScreenNavigator.Go("scavenge");
            _root.Q<Button>("navtab-settings").clicked += () => ScreenNavigator.Go("settings");
            _root.Q<Button>("navtab-quests").clicked += () => ScreenNavigator.Go("quests");
            ScreenNavigator.Register("character", Show, Hide);
            Hide();
        }

        private void OnDisable() => ScreenNavigator.Unregister("character");

        private void Show()
        {
            _root.style.display = DisplayStyle.Flex;
            var current = GearScreenController.Current?.Session?.Profile;
            Switch(current != null);
        }

        /// <summary>Starts a fresh sheet (NEW) or loads the open character's (EDIT), then rebuilds the screen.</summary>
        private void Switch(bool editing)
        {
            var current = GearScreenController.Current?.Session?.Profile;
            _editing = editing && current != null;
            if (_editing)
            {
                Load(current);
            }
            else
            {
                Reset();
            }

            Build();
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
            _loadedName = "";
            _loadedText.Clear();
            _loadedCareer = Enumerable.Repeat("", Gundog.CareerLines).ToList();
        }

        /// <summary>
        /// Copies a character into the editor. A blank (pre-rulebook) sheet starts from the NEW defaults, so
        /// saving it gives the character a class and moves their fights onto the rulebook.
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
            }

            _reward = sheet.RewardPoints;
            _experience = sheet.Experience;
            _extraArts = sheet.HasClass ? sheet.ExtraArts : 0;
            _loadedName = profile.DisplayName;
            foreach (var pair in profile.Bio)
            {
                _loadedText[pair.Key] = pair.Value;
            }

            _loadedText["rank"] = sheet.Rank;
            _loadedText["language"] = sheet.Language;
            _loadedText["occupation"] = sheet.Occupation;
            _loadedText["era"] = sheet.Era;
            _loadedCareer = sheet.Career.ToList();
        }

        private void Hide() => _root.style.display = DisplayStyle.None;

        private void Build()
        {
            _scroll.Clear();
            _error.text = "";
            _identity.Clear();
            _career.Clear();
            _abilityLabels.Clear();
            var column = new VisualElement();
            column.Add(ModeRow());
            column.Add(Section("NAME"));
            _name = Field("NAME", wide: true);
            _name.SetValueWithoutNotify(_loadedName);
            column.Add(_name);

            column.Add(Section("IDENTITY"));
            var identity = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            AddIdentity(identity, "nationality", "국적");
            AddIdentity(identity, "gender", "성별");
            AddIdentity(identity, "age", "나이");
            AddIdentity(identity, "blood_type", "혈액형");
            AddIdentity(identity, "height", "신장");
            AddIdentity(identity, "weight", "체중");
            AddIdentity(identity, "hair_color", "머리색");
            AddIdentity(identity, "eye_color", "눈");
            AddIdentity(identity, "skin_color", "피부");
            AddIdentity(identity, "rank", "계급");
            AddIdentity(identity, "language", "언어");
            AddIdentity(identity, "occupation", "직업");
            AddIdentity(identity, "era", "시대");
            column.Add(identity);

            column.Add(Section("ABILITY"));
            _budget = Muted("");
            column.Add(_budget);
            foreach (var stat in Gundog.Abilities)
            {
                column.Add(AbilityRow(stat));
            }

            column.Add(Section("CLASS"));
            column.Add(new Label("MAIN") { style = { marginBottom = 4 } });
            _mainRow = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            column.Add(_mainRow);
            column.Add(new Label("SUB") { style = { marginTop = 4, marginBottom = 4 } });
            _subRow = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            column.Add(_subRow);

            column.Add(Section("SKILL"));
            column.Add(Muted("기능치 = 클래스 수정 + 기초 수정(능력치 공식) + 레벨 × 10. ※ 전문 기능은 해당 클래스가 없으면 -50%."));
            _skills = new VisualElement();
            column.Add(_skills);

            column.Add(Section("CLASS ARTS"));
            _artRow = new VisualElement();
            column.Add(_artRow);
            _artChoice = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            column.Add(_artChoice);
            _artList = new VisualElement { style = { marginTop = 4 } };
            column.Add(_artList);

            column.Add(Section("CAREER"));
            for (var index = 0; index < Gundog.CareerLines; index++)
            {
                var line = Field("경력 " + (index + 1), wide: true);
                line.SetValueWithoutNotify(index < _loadedCareer.Count ? _loadedCareer[index] : "");
                _career.Add(line);
                column.Add(line);
            }

            var growing = _editing ? GearScreenController.Current?.Session?.Profile : null;
            if (growing != null && growing.Gundog.HasClass)
            {
                column.Add(Section("GROWTH (XP)"));
                column.Add(GrowthSection(growing));
            }

            column.Add(Section("SHEET"));
            _derived = new Label();
            _derived.AddToClassList("text-accent");
            _derived.style.marginBottom = 6;
            column.Add(_derived);
            _rewardLabel = new Label();
            column.Add(Stepper("리워드", () => _reward, value => _reward = value, 0, Gundog.MaxReward, _rewardLabel));

            var create = new Button(_editing ? (Action)Save : Create) { text = _editing ? "SAVE" : "CREATE" };
            create.AddToClassList("btn");
            create.AddToClassList("btn-primary");
            create.style.marginTop = 12;
            create.style.width = 160;
            column.Add(create);
            _scroll.Add(column);
            RefreshAll();
        }

        private void Create()
        {
            var session = GearScreenController.Current?.Session;
            if (session == null || !session.Saves)
            {
                _error.text = "Open a save folder on the GEAR screen first.";
                return;
            }

            try
            {
                session.CreateCharacter(_name.value, Bio(), Sheet(_arts));
                _error.text = "";
                ScreenNavigator.Go("gear");
            }
            catch (Exception error)
            {
                _error.text = error.Message;
            }
        }

        /// <summary>Writes the edited sheet onto the open character; stash, money and health stay as they are.</summary>
        private void Save()
        {
            var session = GearScreenController.Current?.Session;
            if (session == null)
            {
                _error.text = "Open a save folder on the GEAR screen first.";
                return;
            }

            try
            {
                session.EditCharacter(_name.value, Bio(), Sheet(_arts));
                Load(session.Profile);
                Build();
                _error.text = session.Saves ? "저장했습니다." : "적용했습니다 (저장 폴더가 없어 게임을 닫으면 사라집니다).";
            }
            catch (Exception error)
            {
                _error.text = error.Message;
            }
        }

        private Dictionary<string, string> Bio()
        {
            var bio = CharacterSheet.BioFields.ToDictionary(field => field, field => "");
            foreach (var pair in _identity)
            {
                if (bio.ContainsKey(pair.Key))
                {
                    bio[pair.Key] = pair.Value.value.Trim();
                }
            }

            return bio;
        }

        /// <summary>NEW / EDIT buttons, plus what editing will do to this character.</summary>
        private VisualElement ModeRow()
        {
            var box = new VisualElement();
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            var current = GearScreenController.Current?.Session?.Profile;
            row.Add(ModeButton("NEW CHARACTER", !_editing, () => Switch(false)));
            if (current != null)
            {
                row.Add(ModeButton("EDIT · " + current.DisplayName, _editing, () => Switch(true)));
            }

            box.Add(row);
            if (_editing && current != null)
            {
                if (current.Status == CharacterSheet.OnExpedition)
                {
                    box.Add(Muted("원정 중인 캐릭터는 시트를 고칠 수 없습니다. 돌아온 뒤에 저장하세요."));
                }
                else if (!current.Gundog.HasClass)
                {
                    box.Add(Muted("이 캐릭터는 아직 클래스가 없어 Python 규칙으로 싸웁니다. 클래스를 정해 저장하면 룰북 전투로 바뀝니다."));
                }
                else
                {
                    box.Add(Muted("이름·신상·능력치·기능·아츠를 고쳐 SAVE 하면 바로 저장됩니다. 창고·소지금·체력은 그대로입니다."));
                }
            }

            return box;
        }

        // ---- growth and carrying ----

        private static IReadOnlyDictionary<string, ItemDefinition> _catalog;

        private static IReadOnlyDictionary<string, ItemDefinition> Catalog =>
            _catalog ?? (_catalog = CatalogLoader.Load());

        /// <summary>The CP frame from 근력 × 체격, and (when editing) what the character carries against it.</summary>
        private string CarryText(GundogSheet sheet)
        {
            var shape = GundogCarry.Shape(sheet);
            var text = $"CP 틀 {shape.Rows}×{shape.Columns} = {GundogCarry.Frame(sheet)} CP (한도 {GundogCarry.Limit(sheet)})";
            var current = _editing ? GearScreenController.Current?.Session?.Profile : null;
            if (current == null)
            {
                return text;
            }

            var load = GundogCarry.Load(current, Catalog);
            var penalty = GundogCarry.Penalty(sheet, load);
            return text + $"  ·  지금 소지 {load} CP" + (load > GundogCarry.Limit(sheet) ? " (한도 초과)" : "") +
                (penalty > 0 ? $" → 사격계·격투계·운동계 -{penalty}%" : " → 패널티 없음");
        }

        /// <summary>
        /// Spending XP the rulebook way, on the saved sheet: ability +1 (5 XP), skill +1 level (the new level in XP),
        /// one more art (3 XP). Each spend saves at once; unsaved free edits above are reloaded from the save.
        /// </summary>
        private VisualElement GrowthSection(Profile current)
        {
            var sheet = current.Gundog;
            var box = new VisualElement();
            box.Add(Muted($"미사용 XP {sheet.Experience}  ·  원정에서 살아서 탈출하면 +{GundogGrowth.ExtractionAward} " +
                $"(주 목표 {GundogGrowth.ExtractXp} + 생존 {GundogGrowth.SurvivedXp}). XP를 쓰면 바로 저장되고, " +
                "위에서 저장하지 않은 편집은 되돌아갑니다."));

            var abilities = Gundog.Abilities.ToList();
            var ability = new DropdownField("능력치",
                abilities.Select(stat => $"{stat.Name} {sheet.Abilities[stat.StatId]}").ToList(), 0);
            box.Add(GrowthRow(ability, $"+1 ({GundogGrowth.AbilityCost} XP)",
                () => GundogGrowth.RaiseAbility(sheet, abilities[Math.Max(0, ability.index)].StatId)));

            var skills = Gundog.Skills.ToList();
            var skill = new DropdownField("기능", skills.Select(entry =>
            {
                var level = sheet.SkillLevels[entry.SkillId];
                return level >= sheet.SkillLevelCap(entry.SkillId)
                    ? $"{entry.Name} LV {level} (최대)"
                    : $"{entry.Name} LV {level}→{level + 1} ({GundogGrowth.SkillCost(level + 1)} XP)";
            }).ToList(), 0);
            box.Add(GrowthRow(skill, "LV +1",
                () => GundogGrowth.RaiseSkill(sheet, skills[Math.Max(0, skill.index)].SkillId)));

            var arts = Gundog.FindClass(sheet.MainClass).Arts
                .Concat(sheet.SubClass == sheet.MainClass ? Enumerable.Empty<GundogArt>() : Gundog.FindClass(sheet.SubClass).Arts)
                .Concat(Gundog.CommonArts)
                .Where(art => art.Choice == GundogArtChoice.None && sheet.Arts.All(pick => pick.ArtId != art.ArtId))
                .ToList();
            if (arts.Count > 0)
            {
                var art = new DropdownField("아츠", arts.Select(entry => entry.Name).ToList(), 0);
                box.Add(GrowthRow(art, $"습득 ({GundogGrowth.ArtCost} XP)",
                    () => GundogGrowth.LearnArt(sheet, new GundogArtPick(arts[Math.Max(0, art.index)].ArtId))));
            }

            box.Add(Muted("무기·기능을 지정하는 아츠는 XP로 칸을 늘린 뒤 위 CLASS ARTS에서 골라 SAVE 하세요."));
            return box;
        }

        private VisualElement GrowthRow(DropdownField picker, string action, Func<GundogSheet> spend)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 4 } };
            picker.style.minWidth = 260;
            row.Add(picker);
            var button = new Button(() => Spend(spend)) { text = action };
            button.AddToClassList("btn");
            button.AddToClassList("btn-primary");
            button.AddToClassList("sheet-art");
            row.Add(button);
            return row;
        }

        private void Spend(Func<GundogSheet> spend)
        {
            var session = GearScreenController.Current?.Session;
            if (session == null)
            {
                return;
            }

            try
            {
                var profile = session.Profile;
                session.EditCharacter(profile.DisplayName, profile.Bio, spend());
                Load(session.Profile);
                Build();
                _error.text = $"XP를 썼습니다. 남은 XP {session.Profile.Gundog.Experience}.";
            }
            catch (Exception error)
            {
                _error.text = error.Message;
            }
        }

        private static Button ModeButton(string text, bool on, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList(on ? "btn-primary" : "btn-outline");
            button.AddToClassList("sheet-class");
            return button;
        }

        private GundogSheet Sheet(IEnumerable<GundogArtPick> arts) =>
            new GundogSheet(_abilities, _main, _sub, arts, _levels,
                _career.Count == Gundog.CareerLines
                    ? _career.Select(field => field.value.Trim()).ToList()
                    : Enumerable.Repeat("", Gundog.CareerLines).ToList(),
                _reward, Text("rank"), Text("language"), Text("occupation"), Text("era"), _experience, _extraArts);

        private string Text(string key) => _identity.ContainsKey(key) ? _identity[key].value.Trim() : "";

        private void RefreshAll()
        {
            FillClassRow(_mainRow, true);
            FillClassRow(_subRow, false);
            RefreshAbilities();
            RefreshSkills();
            RefreshArts();
        }

        // ---- abilities ----

        private VisualElement AbilityRow(GundogStat stat)
        {
            var row = new VisualElement();
            row.AddToClassList("sheet-row");
            var name = new Label(stat.Name);
            name.AddToClassList("sheet-stat");
            var value = new Label();
            value.AddToClassList("sheet-value");
            value.AddToClassList("text-mono");
            _abilityLabels[stat.StatId] = value;
            row.Add(name);
            row.Add(Step("-", () => ChangeAbility(stat.StatId, -1)));
            row.Add(value);
            row.Add(Step("+", () => ChangeAbility(stat.StatId, 1)));
            if (stat.StatId == Gundog.Build)
            {
                _buildBand = Muted("");
                _buildBand.style.marginBottom = 0;
                row.Add(_buildBand);
            }

            return row;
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

            RefreshAbilities();
            RefreshSkills();
        }

        /// <summary>5, or the lowest ability in the skill's family formula when that is below 5.</summary>
        private int Cap(GundogSkill skill) =>
            Math.Min(Gundog.SkillLevelMax, Gundog.FindFamily(skill.FamilyId).Formula.Min(term => _abilities[term.Ability]));

        private void RefreshAbilities()
        {
            foreach (var pair in _abilityLabels)
            {
                pair.Value.text = _abilities[pair.Key].ToString();
            }

            var band = Gundog.BuildRange(_abilities[Gundog.Strength]);
            if (_buildBand != null)
            {
                _buildBand.text = $"  근력 {_abilities[Gundog.Strength]} → 체격 {band.Min}-{band.Max}";
            }

            var spent = BudgetAbilities.Sum(id => _abilities[id] - Gundog.AbilityDefault);
            _budget.text = $"근력~매력은 5에서 시작해 보너스 {BonusPoints}점을 나눕니다 (사용 {spent}/{BonusPoints}). " +
                "체격은 근력에 따른 범위 안에서, 외견은 자유롭게 정합니다.";
        }

        // ---- skills ----

        private void RefreshSkills()
        {
            _skills.Clear();
            var sheet = SafeSheet();
            if (sheet == null)
            {
                return;
            }

            foreach (var family in Gundog.Families)
            {
                var formula = string.Join(" + ", family.Formula.Select(term =>
                    Gundog.AbilityName(term.Ability) + (term.Weight > 1 ? "×" + term.Weight : "")));
                var header = new Label($"{family.Name}   클래스 {sheet.ClassModifiers()[family.FamilyId]} + " +
                    $"기초 {sheet.BaseModifier(family.FamilyId)} ({formula}) = {sheet.BasePercent(family.FamilyId)}%");
                header.AddToClassList("text-accent");
                header.style.marginTop = 6;
                _skills.Add(header);
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
                foreach (var skill in Gundog.Skills.Where(entry => entry.FamilyId == family.FamilyId))
                {
                    row.Add(SkillCell(sheet, skill));
                }

                _skills.Add(row);
            }

            _derived.text = $"내구력 {sheet.Durability}  ·  이동력 {sheet.Movement}  ·  기능 레벨 합계 {_levels.Values.Sum()}\n" +
                CarryText(sheet);
            var fight = Muted("원정 전투: 무기 기능치로 명중(D%), 관통값 = 탄 관통력 + 기능 레벨 + 달성치 vs 장갑치, " +
                $"행동 순서는 〈전술〉 {sheet.SkillValue("tactics")}%, 기절·몽롱함 저항은 〈강인함〉 {sheet.SkillValue("toughness")}%, " +
                $"전투 후 치료는 〈의료〉 {sheet.SkillValue("medicine")}%.");
            fight.style.marginTop = 6;
            _skills.Add(fight);
            var arts = Muted("아츠: 원정마다 각 1회. 상시(—) 아츠는 늘 적용되고, 1회용 아츠는 위급한 전투(경호원·보스, 또는 " +
                "아군 내구력 절반 이하)에서 자동으로 사용됩니다. 비전투 아츠(정보처리·교섭·조종 등)는 아직 효과가 없습니다.");
            _skills.Add(arts);
        }

        private VisualElement SkillCell(GundogSheet sheet, GundogSkill skill)
        {
            var cell = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginRight = 14 } };
            var name = new Label(skill.Name + (skill.IsSpecialty ? "※" : ""));
            name.style.minWidth = 70;
            cell.Add(name);
            var id = skill.SkillId;
            cell.Add(Step("-", () => ChangeLevel(id, -1)));
            var level = new Label(sheet.SkillLevels[id].ToString());
            level.AddToClassList("sheet-value");
            level.AddToClassList("text-mono");
            cell.Add(level);
            cell.Add(Step("+", () => ChangeLevel(id, 1)));
            var value = new Label(sheet.SkillValue(id) + "%");
            value.AddToClassList("text-mono");
            value.style.minWidth = 44;
            if (sheet.SpecialtyPenalty(id) > 0)
            {
                value.AddToClassList("text-muted");
            }

            cell.Add(value);
            return cell;
        }

        private void ChangeLevel(string skillId, int delta)
        {
            var next = _levels[skillId] + delta;
            if (next < 0 || next > Cap(Gundog.FindSkill(skillId)))
            {
                return;
            }

            _levels[skillId] = next;
            RefreshSkills();
        }

        /// <summary>The sheet as it stands, or null (with the reason shown) if it is not valid yet.</summary>
        private GundogSheet SafeSheet()
        {
            try
            {
                return Sheet(_arts);
            }
            catch (ValidationException error)
            {
                _error.text = error.Message;
                return null;
            }
        }

        // ---- classes and arts ----

        private void FillClassRow(VisualElement row, bool main)
        {
            row.Clear();
            foreach (var entry in Gundog.Classes)
            {
                var id = entry.ClassId;
                var button = new Button(() =>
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
                    _error.text = "";
                    RefreshAll();
                })
                { text = entry.Name };
                button.AddToClassList("btn");
                button.AddToClassList((main ? _main : _sub) == id ? "btn-primary" : "btn-outline");
                button.AddToClassList("sheet-class");
                row.Add(button);
            }
        }

        /// <summary>Drops the newest picks until the 3 + 2 split holds again (after a class change).</summary>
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

        private void RefreshArts()
        {
            _artRow.Clear();
            _artChoice.Clear();
            var sheet = SafeSheet() ?? GundogSheet.Blank;
            var slots = sheet.ArtSlots();
            var limit = Gundog.CreationArts + _extraArts;
            var learned = _extraArts > 0 ? $" · XP로 습득한 칸 {_extraArts}" : "";
            var counter = _main == _sub
                ? $"습득 {_arts.Count}/{limit} (메인과 서브가 같은 클래스: 클래스 아츠 최대 {limit}개){learned}"
                : $"메인 {slots.Main}/{Gundog.CreationMainArts} · 서브 {slots.Sub}/{Gundog.CreationSubArts} · 공용 {slots.Common} · " +
                  $"합계 {_arts.Count}/{limit}{learned} (공용 아츠는 어느 칸이든 대신할 수 있습니다)";
            _artRow.Add(Muted(counter));

            AddArtGroup("메인 · " + Gundog.FindClass(_main).Name, Gundog.FindClass(_main).Arts);
            if (_sub != _main)
            {
                AddArtGroup("서브 · " + Gundog.FindClass(_sub).Name, Gundog.FindClass(_sub).Arts);
            }

            AddArtGroup("공용", Gundog.CommonArts);
            RefreshArtList();
        }

        private void AddArtGroup(string caption, IEnumerable<GundogArt> arts)
        {
            _artRow.Add(new Label(caption) { style = { marginTop = 4, marginBottom = 4 } });
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            foreach (var art in arts)
            {
                var chosen = art;
                var button = new Button(() => ToggleArt(chosen)) { text = art.Name };
                button.AddToClassList("btn");
                button.AddToClassList("btn-outline");
                button.AddToClassList("sheet-art");
                if (_arts.Any(pick => pick.ArtId == art.ArtId))
                {
                    button.AddToClassList("sheet-art-on");
                }

                row.Add(button);
            }

            _artRow.Add(row);
        }

        private void ToggleArt(GundogArt art)
        {
            _error.text = "";
            if (art.Choice != GundogArtChoice.None)
            {
                ShowChoice(art);
                return;
            }

            if (_arts.RemoveAll(pick => pick.ArtId == art.ArtId) == 0)
            {
                TryAdd(new GundogArtPick(art.ArtId));
            }

            RefreshArts();
            RefreshSkills();
        }

        /// <summary>A choice art: pick the skill or name the weapon it designates, then ADD.</summary>
        private void ShowChoice(GundogArt art)
        {
            _artChoice.Clear();
            _artChoice.Add(new Label($"《{art.Name}》 ") { style = { marginRight = 6 } });
            Func<string> read;
            if (art.Choice == GundogArtChoice.Weapon)
            {
                var weapons = Gundog.WeaponChoices;
                var weapon = new DropdownField("무기", weapons.Select(entry => entry.Name).ToList(), 0);
                weapon.style.minWidth = 200;
                _artChoice.Add(weapon);
                read = () => weapons[Math.Max(0, weapon.index)].Id;
            }
            else
            {
                var skills = Gundog.Skills
                    .Where(skill => art.Choice != GundogArtChoice.SpecialtySkill || skill.IsSpecialty).ToList();
                var dropdown = new DropdownField("기능", skills.Select(skill => skill.Name).ToList(), 0);
                dropdown.style.minWidth = 200;
                _artChoice.Add(dropdown);
                read = () => skills[Math.Max(0, dropdown.index)].SkillId;
            }

            var add = new Button(() =>
            {
                TryAdd(new GundogArtPick(art.ArtId, read()));
                RefreshArts();
                RefreshSkills();
            })
            { text = "ADD" };
            add.AddToClassList("btn");
            add.AddToClassList("btn-primary");
            add.AddToClassList("sheet-art");
            _artChoice.Add(add);
        }

        private void TryAdd(GundogArtPick pick)
        {
            try
            {
                Sheet(_arts.Concat(new[] { pick }));
                _arts.Add(pick);
            }
            catch (ValidationException error)
            {
                _error.text = error.Message;
            }
        }

        private void RefreshArtList()
        {
            _artList.Clear();
            foreach (var pick in _arts.ToList())
            {
                var art = Gundog.FindArt(pick.ArtId);
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginBottom = 4 } };
                var removed = pick;
                row.Add(Step("×", () =>
                {
                    _arts.Remove(removed);
                    RefreshArts();
                    RefreshSkills();
                }));
                var choice = pick.Choice.Length == 0 ? ""
                    : " (" + (art.Choice == GundogArtChoice.Weapon
                        ? Gundog.WeaponChoiceName(pick.Choice)
                        : Gundog.FindSkill(pick.Choice)?.Name ?? pick.Choice) + ")";
                var text = new Label($"《{art.Name}》{choice}  [{art.Timing}]  {art.Summary}");
                text.style.whiteSpace = WhiteSpace.Normal;
                text.style.flexShrink = 1;
                row.Add(text);
                _artList.Add(row);
            }
        }

        // ---- small widgets ----

        private VisualElement Stepper(string caption, Func<int> read, Action<int> write, int low, int high, Label value)
        {
            var row = new VisualElement();
            row.AddToClassList("sheet-row");
            var name = new Label(caption);
            name.AddToClassList("sheet-stat");
            value.text = read().ToString();
            value.AddToClassList("sheet-value");
            value.AddToClassList("text-mono");
            row.Add(name);
            row.Add(Step("-", () =>
            {
                if (read() > low)
                {
                    write(read() - 1);
                    value.text = read().ToString();
                }
            }));
            row.Add(value);
            row.Add(Step("+", () =>
            {
                if (read() < high)
                {
                    write(read() + 1);
                    value.text = read().ToString();
                }
            }));
            return row;
        }

        private static Button Step(string text, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("btn");
            button.AddToClassList("btn-outline");
            button.AddToClassList("sheet-step");
            return button;
        }

        private static Label Muted(string text)
        {
            var label = new Label(text);
            label.AddToClassList("text-muted");
            label.style.marginBottom = 6;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        private void AddIdentity(VisualElement row, string key, string label)
        {
            var field = Field(label);
            field.SetValueWithoutNotify(_loadedText.TryGetValue(key, out var text) ? text : "");
            _identity[key] = field;
            row.Add(field);
        }

        private static TextField Field(string label, bool wide = false)
        {
            var field = new TextField(label);
            field.AddToClassList("sheet-field");
            if (wide)
            {
                field.AddToClassList("sheet-field-wide");
            }

            field.maxLength = wide ? CharacterSheet.MaxNameLength : Gundog.MaxLineLength;
            var caption = field.labelElement;
            caption.style.minWidth = 0;
            caption.style.width = StyleKeyword.Auto;
            caption.style.marginRight = 6;
            caption.style.paddingLeft = 0;
            caption.style.paddingRight = 0;
            caption.style.flexGrow = 0;
            caption.style.unityTextAlign = UnityEngine.TextAnchor.MiddleRight;
            field.style.width = wide ? new StyleLength(new Length(100, LengthUnit.Percent)) : StyleKeyword.Auto;
            field.style.flexGrow = wide ? 1 : 0;
            var input = field.Q(className: "unity-base-field__input");
            if (input != null)
            {
                input.style.backgroundColor = UnityEngine.Color.white;
                input.style.color = new UnityEngine.Color(20f / 255f, 23f / 255f, 26f / 255f);
            }

            return field;
        }

        private static Label Section(string text)
        {
            var label = new Label(text);
            label.AddToClassList("text-section");
            label.AddToClassList("sheet-section");
            label.style.marginTop = 8;
            return label;
        }
    }
}
