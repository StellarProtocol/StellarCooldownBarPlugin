using System;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The ALWAYS SHOW panel (approved 2026-12-25; TargetLens Select-window recipe):
///   caption "ALWAYS SHOW" … muted "picked items · N" (picked rows of all three types)
///   [Skills n] [Debuffs n] [Buffs n] — kind tabs, on = bold in the bar's own kind colour on its 22 % wash
///   [search …] [✕]
///   ONE scroll-windowed list serving the active kind (Plugin.Settings.Rows.cs), or "No skills match “q”". The list
///   ALWAYS includes hidden items (tagged "hidden"), whatever the Show hidden switches say.
/// Switching kind keeps each kind's own search, re-sorts (picked to the top) and resets the scroll.
/// </summary>
public sealed partial class Plugin
{
    // Kind chips "Debuffs 11": a right-aligned label box (longest: en / fil "Debuffs" ≈ 52 bold 13) + a left-aligned
    // count box (3 digits), so the seam stays put while the count changes and the chip never resizes.
    // 3 × 107 + 2 × 4 = 329 ≤ 376 (house rule 10).
    private const float KindChipLabelW = 56f;
    private const float KindChipCountW = 30f;
    private const float KindChipW      = KindChipLabelW + 5f + KindChipCountW + 16f;   // 107
    private const float SearchW        = PanelInnerW - IconButtonSize - PanelGap;
    private static readonly float ListBaseH = ListHeight(6);   // 166 — flexible: takes the window's spare height

    private int  _activeTab;        // 0 = Skills, 1 = Debuffs, 2 = Buffs
    private bool _selScrollReset;

    private HudElement BuildShowSection()
    {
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
            }, Gap: PanelGap),
            new ConditionalElement(SelectShowsEmpty, empty, list, Fill: true),
        });
    }

    // One kind chip "Skills 2": on = the kind's colour (cyan / red / green — the bar's tile colours) bold on its 22 %
    // wash, off = muted on the Tile; the ticked count is regular weight in both. Two complete chips in one fixed cell,
    // swapped by a Conditional (bold can't toggle live), sharing one hover flag — switching never moves anything.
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
        HudElement Inner(bool on) => new RowElement(new HudElement[]
        {
            new CellElement(on
                ? DropBold(new TextElement(Label, Color: () => OnText(), Align: TextAlign.Right, NoWrap: true,
                    FontSize: 13) { Bold = true, Ellipsize = true })
                : new TextElement(Label, Color: () => MutedText(), Align: TextAlign.Right, NoWrap: true) { Ellipsize = true },
                Width: KindChipLabelW),
            new CellElement(new TextElement(Count, Color: () => on ? Mix(OnText(), OnFill(), 0.2f) : MutedText(),
                NoWrap: true), Width: KindChipCountW),
        }, Gap: 5f, Justify: RowJustify.Center);
        return new CellElement(new ConditionalElement(() => _activeTab == tab,
            ChipShell(Inner(true), OnFill, hover, Pick, KindChipW),
            ChipShell(Inner(false), TileColor, hover, Pick, KindChipW)), Width: KindChipW);
    }

    private void SwitchTab(int tab)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        // Re-apply this kind's filter (keeps its search): re-sorts so ticked rows float to the top, resets the scroll.
        if (tab == 0) { EnsureSkillTabLoaded(); ApplySkillTabFilter(_stFilter); }
        else
        {
            EnsureBuffTabLoaded();
            if (tab == 1) ApplyDebuffTabFilter(_dtFilter);
            else          ApplyBuffTabFilter(_btFilter);
        }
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
