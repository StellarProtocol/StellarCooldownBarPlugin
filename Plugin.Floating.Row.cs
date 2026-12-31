using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// Floating style "Bar row" (approved 2026-12-25, option A "icon inside the bar"; look = TargetLens "Target Effects" row,
// Plugin.BuffListWindow.cs / Plugin.Crest.cs on its origin/main). One Borderless window per effect (like a Tile), moved
// independently in the layout editor; hidden while the effect is inactive (unless "Keep showing": an empty bar, a skill
// reads "Ready", a buff / debuff "-" with a dimmed icon — Plugin.Kept.cs); a faded sample in the layout editor.
//   LayerStack (fw ≥ 2.34 for the rounded gradient bar):
//     base    = the time bar (Modern BarElement, rounded, vertical gradient + gloss on a dark track; fill = the REMAINING
//               fraction — a skill drains its remaining cooldown too); its own label = the name, bold + outlined,
//               inside-left after the icon (LabelInset), stacks as a prefix "3x Name"
//     layer 1 = a transparent bar carrying only the time label, inside-right (LabelInset is symmetric, so the name's
//               icon-wide inset can't also serve the time)
//     layer 2 = the icon INSIDE the bar: game texture, rounded, a light 1.5 px ring (TargetLens CrestIcon)
//   Fill colour: debuff red, buff green, skill cooldown blue (TargetLens gradients; fixed at build — the window's kind
//   never changes).
// Width: resizable by dragging the window edge in the layout editor (the framework stores it like the position); the
// height is LOCKED to the row (min = max height via IWindowSizeLimits, re-set when the size changes), so the grip only
// changes the width. Min width keeps icon + time visible. The size chips scale height / icon / font only — each size is
// a separately built variant (RowGeom), like the Tile.
// Hover shows the existing tooltip (Plugin.Tooltip.cs), click toggles it — never in the layout editor (a press = drag).
public sealed partial class Plugin
{
    private const float RowDefaultW = 240f;   // window width at first placement (any size)
    private const float RowMaxW     = 900f;

    private sealed class RowGeom
    {
        public readonly float BarH, Pad, Radius, NameInset, TimeInset, MinW;
        public readonly int Icon, Font, IconRadius;

        public RowGeom(float s)
        {
            BarH = Px(26f * s); Pad = Px(3f * s); Radius = Px(4f * s);
            Icon = (int)Px(20f * s); IconRadius = (int)MathF.Max(2f, Px(4f * s)); Font = (int)Px(12f * s);
            NameInset = Pad + Icon + Px(6f * s);
            TimeInset = Px(6f * s);
            // icon + a sliver of name + the widest time ("99:59" ≈ 44 at 12 px) + insets + the 2×12 chrome padding.
            MinW = ChromePad * 2f + NameInset + Px(20f * s) + Px(44f * s) + TimeInset;
        }

        private static float Px(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);
    }

    private static readonly RowGeom[] RowGeoms = { new(0.75f), new(1f), new(1.25f), new(1.5f), new(2f) };

    private static RowGeom RowGeomFor(int pct) => RowGeoms[Math.Max(0, Array.IndexOf(PlacedSizes, pct))];
    private static float RowWindowH(RowGeom g) => g.BarH + ChromePad * 2f;

    private static ColorRgba Hex(int rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
    private static GradientStop[] Grad(int light, int mid, int dark)
        => new[] { new GradientStop(0f, Hex(light)), new GradientStop(0.55f, Hex(mid)), new GradientStop(1f, Hex(dark)) };

    private static readonly GradientStop[] GradRowDebuff = Grad(0xff8a7a, 0xe5414a, 0xa8172b);   // TargetLens GradHp
    private static readonly GradientStop[] GradRowBuff   = Grad(0x9eecaa, 0x3fae5c, 0x1f6e36);   // TargetLens GradBuff
    private static readonly GradientStop[] GradRowSkill  = Grad(0xa6dcff, 0x2f86e6, 0x164f9c);   // TargetLens GradBlue
    private static readonly ColorRgba RowTrack = new(0.024f, 0.035f, 0.078f, 0.78f);           // TargetLens CrestTrack, see-through
    private static readonly ColorRgba RowRing  = new(1f, 1f, 1f, 0.85f);
    private static readonly ColorRgba Clear    = new(0f, 0f, 0f, 0f);

    // Name with the stack prefix, one cached string per Floating slot (rebuilt when the count or the name changes).
    private readonly string?[] _rowNameStr = new string?[MaxPlaced];
    private readonly int[] _rowNameN = new int[MaxPlaced];

    private IWindowControl RegisterRowWindow(PlacedEffect p)
    {
        var fw = _services.Framework;
        float cw = fw.CanvasWidth > 1f ? fw.CanvasWidth : 1920f, ch = fw.CanvasHeight > 1f ? fw.CanvasHeight : 1080f;
        int size = EffectiveSize(p);
        var g = RowGeomFor(size);
        float h = RowWindowH(g), w = MathF.Max(RowDefaultW, g.MinW);
        // First placement: a column LEFT of the screen centre (Tiles start right of it), slot by slot downwards.
        int perCol = Math.Clamp((int)((ch - 80f) / (h + 4f)), 1, 12);
        int col = p.Slot / perCol, row = p.Slot % perCol;
        // With 50 slots the columns can run off the LEFT edge: clamp to an 8 px inset (later columns then overlap the
        // left-most one — the user places them in the layout editor; only first placement uses this).
        float x = MathF.Max(8f, cw / 2f - 140f - w - col * (w + 4f));
        var rect = new WindowRect(x, ch / 2f - perCol * (h + 4f) / 2f + row * (h + 4f), w, h);
        string name = p.Name.Length > 0 ? p.Name : _loc.T("cd.window.title");
        var win = _services.Windows.Register(new WindowRegistration(
            new WindowSpec(
                Id:          PlacedWindowId(p),
                Title:       name,
                DefaultRect: rect,
                Category:    WindowCategory.HUD,
                Style:       WindowPanelStyle.Borderless)
            {
                StartVisible = true, Draggable = true, EditModeDragOnly = true,
                Resizable = true, MinWidth = g.MinW, MaxWidth = RowMaxW, MinHeight = h, MaxHeight = h,
                ShouldRender = () => p.TileIdx >= 0 && PlacedGateOpen(),
            },
            BuildRowRoot(p)));
        p.RowLimitPct = size;
        return win;
    }

    // A size change (the item's own, or the Floating default size for Default-size rows): lock the height to the new row
    // and move the min width. The framework clamps the live size in place (top-left anchored → never moves). Change-only.
    private void ApplyRowLimits()
    {
        for (int s = 0; s < MaxPlaced; s++)
        {
            if (_placed[s] is not { Style: FloatStyle.BarRow, Win: { } win } p) continue;
            int size = EffectiveSize(p);
            if (p.RowLimitPct == size) continue;
            p.RowLimitPct = size;
            var g = RowGeomFor(size);
            float h = RowWindowH(g);
            win.SetSizeLimits(g.MinW, h, RowMaxW, h);
        }
    }

    private HudElement BuildRowRoot(PlacedEffect p)
    {
        Func<int> slot = () => PlacedSlot(p);
        Func<float> fade = () => PlacedSample(p) ? SampleFade : 1f;   // kept: icon-only dim (KeptIconFade, Plugin.Kept.cs)
        var grad = p.Kind == TileKind.Debuff ? GradRowDebuff : p.Kind == TileKind.Buff ? GradRowBuff : GradRowSkill;
        HudElement Variant(int i) => BuildRow(p, slot, RowGeoms[i], grad, fade);
        Func<int> size = () => EffectiveSize(p);
        var row = new ConditionalElement(P(() => size() == 75), Variant(0),
                  new ConditionalElement(P(() => size() == 100), Variant(1),
                  new ConditionalElement(P(() => size() == 125), Variant(2),
                  new ConditionalElement(P(() => size() == 150), Variant(3), Variant(4)))));
        return new SelectableElement(row, OnClick: () => OnTileClick(slot()))
        {
            Bare = true,
            OnHover = over => OnRowHover(slot(), over),
        };
    }

    private HudElement BuildRow(PlacedEffect p, Func<int> slot, RowGeom g, GradientStop[] grad, Func<float> fade)
    {
        var bar = new BarElement(P(() => RowFill(slot())), White, P(() => RowName(p, slot())))
        {
            Style = BarStyle.Modern, Height = g.BarH, FillWidth = true, LabelFontSize = g.Font, LabelOutline = true,
            LabelInset = g.NameInset, CornerRadius = g.Radius, FillGradient = grad, Gloss = true,
            FillColorFn = P<ColorRgba?>(() => White with { A = fade() }),
            TrackColorFn = P<ColorRgba?>(() => RowTrack with { A = RowTrack.A * fade() }),
            LabelColorFn = P<ColorRgba?>(() => White with { A = fade() }),
        };
        var time = new BarElement(() => 0f, Clear, () => string.Empty)
        {
            Style = BarStyle.Modern, Height = g.BarH, FillWidth = true, LabelFontSize = g.Font, LabelOutline = true,
            LabelInset = g.TimeInset, SecondaryLabel = P(() => SecondsLabel(slot())),
            TrackColorFn = () => Clear, FillColorFn = () => Clear,
            SecondaryLabelColorFn = P<ColorRgba?>(() => White with { A = fade() }),
        };
        var icon = new RowElement(new HudElement[]
        {
            new SpacerElement(g.Pad, g.BarH),
            new LayerStackElement(
                new GameTextureElement(P(() => RowIcon(slot(), g.Icon)), g.Icon, g.Icon, P(() => _uv[slot()])) { CornerRadius = g.IconRadius, Fill = true, Opacity = () => fade() * KeptIconFade(slot()) },
                new StackLayer(new BubbleElement(new SpacerElement())
                {
                    FillColor = Clear, CornerRadius = g.IconRadius, PaddingX = 0f, PaddingY = 0f,
                    OutlineColorFn = P<ColorRgba?>(() => RowRing with { A = RowRing.A * fade() }), OutlineWidth = 1.5f,
                })),
            new SpacerElement(0f),
        }, Gap: 0.01f);
        return new LayerStackElement(bar, new StackLayer(time), new StackLayer(icon));
    }

    // Remaining fraction (1 = just applied / full cooldown left, 0 = expiring); permanent → full; kept (inactive) → empty.
    private float RowFill(int idx)
    {
        if (!SlotValid(idx)) return 0f;
        var t = _tiles[idx];
        if (t.Kept) return 0f;
        if (t.Permanent) return 1f;
        float f = t.RemainAt(Environment.TickCount64) / Math.Max(0.001f, t.TotalSec);
        return f < 0f ? 0f : f > 1f ? 1f : f;
    }

    // "3x Name" for a buff / debuff with 2+ stacks (the Tile's gold chip count), else the name. Cached per slot.
    private string RowName(PlacedEffect p, int idx)
    {
        int n = SlotValid(idx) && _tiles[idx].Kind != TileKind.Cooldown ? TileChipCount(idx) : 0;
        int s = p.Slot;
        if (_rowNameStr[s] != null && _rowNameN[s] == n) return _rowNameStr[s]!;
        _rowNameN[s] = n;
        return _rowNameStr[s] = n > 1 ? _loc.TFormat("cd.row.stacks", n, p.Name) : p.Name;
    }

    // Hover → the existing tooltip at the cursor; leaving closes it (only the one hover opened). Never while editing.
    private void OnRowHover(int idx, bool over)
    {
        if (_services.Windows.IsLayoutEditing) return;
        if (over) { if (!(_tipShownFor == idx && _tooltip.IsShown)) OnTileClick(idx); }
        else if (_tipShownFor == idx) CloseTooltip();
    }
}
