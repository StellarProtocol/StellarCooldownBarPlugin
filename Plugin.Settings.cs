using System;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// Settings window, house style (approved 2026-12-25, <c>_scratch\prototypes\cooldownbar-showall-floating-APPROVED.md</c>).
/// A fixed-size 420 px GlassMenu window, opened by F8 / the bar's gear / the launcher tile, top to bottom:
///   ToolHeader: [40 px accent tile, white hourglass] [bold "Cooldown Bar" / muted "Profile: Default · Bar: all buffs + 4 picked · Floating: 2"]
///   PROFILE (per character): picker + New / Rename / Delete (Plugin.Settings.Profile.cs)
///   SHOW AUTOMATICALLY (on the Bar): Show all skill cooldowns / buffs / debuffs, each with an indented Show hidden items
///   DISPLAY: Bar background · Hide when empty · Floating default size · Show names on tiles
///   ALWAYS SHOW (picked items · N): kind tabs · search + ✕ · list (or "No … match")
/// SHOW AUTOMATICALLY: Plugin.Settings.Auto.cs; ALWAYS SHOW: Plugin.Settings.Show.cs; rows: Plugin.Settings.Rows.cs; where
/// chip + gear: Plugin.Settings.Where.cs; row flash: Plugin.Settings.Feedback.cs; "?" popover: Plugin.Settings.Help.cs;
/// tables + filter: Plugin.Settings.Tables.cs; the Item window: Plugin.Item*.cs; open / close: Plugin.Settings.Open.cs.
/// Tables load lazily the first time the window is SHOWN (game tables may not be ready at plugin init). Every change edits
/// the active profile and is saved at once; the bar reflects it on its next 10 Hz rebuild.
/// </summary>
public sealed partial class Plugin
{
    // Window: 420 wide, FIXED height (WindowSpec.FixedHeight), so nothing it shows — search results, the empty note,
    // feedback — can grow or shrink it (house rule 14). Height = title bar 32 + body padding 2×12 + header ≈42 + PROFILE ≈68 (padding 16 + caption 18 + one 28 px row + gap) + SHOW
    // AUTOMATICALLY ≈238 (padding 16 + caption ≈18 + 6 rows of 28 + 6 gaps of 6) + DISPLAY ≈136 (padding 16 + caption + 3
    // rows of 28 + 3 gaps) + ALWAYS SHOW without its list ≈104 (padding 16 + caption 18 + kind chips 24 + search 28 + 3
    // gaps) + 4 gaps of 10 = 684 + the list. 878 → the list gets ≈194 (7 rows); "New" adds the 34 px "Start from" row, which the list gives up. The list viewport is FLEXIBLE
    // (ConditionalElement Fill): it takes the column's spare height (TargetLens Select-window recipe).
    private const float SettingsWindowW = 420f;
    private const float SettingsWindowH = 912f;   // +34: DISPLAY "Show names on tiles" (2026-12-25)
    private const float SettingsGap     = 10f;   // between header / panels (the prototype's 10)
    private const float PanelGap        = 6f;    // inside a panel
    // Body 396 (420 − 2×12) − panel padding 2×10 = 376 inside a panel.
    private const float PanelInnerW     = SettingsWindowW - 24f - 20f;
    private const float SettingsRowH    = 28f;
    private const float BgLabelW        = 110f;  // the prototype's fixed label column ("Background", th "พื้นหลัง")
    private const float BgValueW        = 40f;   // bold "100%"
    private const float SizeChipW       = 40f;   // "125%" bold 13 ≈ 36

    private IWindowControl BuildAndRegisterSettings()
        => _services.Windows.Register(new WindowRegistration(
            new WindowSpec(
                Id:          "cooldownbar.settings",
                Title:       _loc.T("cd.window.title"),
                DefaultRect: new WindowRect(900f, 120f, SettingsWindowW, SettingsWindowH),
                Category:    WindowCategory.Tools,
                Style:       WindowPanelStyle.GlassMenu)
            {
                TitleProvider = () => _loc.T("cd.window.title"),   // live-localized; Title stays the fallback
                StartVisible = false, Closable = true, Draggable = true,
                FixedHeight  = true,   // the height is DefaultRect.Height, never the content's (sizing note above)
                // Gameplay tool: draw only while in-world, and hide during loading screens.
                ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                     && (_services.ClientState.UiState & GameUIState.Loading) == 0,
                // Framework pre-build (fw 2.30.0): the 14-row pool is built at the title screen and filled off-screen
                // once in the world, so the first open is a re-show. The value lambdas only read plugin fields (+ _loc);
                // the table loads AND the list rows wait for a real show (SelListCount reports 0 while hidden), so the
                // fill never runs the reflection walks or binds 14 rows + icon loads in one frame.
                Prebuild = true,
            },
            BuildSettingsRoot(),
            OnClose: CloseSettings));

    // The whole content sits in the modal confirm host (profile Delete): its scrim covers the window body.
    private HudElement BuildSettingsRoot() => new ConfirmHostElement(new ColumnElement(new HudElement[]
    {
        ToolHeader("hourglass-24.png", () => _loc.T("cd.settings.title"), SettingsStatus),
        BuildProfileSection(),   // Plugin.Settings.Profile.cs
        BuildAutoSection(),      // Plugin.Settings.Auto.cs
        BuildDisplaySection(),
        BuildShowSection(),      // Plugin.Settings.Show.cs
    }, Gap: SettingsGap), _confirm);

    // Opening / closing / the per-tick UI work: Plugin.Settings.Open.cs.

    // ── header status ─────────────────────────────────────────────────────────────────────────────────────────────
    // "Profile: Raid · Bar: all buffs + 4 picked · Floating: 2": the types with Show all on (one phrase per combination, so each locale
    // words it naturally), the picked rows that show on the Bar (incl. Floating ones over the cap), and the Floating
    // windows. Counts are grouped rows (Plugin.Settings.Rows.cs EnsureTickCounts) — "…" until the tables are loaded.
    // Every part is a cached format compared by reference: nothing is composed per refresh.
    private readonly FmtCache _barPickedFmt = new();
    private readonly StrFmtCache _barAutoFmt = new(), _statusFmt = new(), _statusProfFmt = new();
    private readonly FmtCache _floatCountFmt = new();

    private string SettingsStatus()
    {
        if (!TickCountsReady) return PendingText;   // Plugin.Settings.Rows.cs — grouped counts only, never raw ids
        int mask = (_prof.ShowAll[0] ? 1 : 0) | (_prof.ShowAll[1] ? 2 : 0) | (_prof.ShowAll[2] ? 4 : 0);
        string bar = mask == 0
            ? _barPickedFmt.Get(_loc.T("cd.st.picked"), _barPicked)
            : _barPicked == 0 ? _loc.T(AutoKeys[mask])
            : _barAutoFmt.Get(_loc.T("cd.st.autoPicked"), _loc.T(AutoKeys[mask]), _barPickedFmt.Get("{0}", _barPicked));
        var line = _statusFmt.Get(_loc.T("cd.st.line"), bar, _floatCountFmt.Get("{0}", _placedCount));
        return _statusProfFmt.Get(_loc.T("cd.st.profile"), ProfileDisplayName(_profId), line);
    }

    // Show-all phrase per type mask (1 = skills, 2 = debuffs, 4 = buffs).
    private static readonly string[] AutoKeys =
        { "", "cd.st.all.1", "cd.st.all.2", "cd.st.all.3", "cd.st.all.4", "cd.st.all.5", "cd.st.all.6", "cd.st.all.7" };

    // ── DISPLAY panel ─────────────────────────────────────────────────────────────────────────────────────────────
    // Bar background · Hide when empty · Floating default size · Show names on tiles. (The 2.4 "Show as Bar / Placed" pills and the global
    // "Hidden effects" chip are gone: Show on is per item, Show hidden per type.)
    private HudElement BuildDisplaySection() => SectionPanel(() => _loc.T("cd.sec.display"), () => _loc.T("cd.sec.displayHint"),
        new HudElement[]
        {
            BackgroundRow(),
            SettingRow(
                new CellElement(new TextElement(() => _loc.T("cd.hideEmpty"), Color: () => TextColor(), NoWrap: true)
                    { Ellipsize = true }, Weight: 1f),
                OnOffChip(() => _hideEmpty, SetHideEmpty),
                HelpDot("cd.hideEmpty", "cd.help.hideEmpty", "cd.sec.display")),
            FloatSizeRow(),
            SettingRow(
                new CellElement(new TextElement(() => _loc.T("cd.tileNames"), Color: () => TextColor(), NoWrap: true)
                    { Ellipsize = true }, Weight: 1f),
                OnOffChip(() => _prof.ShowTileNames, SetTileNames),
                HelpDot("cd.tileNames", "cd.help.tileNames", "cd.sec.display")),
        });

    private HudElement BackgroundRow() => SettingRow(
        new CellElement(new TextElement(() => _loc.T("cd.bg"), Color: () => TextColor(), NoWrap: true)
            { Ellipsize = true }, Width: BgLabelW),
        new CellElement(RoundSlider(() => _bgOpacity, SetBgOpacity, 0f, 1f), Weight: 1f),
        new CellElement(new TextElement(BgPercent, Color: () => TextColor(), Align: TextAlign.Right, NoWrap: true,
            FontSize: 13) { Bold = true }, Width: BgValueW),
        HelpDot("cd.bg", "cd.help.bg", "cd.sec.display"));

    // "Floating default size" + five chips: the size every Floating item follows unless it has its own.
    private HudElement FloatSizeRow()
    {
        var chips = new HudElement[PlacedSizes.Length];
        for (int i = 0; i < PlacedSizes.Length; i++)
        {
            int pct = PlacedSizes[i]; string label = SizeLabels[i];
            chips[i] = StateChip(() => label, () => label, () => _prof.FloatSize == pct, () => SetFloatSize(pct), SizeChipW);
        }
        return SettingRow(
            new CellElement(new TextElement(() => _loc.T("cd.floatSize"), Color: () => TextColor(), NoWrap: true)
                { Ellipsize = true }, Weight: 1f),
            new RowElement(chips, Gap: 4f));
    }

    private static readonly string[] SizeLabels = { "75%", "100%", "125%", "150%", "200%" };

    private static string SizeLabel(int pct)
    {
        int i = Array.IndexOf(PlacedSizes, pct);
        return i >= 0 ? SizeLabels[i] : string.Empty;
    }

    // A 28 px row: a fixed strut pins the height, the real content sits in one weighted cell. The strut lives in its OWN
    // fixed cell beside the content (a zero-width SpacerElement inside a RowElement is stretchy and would steal width
    // from the label — WindowBuilder-Patterns, 2026-11-07); outer Gap 0.01 = no gap (Gap 0 would be the DEFAULT gap).
    private static HudElement SettingRow(params HudElement[] inner) => new RowElement(new HudElement[]
    {
        new CellElement(new SpacerElement(0f, SettingsRowH), Width: 0.01f),
        new CellElement(new RowElement(inner, Gap: 6f), Weight: 1f),
    }, Gap: 0.01f);

    // "80%", rebuilt only when the shown whole percent changes (the slider polls every refresh).
    private int _bgPctShown = -1;
    private string _bgPctText = string.Empty;

    private string BgPercent()
    {
        int p = (int)MathF.Round(_bgOpacity * 100f);
        if (p != _bgPctShown) { _bgPctShown = p; _bgPctText = p.ToString(CultureInfo.InvariantCulture) + "%"; }
        return _bgPctText;
    }
}
