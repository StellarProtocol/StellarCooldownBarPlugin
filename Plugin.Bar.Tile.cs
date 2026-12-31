using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// The tile T1 ("soft card"), built from plain toolkit elements (replaces the framework CooldownTileElement). At 100 %:
//   Bubble r6, padding 3, fill = kind colour @16 % over Panel, then @90 % alpha; 1 px ring = kind colour @55 %
//   (OutlineColorFn, overlaid: never measured) → Bare Selectable (click = the tile tooltip) → Column, gap 2:
//     • icon: GameTexture 40×40, CornerRadius 5 (stencil-masked) — or, icon-less, the 2-letter fallback centred in a
//       40×40 Tile-coloured rounded box;
//     • fill bar: BarElement 40×4 (smooth, per frame, unquantised — TrackedTile.FillAt);
//     • footer, 16 px, in a FIXED 44 px cell: bold seconds in the kind colour, and only while there is a count to show, a
//       gold chip (14 tall, round, gold @25 %, bold gold "1".."99" / "99+"). With a chip the seconds sit in a fixed
//       right-aligned box beside it (normal size and style, never shrunk) and the chip is pinned 2 px inside the cell's
//       right edge, so "∞" + "14" sits left of centre instead of pushing the chip out (TileFooterFit.cs); without, the
//       seconds centre in the whole 44 px.
// Sizes (Placed mode, 75–200 %): the toolkit can't scale a window, so every number above is multiplied by the size and
// rounded to whole px in a TileGeom, and each size is BUILT separately (icon, bar, fonts, chip, padding re-laid out —
// never stretched). The bar always uses TileGeom 100 % with the shadow.
// Shadow (bar only, user 2026-11-13): the seconds get the readability outline, with or without a chip. A Shadow text is
// the toolkit's LEGACY path — fixed 14 px synthetic bold, FontSize ignored (Plugin.Bar.cs caption note) — so it can't
// scale; Placed tiles keep the TMP bold at the scaled size instead (they sit on their own card, there is no Background
// setting for them).
// Every size is pinned (struts / fixed widths / Text.Height), so a ticking label, a chip appearing or a load-late icon
// never resizes the tile or moves a neighbour. Bar geometry numbers: Plugin.Seen.cs.
//
// Redraw cost (Plugin-Performance-Rules §5): the BarElement carries the framework's own nested "live" canvas
// (WindowBuilder.Preview.cs BuildBar → AddLiveCanvas), so the per-frame fill re-batches only that bar. The other parts
// have no live canvas of their own (the toolkit gives one only to Bar / MeterRow / CooldownTile), so a seconds text
// change re-batches the whole window's canvas. Text is written only when the cached string changes (TextBinding diffs;
// SecondsLabel re-formats only on a CdTimeFormat.Key change): ≤ 10 Hz while a tile is under 10 s, 1 Hz under 100 s.
// Colours are re-polled per refresh but the Graphic setters skip equal values.
public sealed partial class Plugin
{
    private const float CardWashAlpha  = 0.16f;
    private const float CardAlpha      = 0.90f;
    private const float CardRingAlpha  = 0.55f;
    private const float ChipWashAlpha  = 0.25f;

    // Whole-px tile geometry at one size. W = 2·Pad + InnerW (the footer cell pins the card width).
    private sealed class TileGeom
    {
        public readonly float Pad, InnerW, W, Icon, BarH, FooterH, ColGap, ChipH, Radius, NameGap, NameH;
        public readonly int IconPx, IconRadius, SecsFont, AbbrevFont, NameFont;
        public readonly bool Shadow;
        public readonly TileFooterFit Chip;   // the seconds + chip arm (TileFooterFit.cs)

        public TileGeom(float s, bool shadow)
        {
            Shadow = shadow;
            Pad = Px(3f * s); InnerW = Px(44f * s); W = 2f * Pad + InnerW;
            IconPx = (int)Px(40f * s); Icon = IconPx; IconRadius = (int)Px(5f * s);
            BarH = MathF.Max(2f, Px(4f * s)); FooterH = Px(16f * s); ColGap = MathF.Max(1f, Px(2f * s));
            ChipH = Px(14f * s); Radius = Px(6f * s);
            SecsFont = (int)Px(12f * s); AbbrevFont = (int)Px(14f * s);
            NameGap = MathF.Max(1f, Px(2f * s)); NameH = Px(13f * s); NameFont = (int)Px(10f * s);
            Chip = new TileFooterFit(s, InnerW, ChipH);
        }

        private static float Px(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);
    }

    // The bar's tile (100 %, shadowed seconds). Its outer size is TileW × TileH (Plugin.Seen.cs).
    private static readonly TileGeom BarGeom = new(1f, shadow: true);

    // `slot` = the _tiles index this tile shows (re-read every refresh). `fade` (Floating edit-mode samples): an alpha
    // multiplier on every fill / ring / text colour and the icon; null = solid (the bar: one null check per colour poll).
    // An inactive kept item is NOT faded (owner 2026-12-29): empty bar + "Ready" / "-", a buff / debuff dims its icon only.
    // `showName` ("Show names on tiles", owner 2026-12-25): a one-line caption UNDER the card — the resolved name, centred,
    // the card's width, cut with "…", NameH tall at every size. Its slot exists only while the switch is on (a setting
    // change, never per frame), so the tile height is fixed either way and nothing jumps between frames.
    private HudElement BuildTile(Func<int> slot, TileGeom g, Func<float>? fade, Func<bool> showName) => new ColumnElement(new HudElement[]
    {
        BuildTileCard(slot, g, fade),
        new ConditionalElement(P(showName), TileCaption(slot, g, fade)),
    }, Gap: g.NameGap);

    // White bold TMP (the sized path, exact "…" cut) over a dark copy 1 px down-right = the readable edge at any size (the
    // Shadow text path is the legacy one and ignores FontSize; the bar's outlined label never ellipsizes). Both texts are
    // the same width, so they cut at the same character.
    private static readonly ColorRgba CaptionShade = new(0f, 0f, 0f, 0.85f);

    private HudElement TileCaption(Func<int> slot, TileGeom g, Func<float>? fade)
    {
        HudElement Text(Func<ColorRgba?> color) => new TextElement(P(() => TileCaptionText(slot())), color, Width: g.W,
            Align: TextAlign.Center, NoWrap: true, FontSize: g.NameFont) { Bold = true, Ellipsize = true, Height = g.NameH };
        return new LayerStackElement(Text(P<ColorRgba?>(() => Faded(CaptionShade, fade))),
            new StackLayer(Text(P<ColorRgba?>(() => Faded(White, fade))))
            {
                Rect = new LayerRect { Left = -1f, Right = 1f, Top = -1f, Bottom = 1f },
            });
    }

    private HudElement BuildTileCard(Func<int> slot, TileGeom g, Func<float>? fade) => new BubbleElement(new SelectableElement(
        new ColumnElement(new HudElement[]
        {
            TileIconArea(slot, g, fade),
            new RowElement(new HudElement[]
            {
                new BarElement(P(() => TileFill(slot())), CooldownCol)
                {
                    Width = g.Icon, Height = g.BarH,
                    FillColorFn = P<ColorRgba?>(() => Faded(KindColor(slot()), fade)),
                },
            }, Gap: 0.01f, Justify: RowJustify.Center),
            new CellElement(TileFooter(slot, g, fade), Width: g.InnerW),
        }, Gap: g.ColGap),
        OnClick: () => OnTileClick(slot())) { Bare = true })
    {
        // The HUD is not a GlassMenu window: no window-opacity Fade (the panel's own opacity is the Background slider).
        FillColorFn    = P<ColorRgba?>(() => Faded(Over(KindColor(slot()) with { A = CardWashAlpha }, PanelColor()) with { A = CardAlpha }, fade)),
        OutlineColorFn = P<ColorRgba?>(() => Faded(KindColor(slot()) with { A = CardRingAlpha }, fade)),
        CornerRadius = g.Radius, PaddingX = g.Pad, PaddingY = g.Pad, MaxWidth = g.W,
    };

    private static ColorRgba Faded(ColorRgba c, Func<float>? fade) => fade == null ? c : c with { A = c.A * fade() };

    // The icon, or (icon-less: no texture after the resolver's whole fallback chain) the 2-letter badge in a Tile box.
    // TileIcon(i) is the cached resolver (Plugin.Bar.Cache.cs) and keeps retrying a miss, so a late-loading icon swaps
    // in on its own. Both arms are exactly Icon × Icon inside a centring Row (a bare picture in a Column is stretched).
    // The icon fades with the rest through GameTextureElement.Opacity (fw ≥ 2.44; poll-diffed, written only on change) —
    // until 2026-12-29 a Unity-side RawImage scan did it for the layout-editor samples only (Plugin.Placed.Fade.cs, gone).
    // An inactive kept buff / debuff dims the icon ALONE (KeptIconFade, Plugin.Kept.cs); the card stays bright.
    private HudElement TileIconArea(Func<int> slot, TileGeom g, Func<float>? fade) => new RowElement(new HudElement[]
    {
        new ConditionalElement(P(() => TileIcon(slot()) != null),
            new GameTextureElement(P(() => TileIcon(slot())), g.IconPx, g.IconPx, P(() => _uv[slot()]))
                { CornerRadius = g.IconRadius, Fill = true, Opacity = () => (fade == null ? 1f : fade()) * KeptIconFade(slot()) },
            new BubbleElement(new RowElement(new HudElement[]
                {
                    new SpacerElement(0f, g.Icon),
                    new TextElement(P(() => TileAbbrev(slot())), P<ColorRgba?>(() => Faded(KindColor(slot()), fade)),
                        Width: g.Icon, Align: TextAlign.Center, NoWrap: true, FontSize: g.AbbrevFont) { Bold = true },
                }, Gap: 0.01f, Justify: RowJustify.Center))
            {
                FillColorFn = P<ColorRgba?>(() => Faded(TileColor(), fade)),
                CornerRadius = g.IconRadius, PaddingX = 0f, PaddingY = 0f, MaxWidth = g.Icon,
            }),
    }, Gap: 0.01f, Justify: RowJustify.Center);

    // Footer: seconds alone (centred in InnerW) or seconds + gold chip (centred together). Two complete arms, both inside
    // the caller's fixed InnerW cell, so switching never changes the card's width. In the chip arm every width is fixed
    // (seconds box + gap + chip = InnerW − 2·Margin), so the pair sits Margin (≥ 2 px) inside each edge whatever the
    // labels are. The seconds keep the normal font + shadow (user 2026-11-13) and are right-aligned, so a label wider than
    // the box grows LEFT, never into the chip; "∞" fits the box whole and just sits left of centre.
    private HudElement TileFooter(Func<int> slot, TileGeom g, Func<float>? fade) => new ConditionalElement(
        P(() => TileChipCount(slot()) > 0),
        new RowElement(new HudElement[]
        {
            SecondsText(slot, g, fade, g.Chip.SecsW, TextAlign.Right),
            TileChip(slot, g, fade),
        }, Gap: g.Chip.Gap, Justify: RowJustify.Center),
        SecondsText(slot, g, fade, g.InnerW, TextAlign.Center));

    private HudElement SecondsText(Func<int> slot, TileGeom g, Func<float>? fade, float width, TextAlign align)
        => new TextElement(P(() => SecondsLabel(slot())), P<ColorRgba?>(() => Faded(KindColor(slot()), fade)),
            Width: width, Align: align, NoWrap: true, FontSize: g.SecsFont, Shadow: g.Shadow) { Bold = true, Height = g.FooterH };

    // Gold chip, ChipH tall, round (house: radius = side/2 − 1), ONE fixed width for every count (TileFooterFit): "1".."99"
    // at ChipFont2, "99+" at the smaller ChipFont3, both in the same label box (CenterGlyphs: TMP centres the drawn
    // digits). Explicit MaxWidth: a MaxWidth-0 bubble in a Conditional latches its first width (WindowBuilder-Patterns.md).
    private HudElement TileChip(Func<int> slot, TileGeom g, Func<float>? fade)
    {
        var f = g.Chip;
        HudElement Label(int font) => new TextElement(P(() => ChipLabel(slot())), P<ColorRgba?>(() => Faded(ChargeCol, fade)),
            Width: f.ChipLabelW, Align: TextAlign.Center, NoWrap: true, FontSize: font)
            { Bold = true, CenterGlyphs = true, Height = g.ChipH };
        return new BubbleElement(new RowElement(new HudElement[]
            {
                new SpacerElement(0f, g.ChipH),
                new ConditionalElement(P(() => TileChipCount(slot()) >= 100), Label(f.ChipFont3), Label(f.ChipFont2)),
            }, Gap: 0.01f, Justify: RowJustify.Center))
        {
            FillColorFn = P<ColorRgba?>(() => Faded(ChargeCol with { A = ChipWashAlpha }, fade)),
            CornerRadius = RoundRadius(g.ChipH), PaddingX = f.ChipPad, PaddingY = 0f, MaxWidth = f.ChipW,
        };
    }

    // The number in the gold chip, 0 = no chip. Skill cooldowns: the Imagine's pending charges (TrackedTile.ChargeCount
    // is set only for multi-charge skills), shown from 1. Buffs / debuffs: the stack count, shown from 2 — every
    // effect has a layer count of at least 1, so "1" on every buff would be noise (the old tile also hid a lone stack).
    // A kept (inactive) placeholder has no count: a ready Imagine's charges aren't read off cooldown (Plugin.Kept.cs).
    private int TileChipCount(int idx)
    {
        if (!SlotValid(idx)) return 0;
        var t = _tiles[idx];
        if (t.Kept) return 0;
        int n = t.ChargeCount;
        return t.Kind == TileKind.Cooldown ? (n > 0 ? n : 0) : (n > 1 ? n : 0);
    }
}
