using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The Item window's state + actions (approved 2026-12-25; UI: Plugin.Item.Window.cs). It edits ONE list row — a skill,
/// or a debuff / buff name group (every member gets the same settings). Opened from a row's where-chip or gear, centred on
/// Settings and in front (house OpenCentred); another row's chip / gear re-targets an open window (fronted again — the
/// CLAUDE.md Rule 5 exception for re-opening a visible child from its parent).
/// An unpicked row can be opened too: choosing Show on picks it with that choice (e.g. Never = hide one buff from
/// "Show all buffs" without ticking it first). Every change saves the active profile at once.
/// </summary>
public sealed partial class Plugin
{
    private IWindowControl _itemWin = null!;
    private CentreBurst? _itemCentre;
    private Func<IWindowControl?>? _settingsAnchorFn;

    private TileKind _itemKind;
    private int      _itemId;                         // the row's representative id
    private int[]    _itemMembers = Array.Empty<int>();
    private string   _itemName = string.Empty;
    private UvRect   _itemUv;

    private void OpenItemFromSlot(int slot)
    {
        int i = SelOffset + slot;
        if (i < 0 || i >= SelFiltCount) return;
        OpenItem(ActiveKind, SelFiltIds[i], RowMembers(i), StripTags(SelFiltNames[i]));
    }

    private void OpenItem(TileKind kind, int id, int[] members, string name)
    {
        _itemKind = kind; _itemId = id; _itemMembers = members; _itemName = name;
        _itemPickedVer = -1;
        _itemWin.SetVisible(true);
        _itemWin.BringToFront();   // house OpenCentred: always front (already visible → re-target, Rule 5 exception)
        _itemWin.MarkDirty();
        (_itemCentre ??= new CentreBurst(_itemWin, _services.Framework, ItemWindowH)).Start(_settingsAnchorFn ??= () => _settings);
    }

    private void CloseItemWindow()
    {
        _itemCentre?.Stop();
        if (_itemWin.IsShown) _itemWin.SetVisible(false);
    }

    // Is the open row picked? Cached per _selVersion (a group can have many members; several Funcs ask per refresh).
    private int  _itemPickedVer = -1;
    private bool _itemPicked;

    private bool ItemPicked
    {
        get
        {
            if (_itemPickedVer == _selVersion) return _itemPicked;
            _itemPickedVer = _selVersion;
            _itemPicked = _itemKind switch
            {
                TileKind.Cooldown => _selection.IsCooldownTracked(_itemId),
                TileKind.Debuff   => GroupAllTracked(_itemMembers, _isDebuffTrackedFn ??= _selection.IsDebuffTracked),
                _                 => GroupAllTracked(_itemMembers, _isBuffTrackedFn ??= IsBuffTrackedOrGrouped),
            };
            return _itemPicked;
        }
    }

    private ItemCfg ItemNow => _selection.Item(_itemKind, _itemId);
    private bool ItemIs(ShowOn on) => ItemPicked && ItemNow.ShowOn == on;
    private bool ItemFloating => ItemIs(ShowOn.Floating);

    // Floating is full for this row: MaxPlaced windows exist and none is this row's (ShowRules.FloatingFull) → the Floating
    // pill is recessed and the SHOW ON warning shows. Two reads per poll (a count + one hash lookup).
    private bool ItemFloatingFull => ShowRules.FloatingFull(_placedCount, _placedKeys.Contains(PKey(_itemKind, _itemId)));

    private readonly FmtCache _itemFullFmt = new();
    private string ItemFullText() => ItemFloatingFull ? _itemFullFmt.Get(_loc.T("cd.item.floatFull"), MaxPlaced) : string.Empty;

    // ── actions ───────────────────────────────────────────────────────────────────────────────────────────────────
    private void SetItemShowOn(ShowOn on)
    {
        // The 51st Floating item is refused, never created as a "Bar · limit" fallback (the pill is recessed anyway).
        if (on == ShowOn.Floating && ItemFloatingFull) return;
        if (!ItemPicked) SetRowPicked(_itemKind, _itemMembers, true);   // Plugin.Settings.Rows.cs
        ApplyItemCfg(ItemNow with { ShowOn = on });
    }

    private void SetItemStyle(FloatStyle s) { if (ItemFloating) ApplyItemCfg(ItemNow with { Style = s }); }
    private void SetItemSize(int pct)       { if (ItemFloating) ApplyItemCfg(ItemNow with { Size = pct }); }
    private void SetItemNames(TileNames n)   { if (ItemFloating && ItemNow.Style == FloatStyle.Tile) ApplyItemCfg(ItemNow with { Names = n }); }

    // WHEN NOT ACTIVE (approved 2026-12-29): Hide / Keep showing. Like Show on, an unpicked row is picked first (on the
    // Bar). Recessed — and refused here — while Show on = Never (nothing shows, so there is nothing to keep).
    private bool ItemKeepEnabled => !ItemIs(ShowOn.Never);
    private void SetItemKeep(bool keep)
    {
        if (!ItemKeepEnabled) return;
        if (!ItemPicked) SetRowPicked(_itemKind, _itemMembers, true);
        ApplyItemCfg(ItemNow with { Keep = keep });
    }

    // Every member gets the same settings, then one save; the Floating set re-syncs NOW when the tables are loaded, so the
    // list's where-chip can say "Bar · limit" right away.
    private void ApplyItemCfg(ItemCfg c)
    {
        if (c == ItemNow) return;
        foreach (int m in _itemMembers) _selection.SetItem(_itemKind, m, c);
        _selection.SetItem(_itemKind, _itemId, c);
        SaveProfile();
        _selVersion++;
        OnTrackedChanged();
        if (_stBaseLoaded && _buffTabLoaded) SyncPlaced();   // Plugin.Placed.cs
    }

    private void RemoveItem()
    {
        if (!ItemPicked) return;
        SetRowPicked(_itemKind, _itemMembers, false);   // forgets the settings too
        CloseItemWindow();
    }

    // ── header ────────────────────────────────────────────────────────────────────────────────────────────────────
    private object? ItemIcon()
    {
        var ga = _services.GameAssets;
        return _itemKind == TileKind.Cooldown
            ? ga.LoadImagineIcon(_itemId, out _itemUv) ?? ga.LoadSkillIcon(_itemId, out _itemUv)
            : ga.LoadBuffIcon(_itemId, out _itemUv) ?? EffectPlaceholder(_itemId, _itemKind == TileKind.Debuff, 36f, false, ref _itemUv);
    }

    // "Buff · id 2110 · group of 3" — recomposed only when the row, the language or the template changes.
    private string? _itemSubTpl, _itemSubKind;
    private int _itemSubId = -1, _itemSubN = -1;
    private string _itemSub = string.Empty;

    private string ItemSub()
    {
        string kind = _loc.T(_itemKind == TileKind.Cooldown ? "cd.kind.skill" : _itemKind == TileKind.Debuff ? "cd.kind.debuff" : "cd.kind.buff");
        int n = _itemMembers.Length;
        string tpl = _loc.T(n > 1 ? "cd.item.subGroup" : "cd.item.sub");
        if (!ReferenceEquals(tpl, _itemSubTpl) || !ReferenceEquals(kind, _itemSubKind) || _itemId != _itemSubId || n != _itemSubN)
        {
            _itemSubTpl = tpl; _itemSubKind = kind; _itemSubId = _itemId; _itemSubN = n;
            try { _itemSub = string.Format(System.Globalization.CultureInfo.CurrentCulture, tpl, kind, _itemId, n); }
            catch (FormatException) { _itemSub = tpl; }
        }
        return _itemSub;
    }
}
