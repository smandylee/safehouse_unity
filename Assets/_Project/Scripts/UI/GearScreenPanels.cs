using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;
using UnityEngine.UIElements;

namespace Safehouse.UI
{
    /// <summary>The GEAR screen's panels about the character (health, abilities, load) and its stash tools and buttons.</summary>
    public sealed partial class GearScreenController
    {
        private const string FilterAll = "all";
        private const string FilterMeds = "meds";
        private const string FilterBarter = "barter";

        private TextField _search;
        private string _filter = FilterAll;
        private Button _equip;
        private Button _transfer;

        private void WirePanels()
        {
            _search = _root.Q<TextField>("field-search");
            _search.RegisterValueChangedCallback(_ => ApplyFilter());
            foreach (var filter in new[] { FilterAll, FilterMeds, FilterBarter })
            {
                var chosen = filter;
                _root.Q<Button>("filter-" + filter).clicked += () =>
                {
                    _filter = chosen;
                    ApplyFilter();
                };
            }

            _root.Q<Button>("button-sort").clicked += () => TrySortStash();
            _root.Q<Button>("button-deploy").clicked += () => ScreenNavigator.Go("scavenge");
            _equip = _root.Q<Button>("button-equip");
            _equip.clicked += () => Report(TryEquipSelected());
            _transfer = _root.Q<Button>("button-transfer");
            _transfer.clicked += () => Report(TryTransferSelected());
        }

        private void Report(string error)
        {
            if (error != null)
            {
                ShowMessage(error);
            }
        }

        // ---- the character ----

        private void RefreshCharacterPanels()
        {
            var profile = _session.Profile;
            var health = _root.Q<VisualElement>("health-panel");
            health.Clear();
            foreach (var part in CharacterSheet.BodyPartMaxHealth)
            {
                var current = profile.BodyParts[part.Key];
                var hurt = profile.Conditions.TryGetValue(part.Key, out var conditions) && conditions.Count > 0;
                health.Add(HealthRow(part.Key.Replace("left_", "l. ").Replace("right_", "r. ").ToUpperInvariant(), $"{current} / {part.Value}",
                    current == 0 || hurt ? "text-danger" : current < part.Value ? "text-warn" : "text-good"));
            }

            health.Add(HealthRow("TOTAL", $"{profile.Health} / {CharacterSheet.MaxHealth}", null));

            var abilities = _root.Q<VisualElement>("abilities-grid");
            abilities.Clear();
            foreach (var stat in Gundog.Abilities)
            {
                var cell = new VisualElement();
                cell.style.width = Length.Percent(25);
                cell.style.alignItems = Align.Center;
                cell.style.marginBottom = 2;
                var value = new Label(profile.Gundog.Abilities[stat.StatId].ToString());
                value.AddToClassList("text-mono");
                value.style.fontSize = 16;
                cell.Add(value);
                var name = new Label(stat.Name.ToUpperInvariant());
                name.AddToClassList("text-label");
                name.style.fontSize = 8;
                cell.Add(name);
                abilities.Add(cell);
            }

            _root.Q<Label>("label-class").text = profile.Gundog.HasClass
                ? $"{profile.Gundog.MainClass} / {profile.Gundog.SubClass}".ToUpperInvariant()
                : "NO CLASS YET";

            string Worn(string slot) =>
                profile.Loadout.Get(slot) is EquippedItem item ? _catalog[item.ItemId].Name.ToUpperInvariant() : "NONE";
            _root.Q<Label>("label-rig").text = "RIG — " + Worn(LoadoutSlots.Rig);
            _root.Q<Label>("label-rig-size").text = $"{profile.Rig.StashWidth} × {profile.Rig.StashHeight}";
            _root.Q<Label>("label-backpack").text = "BACKPACK — " + Worn(LoadoutSlots.Backpack);
            _root.Q<Label>("label-backpack-size").text = $"{profile.Backpack.StashWidth} × {profile.Backpack.StashHeight}";

            var weight = profile.Rig.Stash.Concat(profile.Backpack.Stash).Select(item => item.ItemId)
                .Concat(profile.Loadout.Items.Select(item => item.ItemId)).Sum(id => (double)_catalog[id].Weight);
            _root.Q<Label>("label-weight").text = $"{weight:0.0} KG";
            var penalty = GundogCarry.Penalty(profile, _catalog);
            _root.Q<Label>("label-load").text = penalty == 0 ? "" : $"OVERLOADED −{Math.Abs(penalty)}%";
            var total = _root.Q<Label>("label-health");
            total.text = profile.Health.ToString();
            total.EnableInClassList("text-good", profile.Health * 2 >= CharacterSheet.MaxHealth);
            total.EnableInClassList("text-danger", profile.Health * 2 < CharacterSheet.MaxHealth);
            _root.Q<Label>("label-health-max").text = $"/ {CharacterSheet.MaxHealth} HP";
            _root.Q<Label>("label-conditions").text = string.Join("  ·  ", profile.Conditions.Where(pair => pair.Value.Count > 0)
                .Select(pair => $"{string.Join(", ", pair.Value)} — {pair.Key}".Replace('_', ' ').ToUpperInvariant()));
            ApplyFilter();
            RefreshSelectionButtons();
        }

        private static VisualElement HealthRow(string name, string value, string style)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.SpaceBetween;
            row.style.marginBottom = 3;
            var label = new Label(name);
            label.AddToClassList("text-label");
            row.Add(label);
            var number = new Label(value);
            number.AddToClassList("text-mono");
            number.style.fontSize = 11;
            if (style != null)
            {
                number.AddToClassList(style);
            }

            row.Add(number);
            return row;
        }

        // ---- the stash's tools ----

        private bool Matches(ItemDefinition item) =>
            (string.IsNullOrWhiteSpace(_search.value)
             || item.Name.IndexOf(_search.value.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
            && (_filter == FilterAll
                || _filter == FilterMeds && (item.Category == "Meds" || item.Category == "Medical supplies")
                || _filter == FilterBarter && _gear.SlotOf(item.ItemId) == null && item.Category != "Ammo" && item.Category != "Meds");

        /// <summary>Dims what the search and filter leave out; nothing moves, so the grid stays what it is.</summary>
        private void ApplyFilter()
        {
            foreach (var filter in new[] { FilterAll, FilterMeds, FilterBarter })
            {
                _root.Q<Button>("filter-" + filter).EnableInClassList("filter-on", filter == _filter);
            }

            foreach (var item in StashView.Grid.Stash)
            {
                if (_cellsByInstanceId.TryGetValue(item.InstanceId, out var cell))
                {
                    cell.style.opacity = Matches(_catalog[item.ItemId]) ? 1f : 0.15f;
                }
            }
        }

        /// <summary>Packs the stash, the biggest items first. Returns why it could not, or null.</summary>
        public string TrySortStash()
        {
            var blocked = ProfileRules.StashEditError(_session.Profile);
            if (blocked != null)
            {
                ShowMessage(blocked);
                return blocked;
            }

            var sorted = StashView.Grid.With(new ItemInstance[0]);
            foreach (var item in StashView.Grid.Stash
                         .OrderByDescending(item => _catalog[item.ItemId].Width * _catalog[item.ItemId].Height)
                         .ThenBy(item => _catalog[item.ItemId].Category, StringComparer.Ordinal)
                         .ThenBy(item => item.ItemId, StringComparer.Ordinal))
            {
                var spot = PlacementRules.FirstFit(sorted, _catalog, item.ItemId);
                if (spot == null)
                {
                    const string full = "The stash is too full to sort.";
                    ShowMessage(full);
                    return full;
                }

                sorted = sorted.With(sorted.Stash.Concat(new[]
                {
                    ItemInstance.Create(item.InstanceId, item.ItemId, spot.Value.X, spot.Value.Y, spot.Value.Rotation),
                }));
            }

            var error = Persist(new Dictionary<GridView, StashGrid> { [StashView] = sorted });
            if (error == null)
            {
                StashView.Grid = sorted;
                RefreshAll();
            }

            return error;
        }

        // ---- the selected item ----

        private void RefreshSelectionButtons()
        {
            var itemId = _selectedInstanceId == null ? null : ItemIdOf(_selectedInstanceId);
            var worn = itemId != null && _loadout.FindByInstance(_selectedInstanceId) != null;
            var view = itemId == null || worn ? null : TryViewOf(_selectedInstanceId);
            _equip.text = worn ? "TAKE OFF" : "EQUIP";
            _equip.SetEnabled(itemId != null && (worn || _gear.SlotOf(itemId) != null)
                && ProfileRules.GearEditError(_session.Profile) == null);
            _transfer.text = view == StashView ? "TO BACKPACK" : "TO STASH";
            _transfer.SetEnabled(view != null && ProfileRules.StashEditError(_session.Profile) == null);
        }

        /// <summary>Puts the selected item on, or takes it off into the stash. Returns why it could not, or null.</summary>
        public string TryEquipSelected()
        {
            if (_selectedInstanceId == null)
            {
                return "Select an item first.";
            }

            var itemId = ItemIdOf(_selectedInstanceId);
            if (_loadout.FindByInstance(_selectedInstanceId) == null)
            {
                return TryEquipItem(_selectedInstanceId, _gear.SlotOf(itemId));
            }

            var spot = PlacementRules.FirstFit(StashView.Grid, _catalog, itemId);
            return spot == null
                ? "There is no room for it in the stash."
                : TryUnequipItem(_selectedInstanceId, StashGridName, spot.Value.X, spot.Value.Y, spot.Value.Rotation);
        }

        /// <summary>Moves the selected item between the stash and the backpack. Returns why it could not, or null.</summary>
        public string TryTransferSelected()
        {
            var view = _selectedInstanceId == null ? null : TryViewOf(_selectedInstanceId);
            if (view == null)
            {
                return "Select an item in the stash, rig or backpack first.";
            }

            var target = view == StashView ? _views[2] : StashView;
            var spot = PlacementRules.FirstFit(target.Grid, _catalog, ItemIdOf(_selectedInstanceId));
            return spot == null
                ? "There is no room for it there."
                : TryTransferItem(_selectedInstanceId, target.Name, spot.Value.X, spot.Value.Y, spot.Value.Rotation);
        }
    }
}
