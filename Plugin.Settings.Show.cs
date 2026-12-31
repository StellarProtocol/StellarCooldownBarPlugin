using System;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The ALWAYS SHOW panel (approved 2026-12-25; TargetLens Select-window recipe):
///   caption "ALWAYS SHOW" … muted "picked items · N" (picked rows of all three types)
///   [Skills n] [Debuffs n] [Buffs n] — kind tabs, on = bold in the bar's own kind colour on its 22 % wash
///   [search …] [✕] [Hidden] — the on/off "Hidden" list filter (owner 2026-12-25)
///   ONE scroll-windowed list serving the active kind (Plugin.Settings.Rows.cs), or "No skills match “q”". Hidden items
///   (tagged "hidden") are listed only with the Hidden chip On, or when picked; the Show hidden switches don't affect it.
/// Switching kind keeps each kind's own search, re-sorts (picked to the top) and resets the scroll; so do opening the
/// window, a search edit and the Hidden chip.
/// </summary>
public sealed partial class Plugin
{
    // Kind chips "Debuffs 11": name + count as ONE unit centred in the fixed chip (owner 2026-12-25: was left-aligned). The
    // count sits in a min-width slot sized for 2 digits (regular 14 ≈ 8 px a digit), so the name doesn't shift when the
    // count goes 9 → 10; 3+ digits widen the slot. 3 × 107 + 2 × 4 = 329 ≤ 420 (house rule 10; en / fil "Debuffs" ≈ 52
    // bold 13 + 4 + 18 = 74 fits with room).
    private const float KindChipW      = 107f;
    private const float KindCountSlotW = 18f;
    // "Hidden" list-filter chip: 28 px (the search row's height), wide enough for id "Tersembunyi" (≈ 80 bold 13).
    private const float HiddenChipW    = 90f;
    private const float SearchW        = PanelInnerW - IconButtonSize - HiddenChipW - 2f * PanelGap;   // 290 (246 at the 396 px column)
    private static readonly float ListBaseH = ListHeight(6);   // 166 — flexible: takes the window's spare height

    private int  _activeTab;        // 0 = Skills, 1 = Debuffs, 2 = Buffs
    private bool _selScrollReset;

    // The list's "Hidden" chip: a plugin-level UI preference in the plugin's own config keys, NOT part of a profile (it
    // only filters what the picker lists). Default Off for everyone; read once when the window is built.
    private const string ListShowHiddenKey = "ui.list_show_hidden";
    private bool _listShowHidden;

    private HudElement BuildShowSection()
    {
        _listShowHidden = _cfg.Get(ListShowHiddenKey, false);
        var pool = new HudElement[SettingsPoolSize];
        for (int i = 0; i < SettingsPoolSize; i++) pool[i] = ListSlot(BuildEffectRow(i));   // Plugin.Settings.Rows.cs
        var list = new VirtualListElement(SelListCount, ListRowPitch, pool, SetSelOffset, Height: ListBaseH)
        {
            ResetScroll = ConsumeSelScrollReset,
        };
        // Search with no matches: a centred muted note in the same (flexible) list area.
        var empty = new ColumnElement(new HudElement[]
        {
            new SpacerElement(0f, ListBaseH / 2f - 10f),
            new TextElement(SelectEmptyText, Color: () => MutedText(), Align: TextAlign.Center, NoWrap: true)
                { Ellipsize = true },
        }, Gap: 0.01f);

        return SectionPanel(() => _loc.T("cd.sec.always"), ShowHint, new HudElement[]
        {
            new RowElement(new HudElement[] { KindChip(0), KindChip(1), KindChip(2) }, Gap: 4f),
            new RowElement(new HudElement[]
            {
                // One field for all kinds: Get returns the ACTIVE kind's filter, so a switch re-seeds it with that
                // kind's own search; typing filters the active kind only.
                new InputElement(() => SelFilter, SetSelFilter, SearchW, OnChange: SetSelFilter)
                {
                    SingleLine  = true,   // one fixed 28 px line: a long paste scrolls sideways instead of growing the panel
                    Placeholder = () => _loc.T(_activeTab == 0 ? "cd.search.skills"
                                              : _activeTab == 1 ? "cd.search.debuffs" : "cd.search.buffs"),
                },
                ClearButton(() => SetSelFilter(string.Empty)),
                HiddenFilterChip(),
            }, Gap: PanelGap),
            new ConditionalElement(SelectShowsEmpty, empty, list, Fill: true),
        });
    }

    // One kind chip "Skills 2": on = the kind's colour (cyan / red / green — the bar's tile colours) bold on its 22 %
    // wash, off = muted on the Tile; the ticked count is regular weight in both. Two complete chips in one fixed cell,
    // swapped by a Conditional (bold can't toggle live), sharing one hover flag — switching never moves anything.
    // Layout: a chip-wide Cell around a CENTRED Row [Cell(name), Cell(count slot)]. Both Row children MUST be plain,
    // content-sized CellElements: DropBold and the count slot are Columns, and a Column in a Row reports itself growable,
    // so it swallows the Row's spare width and Justify.Center has nothing left to centre (in game 2026-12-25, 9f5f1ba:
    // inactive tabs sat left, the active one read "Skills ········ 4" — WindowBuilder-Patterns "DropBold / any Column in
    // a centred Row steals the spare width"). A Cell with no Width / Weight is content-sized and never grows.
    private HudElement KindChip(int tab)
    {
        var hover = new HoverFlag();
        string key = tab == 0 ? "cd.tab.skills" : tab == 1 ? "cd.tab.debuffs" : "cd.tab.buffs";
        var kind = tab == 0 ? CooldownCol : tab == 1 ? DebuffCol : BuffCol;
        ColorRgba OnFill() => Over(kind with { A = AccentWashAlpha }, PanelColor());
        ColorRgba OnText() => EnsureContrast(kind, OnFill(), SolidMinContrast);
        string Label() => _loc.T(key);
        string Count() => KindTickedText(tab);
        void Pick() => SwitchTab(tab);
        HudElement Inner(bool on) => new CellElement(new RowElement(new HudElement[]
        {
            new CellElement(on
                ? DropBold(new TextElement(Label, Color: () => OnText(), NoWrap: true, FontSize: 13) { Bold = true })
                : new TextElement(Label, Color: () => MutedText(), NoWrap: true)),
            CountSlot(Count, () => on ? Mix(OnText(), OnFill(), 0.2f) : MutedText(), KindCountSlotW),
        }, Gap: 4f, Justify: RowJustify.Center), Width: KindChipW);
        return new CellElement(new ConditionalElement(() => _activeTab == tab,
            ChipShell(Inner(true), OnFill, hover, Pick, KindChipW),
            ChipShell(Inner(false), TileColor, hover, Pick, KindChipW)), Width: KindChipW);
    }

    // A left-aligned count in a MIN-width slot: a fixed-width zero-height strut over the text, so the column is never
    // narrower than `minW` but a longer count widens it (a fixed Cell would clip / spill it). The plain Cell around the
    // Column makes it content-sized: a bare Column in a Row is growable and would stretch across the chip.
    private static HudElement CountSlot(Func<string> count, Func<ColorRgba> color, float minW) => new CellElement(
        new ColumnElement(new HudElement[]
        {
            new SpacerElement(minW, 0.01f),
            new TextElement(count, Color: () => color(), NoWrap: true),
        }, Gap: 0.01f));

    // The "Hidden" list filter: On = green bold on the green wash (the house On/Off chip's On), Off = muted on the Tile;
    // the label is "Hidden" in both states. 28 px, so it lines up with the search field and the ✕.
    private HudElement HiddenFilterChip()
    {
        var hover = new HoverFlag();
        ColorRgba OnFill() => Over(SuccessColor() with { A = AccentWashAlpha }, PanelColor());
        Func<string> label = () => _loc.T("cd.sel.hiddenFilter");
        void Click() => SetListShowHidden(!_listShowHidden);
        return new CellElement(new ConditionalElement(() => _listShowHidden,
            ChipShell(DropBold(new TextElement(label, Color: () => EnsureContrast(SuccessColor(), OnFill(), SolidMinContrast),
                    Width: HiddenChipW, Align: TextAlign.Center, NoWrap: true, FontSize: 13) { Bold = true, Ellipsize = true }),
                OnFill, hover, Click, HiddenChipW, SettingsRowH),
            ChipShell(new TextElement(label, Color: () => MutedText(),
                    Width: HiddenChipW, Align: TextAlign.Center, NoWrap: true) { Ellipsize = true },
                TileColor, hover, Click, HiddenChipW, SettingsRowH)), Width: HiddenChipW);
    }

    // Saved at once (plugin-level key, never a profile's). The active kind re-filters now (scroll back to the top); the
    // other kinds re-filter on their next switch, which always re-applies.
    private void SetListShowHidden(bool on)
    {
        if (_listShowHidden == on) return;
        _listShowHidden = on;
        _cfg.Set(ListShowHiddenKey, on);
        _cfg.Save();
        ReapplyActiveFilter();
    }

    private void SwitchTab(int tab)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        if (tab == 0) EnsureSkillTabLoaded(); else EnsureBuffTabLoaded();
        ReapplyActiveFilter();
    }

    // Re-apply the active kind's filter (keeps its search): re-sorts so ticked rows float to the top, rebinds every row
    // (_selVersion) and scrolls the list back to the top (_selScrollReset). Tab switch, the Hidden chip, and every open
    // (Plugin.Settings.Open.cs — the list must not reopen mid-scroll).
    private void ReapplyActiveFilter()
    {
        if (_activeTab == 0)      ApplySkillTabFilter(_stFilter);
        else if (_activeTab == 1) ApplyDebuffTabFilter(_dtFilter);
        else                      ApplyBuffTabFilter(_btFilter);
    }

    private void SetSelFilter(string s)
    {
        s ??= string.Empty;
        if (string.Equals(s, SelFilter, StringComparison.Ordinal)) return;
        if (_activeTab == 0)      ApplySkillTabFilter(s);
        else if (_activeTab == 1) ApplyDebuffTabFilter(s);
        else                      ApplyBuffTabFilter(s);
    }

    // The list's Count func. Loads BOTH tables on the first refresh the window is really SHOWN (not during the hidden
    // pre-build fill) — every kind chip, the header status and the footer count grouped rows, so all three kinds must be
    // loaded before any number shows ("…" until then). A failed load (tables not ready yet) retries on the next refresh
    // while it stays open. Each Ensure is a single bool check once loaded.
    // While hidden it reports 0 rows: the pre-build fill (WindowSpec.Prebuild) runs at world entry, and since the skill
    // table loads eagerly there, a fill that saw 632 rows bound all 14 pool slots in ONE apply: 14 names + bubbles and
    // 14 icon requests (an Imagine lookup + a LoadAssetAsync each, two log lines each), "apply:cooldownbar.settings
    // =85 ms" plus a 47 ms canvas rebuild in a single frame ([Hitch], 2026-11-13). The rows now fill on the first real
    // open, as they did before the eager load; the rest of the window (header, panels, chips, counts) stays pre-built.
    private int SelListCount()
    {
        if (_settings == null || !_settings.IsShown) return 0;
        EnsureSkillTabLoaded();
        EnsureBuffTabLoaded();
        TryNormalizeSelection();   // Plugin.Normalize.cs — once per session, the first time both are loaded
        return SelFiltCount;
    }

    private void SetSelOffset(int first)
    {
        if (_activeTab == 0)      _stOffset = first;
        else if (_activeTab == 1) _dtOffset = first;
        else                      _btOffset = first;
    }

    private bool ConsumeSelScrollReset()
    {
        if (!_selScrollReset) return false;
        _selScrollReset = false;
        return true;
    }

    // ── live text (each composed only when its inputs change) ─────────────────────────────────────────────────────
    private readonly FmtCache[] _kindCountFmt = { new(), new(), new() };

    // "picked items · 12" — every picked row of the three kinds ("…" until the tables are loaded).
    private readonly FmtCache _pickedHintFmt = new();
    private string ShowHint()
    {
        if (!TickCountsReady) return PendingText;
        return _pickedHintFmt.Get(_loc.T("cd.sec.alwaysHint"), _stTicked + _dtTicked + _btTicked);
    }

    private string KindTickedText(int tab)
    {
        EnsureTickCounts();
        int n = tab == 0 ? _stTicked : tab == 1 ? _dtTicked : _btTicked;
        return n < 0 ? PendingText : _kindCountFmt[tab].Get("{0}", n);   // "…" until that kind's table is loaded
    }

    private bool SelectShowsEmpty() => SelFiltCount == 0 && !string.IsNullOrWhiteSpace(SelFilter);

    // "No skills match “q”" — rebuilt only when the query, the kind or the language changes.
    private string? _emptyTpl, _emptyQ;
    private string _emptyText = string.Empty;

    private string SelectEmptyText()
    {
        var tpl = _loc.T(_activeTab == 0 ? "cd.empty.skills" : _activeTab == 1 ? "cd.empty.debuffs" : "cd.empty.buffs");
        var q = SelFilter;
        if (!string.Equals(tpl, _emptyTpl, StringComparison.Ordinal) || !string.Equals(q, _emptyQ, StringComparison.Ordinal))
        {
            _emptyTpl = tpl; _emptyQ = q;
            try { _emptyText = string.Format(CultureInfo.CurrentCulture, tpl, q.Trim()); }
            catch (FormatException) { _emptyText = tpl; }
        }
        return _emptyText;
    }
}
