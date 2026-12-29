using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The Item window, house style (approved 2026-12-25). A fixed-size 420 px GlassMenu child of Settings:
///   header: [40 px item icon] [bold name / muted "Buff · id 2110 · group of 3"]
///   SHOW ON: [Bar] [Floating] [Never] … [?]  (help: Bar / Floating = always shown there; Never = hidden even when
///            "Show all &lt;type&gt;" is on)
///            caution "Floating is full (50 / 50). Set another item to Bar first." while 50 Floating windows exist and
///            none is this row's — [Floating] is then RECESSED (2026-12-25; its two-line slot is always reserved)
///   WHEN NOT ACTIVE (2026-12-29; RECESSED while Show on = Never): [Hide] [Keep showing] … [?] + the muted note
///            "Skills: off cooldown. Buffs / debuffs: not on you." (Keep showing = the tile stays while inactive)
///   FLOATING (enabled only when Show on = Floating; else every chip RECESSED, rule 22):
///            Style [Tile] [Bar row] · Size [Default] [75%] … [200%] (Default = the Floating default size)
///            muted note "Width: drag the row's edge in the layout editor." (Bar row only — its line is always reserved)
///   footer: … [Remove from list] (neutral; recessed when the row isn't picked) [Done] (primary)
/// Chips are the Settings window's 24 px StateChips, so a choice never moves anything.
/// </summary>
public sealed partial class Plugin
{
    private const float ItemWindowW  = 420f;
    // Title bar 32 + padding 24 + header 42 + SHOW ON ≈64 + FLOATING ≈126 (caption, 2 rows of 28, the 18 px note) +
    // footer 28 + 3 gaps of 10 = 346.
    // (+10 since the last FLOATING slot is a 28 px row: "Show name" for a Tile, the width note for a Bar row.)
    // (+36 since the SHOW ON panel reserves the two-line "Floating is full" warning slot: 30 + its 6 px gap.)
    // (+110 since WHEN NOT ACTIVE, 2026-12-29: padding 16 + caption 18 + chips 24 + the 30 px two-line note + 2 gaps of 6
    // = 100, + its 10 px gap.)
    private const float ItemWindowH  = 506f;
    private const float ItemKeepW    = 128f;   // "Keep showing" bold 13 ≈ 88; fil "Ipakita pa rin" ≈ 92, ja "表示し続ける" ≈ 78
    private const float ItemWarnH    = 30f;    // two 12 px lines (th / fil / id run past one line in 376 px)
    private const float ItemChoiceW  = 96f;    // Bar / Floating / Never (fil "Lumulutang" ≈ 78 bold 13)
    private const float ItemLabelW   = 80f;    // "Style" / "Size" / "Show name"
    private const float ItemStyleW   = 96f;    // Tile / Bar row
    private const float ItemDefaultW = 60f;    // "Default" (fil "Default", th "ปกติ")
    private const float ItemNoteH    = 18f;
    private const float ItemNameW    = 64f;    // On / Off (the 64 px On/Off chip width)

    private IWindowControl RegisterItemWindow() => _services.Windows.Register(new WindowRegistration(
        new WindowSpec(
            Id:          "cooldownbar.item",
            Title:       _loc.T("cd.item.title"),
            DefaultRect: new WindowRect(930f, 260f, ItemWindowW, ItemWindowH),
            Category:    WindowCategory.Tools,
            Style:       WindowPanelStyle.GlassMenu)
        {
            TitleProvider = () => _loc.T("cd.item.title"),
            StartVisible = false, Closable = true, Draggable = true, FixedHeight = true,
            ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                 && (_services.ClientState.UiState & GameUIState.Loading) == 0,
        },
        BuildItemRoot(),
        OnClose: CloseItemWindow));

    private HudElement BuildItemRoot() => new ColumnElement(new HudElement[]
    {
        ItemHeader(),
        SectionPanel(() => _loc.T("cd.item.secShowOn"), () => string.Empty, new HudElement[]
        {
            new RowElement(new HudElement[]
            {
                ItemShowOnChip("cd.where.bar", ShowOn.Bar),
                ItemShowOnChip("cd.where.floating", ShowOn.Floating, () => !ItemFloatingFull),
                ItemShowOnChip("cd.where.never", ShowOn.Never),
                new SpacerElement(0f),   // flexible: the "?" lands on the panel's right edge
                HelpDot("cd.item.secShowOn", "cd.help.showOn", "cd.item.title"),
            }, Gap: 4f),
            // "Floating is full (50 / 50) …" in the theme's caution colour, only while Floating is full for this row. Its
            // two-line slot is ALWAYS reserved (empty otherwise), so the warning appearing never moves anything.
            new TextElement(ItemFullText, Color: () => CautionOnPanel(), FontSize: 12) { MaxLines = 2, Height = ItemWarnH },
        }),
        // WHEN NOT ACTIVE (approved 2026-12-29): [Hide] [Keep showing] … [?], then the muted two-line note slot (always
        // reserved, so a long translation never moves the panels below). Every chip recessed while Show on = Never.
        SectionPanel(() => _loc.T("cd.item.secKeep"), () => string.Empty, new HudElement[]
        {
            new RowElement(new HudElement[]
            {
                ItemKeepChip("cd.item.hide", false, ItemChoiceW),
                ItemKeepChip("cd.item.keep", true, ItemKeepW),
                new SpacerElement(0f),   // flexible: the "?" lands on the panel's right edge
                HelpDot("cd.item.secKeep", "cd.help.keep", "cd.item.title"),
            }, Gap: 4f),
            new TextElement(() => _loc.T("cd.item.keepNote"), Color: () => MutedText(), FontSize: 12)
                { MaxLines = 2, Height = ItemWarnH },
        }),
        SectionPanel(() => _loc.T("cd.item.secFloating"), () => string.Empty, new HudElement[]
        {
            SettingRow(ItemLabel("cd.item.style"),
                StateChip(() => _loc.T("cd.item.tile"), () => _loc.T("cd.item.tile"),
                    () => ItemPicked && ItemNow.Style == FloatStyle.Tile, () => SetItemStyle(FloatStyle.Tile), ItemStyleW, () => ItemFloating),
                StateChip(() => _loc.T("cd.item.barRow"), () => _loc.T("cd.item.barRow"),
                    () => ItemPicked && ItemNow.Style == FloatStyle.BarRow, () => SetItemStyle(FloatStyle.BarRow), ItemStyleW, () => ItemFloating)),
            SettingRow(ItemLabel("cd.size"), ItemSizeChips()),
            // One 28 px slot: a Tile's "Show name" [Default] [On] [Off] (Default = the DISPLAY switch), or — Bar row, which
            // shows the name anyway — the muted width note.
            new ConditionalElement(() => ItemPicked && ItemNow.Style == FloatStyle.BarRow,
                SettingRow(new TextElement(() => ItemFloating ? _loc.T("cd.item.widthNote") : string.Empty,
                    Color: () => MutedText(), NoWrap: true, FontSize: 12) { RichEmoji = true, Ellipsize = true, Height = ItemNoteH }),
                SettingRow(ItemLabel("cd.item.showName"), ItemNameChip("cd.size.default", TileNames.Default, ItemDefaultW),
                    ItemNameChip("cd.chip.on", TileNames.On, ItemNameW), ItemNameChip("cd.chip.off", TileNames.Off, ItemNameW))),
        }),
        new RowElement(new HudElement[]
        {
            new SpacerElement(0f),   // flexible: the pills sit at the right edge
            PillButton(() => _loc.T("cd.item.remove"), NeutralFill, NeutralText, RemoveItem, 120f, () => ItemPicked),
            PrimaryButton(() => _loc.T("cd.item.done"), CloseItemWindow, 72f),
        }, Gap: 8f),
    }, Gap: SettingsGap);

    // [40 px icon on a Tile box] [bold name / muted sub line], one line each (ellipsized) so the header never changes height.
    private HudElement ItemHeader() => new RowElement(new HudElement[]
    {
        new CellElement(new BubbleElement(new RowElement(new HudElement[]
            {
                new GameTextureElement(ItemIcon, 36, 36, () => _itemUv) { CornerRadius = 5 },
            }, Gap: 0.01f, Justify: RowJustify.Center))
        {
            FillColorFn = () => Fade(TileColor()), CornerRadius = MathF.Round(ToolIconSize * 0.22f), PaddingX = 2f, PaddingY = 2f,
        }, Width: ToolIconSize),
        new CellElement(new ColumnElement(new HudElement[]
        {
            new TextElement(() => _itemName, Color: () => TextColor(), Emphasis: true, NoWrap: true) { Ellipsize = true },
            new TextElement(ItemSub, Color: () => MutedText(), NoWrap: true) { Ellipsize = true },
        }, Gap: 2f), Weight: 1f),
    }, Gap: 10f);

    private HudElement ItemLabel(string key)
        => new CellElement(new TextElement(() => _loc.T(key), Color: () => TextColor(), NoWrap: true) { Ellipsize = true },
            Width: ItemLabelW);

    // `enabled` (Floating only): false = the RECESSED pill (rule 22) while Floating is full for this row.
    private HudElement ItemShowOnChip(string key, ShowOn on, Func<bool>? enabled = null)
    {
        Func<string> label = () => _loc.T(key);
        return StateChip(label, label, () => ItemIs(on), () => SetItemShowOn(on), ItemChoiceW, enabled);
    }

    private HudElement ItemKeepChip(string key, bool keep, float width)
    {
        Func<string> label = () => _loc.T(key);
        return StateChip(label, label, () => ItemPicked && ItemNow.Keep == keep, () => SetItemKeep(keep), width,
            () => ItemKeepEnabled);
    }

    // Caution text straight on the panel (the "Floating is full" warning): readable on the Light theme too.
    private ColorRgba CautionOnPanel() => EnsureContrast(Menu.Caution, PanelColor(), PillMinContrast);

    // A Floating Tile's own name caption: Default (the DISPLAY "Show names on tiles") / On / Off. Enabled for a Floating Tile.
    private HudElement ItemNameChip(string key, TileNames n, float width)
    {
        Func<string> label = () => _loc.T(key);
        return StateChip(label, label, () => ItemPicked && ItemNow.Names == n, () => SetItemNames(n), width,
            () => ItemFloating && ItemNow.Style == FloatStyle.Tile);
    }

    // [Default] [75%] … [200%] — Default = follow the Floating default size (DISPLAY).
    private HudElement ItemSizeChips()
    {
        var chips = new HudElement[PlacedSizes.Length + 1];
        Func<string> dflt = () => _loc.T("cd.size.default");
        chips[0] = StateChip(dflt, dflt, () => ItemPicked && ItemNow.Size == 0, () => SetItemSize(0), ItemDefaultW, () => ItemFloating);
        for (int i = 0; i < PlacedSizes.Length; i++)
        {
            int pct = PlacedSizes[i]; string label = SizeLabels[i];
            chips[i + 1] = StateChip(() => label, () => label, () => ItemPicked && ItemNow.Size == pct, () => SetItemSize(pct),
                SizeChipW, () => ItemFloating);
        }
        return new RowElement(chips, Gap: 4f);
    }
}
