using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// Always-show rows, house style (approved 2026-12-25). ONE scroll-windowed list serves the active kind: every slot reads
/// that kind's filtered arrays (Plugin.Settings.Tables.cs) at its offset + slot. A row is a filled 26 px tile in a 28 px
/// slot (ListSlot):
///   [16 px tick box] [game icon 20] [name …] [muted "hidden" tag?] [where-chip, picked only] [muted ID, 84 px] [gear]
/// The row toggles "Always show" (skills: the id; debuffs / buffs: every member id of the name group); a new pick shows
/// on the Bar, an untick forgets the item's settings. The ICON alone opens the item's tooltip; the where-chip and the gear
/// open the Item window (Plugin.Settings.Where.cs / Plugin.Item*.cs). Picked = the kind colour's wash + a kind-coloured
/// box with "✓". Hover follows the rounded tile (Bubble fill around a Bare selectable).
/// Per-refresh cost: each Func is O(1) — a group's picked state and where-chip are cached per slot and recomputed only
/// when the slot shows another row or <see cref="_selVersion"/> moved.
/// </summary>
public sealed partial class Plugin
{
    private const float SelCheckBoxSize = 16f;
    private const float SelIconSize     = 20f;
    private const float HiddenTagW      = 46f;   // "hidden" regular 11 (id "tersembunyi" ≈ 58 → "…")
    // Longest label in the 4.7 tables: a 7-digit buff group with 3-digit extra members — "2033011 +209" (Potion,
    // 210 rows) / "2032011 +159" (Cuisine) — regular 11 ≈ 73; "55226 +1" ≈ 46. Skills top out at 7 digits, no suffix.
    private const float IdColW          = 84f;

    // Bumped on every selection / filter / load change: invalidates the slot caches and the ticked counts.
    private int _selVersion;

    // ── active-kind views (no allocation: they return the existing arrays) ────────────────────────────────────────
    private int      SelFiltCount => _activeTab == 0 ? _stFiltCount : _activeTab == 1 ? _dtFiltCount : _btFiltCount;
    private int      SelOffset    => _activeTab == 0 ? _stOffset    : _activeTab == 1 ? _dtOffset    : _btOffset;
    private int[]    SelFiltIds   => _activeTab == 0 ? _stFiltIds   : _activeTab == 1 ? _dtFiltIds   : _btFiltIds;
    private string[] SelFiltNames => _activeTab == 0 ? _stFiltNames : _activeTab == 1 ? _dtFiltNames : _btFiltNames;
    private bool[]   SelFiltHidden => _activeTab == 0 ? _stFiltHidden : _activeTab == 1 ? _dtFiltHidden : _btFiltHidden;
    private string   SelFilter    => _activeTab == 0 ? _stFilter    : _activeTab == 1 ? _dtFilter    : _btFilter;
    private ColorRgba SelKindColor  => _activeTab == 0 ? CooldownCol : _activeTab == 1 ? DebuffCol : BuffCol;

    // Bound once per profile (a method-group conversion allocates a delegate each time it is written; the bound target is
    // the ACTIVE selection, so a profile switch resets them — Plugin.Profile.cs).
    private Func<int, bool>? _isDebuffTrackedFn, _isBuffTrackedFn;

    // Filtered row i's members (skills: just the id).
    private int[] RowMembers(int i)
        => _activeTab == 0 ? new[] { _stFiltIds[i] } : _activeTab == 1 ? _dtFiltMembers[i] : _btFiltMembers[i];

    // Is filtered row i picked? Skills: its id. Debuffs / buffs: every member of its name group.
    private bool RowTicked(int i)
    {
        if (_activeTab == 0) return _selection.IsCooldownTracked(_stFiltIds[i]);
        return _activeTab == 1
            ? GroupAllTracked(_dtFiltMembers[i], _isDebuffTrackedFn ??= _selection.IsDebuffTracked)
            : GroupAllTracked(_btFiltMembers[i], _isBuffTrackedFn ??= IsBuffTrackedOrGrouped);
    }

    // ── picked counts per kind (header status, kind chips, caption hint) ─────────────────────────────────────────
    // ALWAYS "picked rows as the list shows them": skills = list rows whose id is tracked; debuffs / buffs = fully picked
    // name GROUPS (a variant group = 1). Until a kind's table is loaded its count is TickPending (shown as "…"). Also
    // counted: _barPicked = picked rows that show on the Bar (ShowOn Bar, or Floating over the cap) for the header.
    // Recounted only when _selVersion moved — a walk over the rows, never per refresh.
    private const int TickPending = -1;
    private const string PendingText = "…";
    private int _tickCountVer = -1, _stTicked = TickPending, _dtTicked = TickPending, _btTicked = TickPending, _barPicked;

    private void EnsureTickCounts()
    {
        if (_tickCountVer == _selVersion) return;
        _tickCountVer = _selVersion;
        _stTicked = TickPending;
        int bar = 0;
        if (_stBaseLoaded)
        {
            int n = 0;
            for (int i = 0; i < _stCount; i++)
                if (_selection.IsCooldownTracked(_stIds[i])) { n++; if (OnBar(TileKind.Cooldown, _stIds[i])) bar++; }
            _stTicked = n;
        }
        if (!_buffTabLoaded) { _dtTicked = _btTicked = TickPending; return; }
        _dtTicked = CountTicked(TileKind.Debuff, _dtIds, _dtMembers, _dtCount, _isDebuffTrackedFn ??= _selection.IsDebuffTracked, ref bar);
        _btTicked = CountTicked(TileKind.Buff, _btIds, _btMembers, _btCount, _isBuffTrackedFn ??= IsBuffTrackedOrGrouped, ref bar);
        _barPicked = bar;
    }

    // A picked row (representative id) that shows on the Bar.
    private bool OnBar(TileKind k, int rep)
    {
        var on = _selection.Item(k, rep).ShowOn;
        return on == ShowOn.Bar || on == ShowOn.Floating && _notPlacedKeys.Contains(PKey(k, rep));
    }

    private bool TickCountsReady
    {
        get { EnsureTickCounts(); return _stTicked >= 0 && _dtTicked >= 0 && _btTicked >= 0; }
    }

    private int CountTicked(TileKind k, int[] reps, int[][] members, int count, Func<int, bool> isTracked, ref int bar)
    {
        int n = 0;
        for (int i = 0; i < count; i++)
            if (GroupAllTracked(members[i], isTracked)) { n++; if (OnBar(k, reps[i])) bar++; }
        return n;
    }

    // ── per-slot cache ────────────────────────────────────────────────────────────────────────────────────────────
    // Keyed by (kind, filtered row index, _selVersion): a filter / load / toggle bumps the version.
    private readonly int[]  _slotRow    = new int[SettingsPoolSize];
    private readonly int[]  _slotTab    = new int[SettingsPoolSize];
    private readonly int[]  _slotVer    = NewFilled(SettingsPoolSize, -1);
    private readonly bool[] _slotTicked = new bool[SettingsPoolSize];

    private static int[] NewFilled(int n, int v) { var a = new int[n]; Array.Fill(a, v); return a; }

    private static FmtCache[] NewFmtCaches(int n)
    {
        var a = new FmtCache[n];
        for (int i = 0; i < n; i++) a[i] = new FmtCache();
        return a;
    }

    private bool SlotTicked(int slot)
    {
        int i = SelOffset + slot;
        if (i < 0 || i >= SelFiltCount) return false;
        if (_slotRow[slot] != i || _slotTab[slot] != _activeTab || _slotVer[slot] != _selVersion)
        {
            _slotRow[slot] = i; _slotTab[slot] = _activeTab; _slotVer[slot] = _selVersion;
            _slotTicked[slot] = RowTicked(i);
            _slotWhere[slot] = _slotTicked[slot] ? RowWhere(ActiveKind, SelFiltIds[i]) : WhereChip.None;   // Plugin.Settings.Where.cs
        }
        return _slotTicked[slot];
    }

    // The row is an internal effect (no name or no icon): the muted "hidden" tag.
    private bool SlotHidden(int slot)
    {
        int i = SelOffset + slot;
        var h = SelFiltHidden;
        return i >= 0 && i < SelFiltCount && i < h.Length && h[i];
    }

    // ── the tile ──────────────────────────────────────────────────────────────────────────────────────────────────
    private HudElement BuildEffectRow(int slot) => new BubbleElement(new SelectableElement(
        new RowElement(new HudElement[]
        {
            new SpacerElement(2f, ListTileHeight),   // height strut + (with the 6 px gap) the 8 px left inset
            EffectTickBox(slot),
            // The icon is its own (Bare) click target → the item tooltip; the rest of the row toggles. Fixed cell +
            // centring Row: a bare picture in a Cell is stretched sideways (the icon-squish gotcha).
            new CellElement(new RowElement(new HudElement[]
                {
                    new SelectableElement(
                        new GameTextureElement(() => SlotIcon(slot), (int)SelIconSize, (int)SelIconSize, () => SlotUv(slot)),
                        OnClick: () => OnSettingIconClick(ActiveKind, slot)) { Bare = true },
                }, Gap: 0.01f, Justify: RowJustify.Center), Width: SelIconSize),
            new CellElement(new TextElement(() => SlotName(slot), Color: () => TextColor(), NoWrap: true) { Ellipsize = true },
                Weight: 1f),
            // "hidden": a no-else Conditional, so a normal row gives its width to the name.
            new ConditionalElement(() => SlotHidden(slot), new CellElement(new TextElement(() => _loc.T("cd.sel.hidden"),
                Color: () => MutedText(), Align: TextAlign.Right, NoWrap: true, FontSize: 11)
                { RichEmoji = true, Ellipsize = true }, Width: HiddenTagW)) { Prebuild = true },
            // Where-chip: a tick shows the chip at once, an untick drops it (no "Added" / "Removed" flash — owner
            // 2026-12-25: the chip itself is the feedback). A no-else Conditional (owner 2026-12-29): an unpicked row
            // gives the empty chip space to the name. Everything right of it is fixed-width, so the ID column keeps
            // its x either way; a pick only ellipsizes the name shorter.
            new ConditionalElement(() => SlotWhere(slot) != WhereChip.None,
                new CellElement(WhereChipCell(slot), Width: WhereChipW)) { Prebuild = true },   // Plugin.Settings.Where.cs
            // ID column (approved 2026-12-29; after the chip since the owner's follow-up): fixed IdColW, muted regular
            // 11 (TMP face via RichEmoji, like the chip), right-aligned against the gear on EVERY row, so the IDs line
            // up picked or not. "55226 +1" for a name group (representative id + the other members).
            new CellElement(new TextElement(() => SlotIdText(slot), Color: () => MutedText(), Align: TextAlign.Right,
                NoWrap: true, FontSize: 11) { RichEmoji = true, Ellipsize = true }, Width: IdColW),
            GearButtonSmall(slot),
            new SpacerElement(2f, 1f),               // right inset
        }, Gap: 6f),
        OnClick: () => ToggleSlot(slot))
        { Bare = true, OnHover = over => SetSelSlotHover(slot, over) })
    {
        FillColorFn = () => Fade(EffectTileFill(slot)),
        CornerRadius = TileRadius, PaddingX = 0f, PaddingY = 0f,
    };

    private TileKind ActiveKind => _activeTab == 0 ? TileKind.Cooldown : _activeTab == 1 ? TileKind.Debuff : TileKind.Buff;

    // Tile → kind wash (picked); hover lightens either.
    private ColorRgba EffectTileFill(int slot)
    {
        var fill = !SlotTicked(slot) ? TileColor() : Over(SelKindColor with { A = RowWashAlpha }, TileColor());
        return SelSlotHovered(slot) ? HoverFill(fill) : fill;
    }

    // 16 px rounded tick box: picked = solid kind colour + "✓", unpicked = an empty Neutral box. The glyph is white or
    // near-black, whichever reads on the fill (white on the light cyan fails 3:1 → dark, as in the prototype). One element
    // (live glyph + live fill), so ticking never rebuilds anything. Text.Height pins the plain 14 px glyph's line box to 16.
    private HudElement EffectTickBox(int slot) => new CellElement(new BubbleElement(new RowElement(new HudElement[]
        {
            new SpacerElement(0f, SelCheckBoxSize),
            new TextElement(() => !SlotTicked(slot) ? string.Empty : "✓",
                () => EnsureContrast(White, SelKindColor, SolidMinContrast),
                Width: SelCheckBoxSize, Align: TextAlign.Center, NoWrap: true) { Height = SelCheckBoxSize },
        }, Gap: 0.01f, Justify: RowJustify.Center))
    {
        FillColorFn = () => Fade(!SlotTicked(slot) ? NeutralFill() : SelKindColor),
        CornerRadius = 4f, PaddingX = 0f, PaddingY = 0f,
    }, Width: SelCheckBoxSize);

    private object? SlotIcon(int slot) => _activeTab == 0 ? StIcon(slot) : _activeTab == 1 ? DtIcon(slot) : BtIcon(slot);

    // Per-kind icon resolvers (also used by the tooltip, Plugin.Tooltip.cs). Skills prefer the Imagine art.
    private object? StIcon(int idx)
    {
        int i = _stOffset + idx;
        if (i >= _stFiltCount) { _stUv[idx] = default; return null; }
        return _services.GameAssets.LoadImagineIcon(_stFiltIds[i], out _stUv[idx])
            ?? _services.GameAssets.LoadSkillIcon(_stFiltIds[i], out _stUv[idx]);
    }

    private object? DtIcon(int idx)
    {
        int i = _dtOffset + idx;
        if (i >= _dtFiltCount) { _dtUv[idx] = default; return null; }
        return _services.GameAssets.LoadBuffIcon(_dtFiltIds[i], out _dtUv[idx])
            ?? EffectPlaceholder(_dtFiltIds[i], true, SelIconSize, false, ref _dtUv[idx]);   // Plugin.EffectPlaceholder.cs
    }

    private object? BtIcon(int idx)
    {
        int i = _btOffset + idx;
        if (i >= _btFiltCount) { _btUv[idx] = default; return null; }
        return _services.GameAssets.LoadBuffIcon(_btFiltIds[i], out _btUv[idx])
            ?? EffectPlaceholder(_btFiltIds[i], false, SelIconSize, false, ref _btUv[idx]);
    }
    private UvRect  SlotUv(int slot)   => _activeTab == 0 ? _stUv[slot] : _activeTab == 1 ? _dtUv[slot] : _btUv[slot];

    // "2505" / "55226 +1", one FmtCache per pool slot: formatted only when the slot shows another id or group size, never
    // per refresh (Plugin-Performance-Rules §2). The "+N" is a number, not localized.
    private const string IdFmt = "{0}", IdGroupFmt = "{0} +{1}";
    private readonly FmtCache[] _slotIdFmt = NewFmtCaches(SettingsPoolSize);

    private string SlotIdText(int slot)
    {
        int i = SelOffset + slot;
        if (i < 0 || i >= SelFiltCount) return string.Empty;
        int n = _activeTab == 0 ? 1 : (_activeTab == 1 ? _dtFiltMembers[i] : _btFiltMembers[i]).Length;
        int id = SelFiltIds[i];
        return n > 1 ? _slotIdFmt[slot].Get(IdGroupFmt, id, n - 1) : _slotIdFmt[slot].Get(IdFmt, id);
    }

    private string SlotName(int slot)
    {
        int i = SelOffset + slot;
        return i < SelFiltCount ? SelFiltNames[i] : string.Empty;
    }

    // ── hover (per pool slot) ─────────────────────────────────────────────────────────────────────────────────────
    // Keyed by the slot's LOGICAL row: when the slot is re-bound to another row (scroll, filter, kind), the flag resets
    // until the pointer re-enters, so a recycled slot never inherits the previous row's hover.
    private readonly bool[] _selSlotHover    = new bool[SettingsPoolSize];
    private readonly int[]  _selSlotHoverRow = new int[SettingsPoolSize];

    private void SetSelSlotHover(int slot, bool over)
    {
        _selSlotHover[slot] = over;
        _selSlotHoverRow[slot] = SelOffset + slot;
    }

    private bool SelSlotHovered(int slot)
    {
        if (_selSlotHoverRow[slot] != SelOffset + slot) { _selSlotHoverRow[slot] = SelOffset + slot; _selSlotHover[slot] = false; }
        return _selSlotHover[slot];
    }

    // ── click ─────────────────────────────────────────────────────────────────────────────────────────────────────
    // Toggle the row. A group is ON only when every member id is tracked (a partial group reads OFF, so one tap selects
    // all of it); selection stays per-id. No re-sort on click (rows never jump under the cursor); the next kind switch /
    // search re-sorts picked to the top.
    private void ToggleSlot(int slot)
    {
        int i = SelOffset + slot;
        if (i < 0 || i >= SelFiltCount) return;
        bool on = !RowTicked(i);
        SetRowPicked(ActiveKind, RowMembers(i), on);
    }

    // Pick / unpick a whole list row: every member id (debuffs through SetDebuff, which keeps the imagine-lockout opt-out
    // per id); a buff NAME group is also picked as a whole, so members a later season adds follow it (owner 2026-11-20).
    // Unpicking forgets the item settings. Saved at once; the Bar / Floating set follow on the next tick.
    private void SetRowPicked(TileKind kind, int[] members, bool on)
    {
        foreach (int id in members)
        {
            if (kind == TileKind.Cooldown)    _selection.SetCooldown(id, on);
            else if (kind == TileKind.Debuff) _selection.SetDebuff(id, on);
            else                              _selection.SetBuff(id, on);
        }
        if (kind == TileKind.Buff && members.Length > 0)
            _selection.SetBuffGroup(members[0], _rawBuffNameFn(members[0]), on, _rawBuffNameFn);
        SaveProfile();
        _selVersion++;
        OnTrackedChanged();   // Plugin.Placed.cs
    }
}
