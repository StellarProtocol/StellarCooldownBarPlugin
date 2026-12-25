using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The where-chip and the gear of an Always-show row (approved 2026-12-25). Only picked rows carry a chip:
///   "Bar" (neutral) · "Floating" / "Floating 150%" / "Floating · Bar row" (accent tint) · "Never" (red tint) ·
///   "Bar · limit" (amber: set to Floating but over the 50-window cap, so it shows on the Bar — only a config already
///   past the cap; a new 51st is refused in the Item window).
/// Clicking the chip or the gear opens the Item window (Plugin.Item*.cs). Both are nested Bare selectables (the icon
/// pattern), so their click doesn't toggle the row. The gear is a pre-drawn white PNG (the game font lacks "⚙"), tinted.
/// The chip's state is cached per slot with the picked state (Plugin.Settings.Rows.cs SlotTicked), so its Funcs are O(1).
/// </summary>
public sealed partial class Plugin
{
    private const float WhereChipW = 104f;   // "Floating · Bar row" regular 11 ≈ 99
    private const float WhereChipH = 20f;
    private const float RowGearSize = 22f;
    private const int   RowGearGlyph = 16;

    private enum WhereChip { None, Bar, Floating, FloatingSize, FloatingRow, Never, BarLimit }

    private readonly WhereChip[] _slotWhere = new WhereChip[SettingsPoolSize];
    private readonly FmtCache[] _slotWhereFmt = NewFmtCaches(SettingsPoolSize);
    private readonly HoverFlag[] _slotChipHover = NewHoverFlags(SettingsPoolSize);
    private readonly HoverFlag[] _slotGearHover = NewHoverFlags(SettingsPoolSize);

    private static HoverFlag[] NewHoverFlags(int n)
    {
        var a = new HoverFlag[n];
        for (int i = 0; i < n; i++) a[i] = new HoverFlag();
        return a;
    }

    // A picked row's chip, from its representative's settings (all members share them) + the Floating cap.
    private WhereChip RowWhere(TileKind kind, int rep)
    {
        var c = _selection.Item(kind, rep);
        switch (c.ShowOn)
        {
            case ShowOn.Never: return WhereChip.Never;
            case ShowOn.Floating:
                if (_notPlacedKeys.Contains(PKey(kind, rep))) return WhereChip.BarLimit;
                return c.Style == FloatStyle.BarRow ? WhereChip.FloatingRow : c.Size > 0 ? WhereChip.FloatingSize : WhereChip.Floating;
            default: return WhereChip.Bar;
        }
    }

    private WhereChip SlotWhere(int slot) => SlotTicked(slot) ? _slotWhere[slot] : WhereChip.None;

    private string WhereText(int slot)
    {
        switch (SlotWhere(slot))
        {
            case WhereChip.Bar:          return _loc.T("cd.where.bar");
            case WhereChip.Floating:     return _loc.T("cd.where.floating");
            case WhereChip.FloatingRow:  return _loc.T("cd.where.floatingRow");
            case WhereChip.Never:        return _loc.T("cd.where.never");
            case WhereChip.BarLimit:     return _loc.T("cd.where.limit");
            case WhereChip.FloatingSize:
                int i = SelOffset + slot;
                int size = i < SelFiltCount ? _selection.Item(ActiveKind, SelFiltIds[i]).Size : 0;
                return _slotWhereFmt[slot].Get(_loc.T("cd.where.floatingSize"), size);
            default: return string.Empty;
        }
    }

    // The chip's own wash laid OVER the row's (picked) wash, so an accent chip never vanishes on an accent-ish row.
    private ColorRgba WhereTone(int slot) => SlotWhere(slot) switch
    {
        WhereChip.Never    => DangerColor(),
        WhereChip.BarLimit => Menu.Caution,
        WhereChip.Bar      => MutedText(),
        _                  => AccentColor(),
    };

    private ColorRgba WhereFill(int slot)
    {
        var row = Over(SelKindColor with { A = RowWashAlpha }, TileColor());
        var f = Over(WhereTone(slot) with { A = SlotWhere(slot) == WhereChip.Bar ? NeutralMix : AccentWashAlpha }, row);
        return _slotChipHover[slot].On ? HoverFill(f) : f;
    }

    private ColorRgba WhereLabel(int slot)
        => SlotWhere(slot) == WhereChip.Bar ? EnsureContrast(TextColor(), WhereFill(slot), PillMinContrast)
                                            : EnsureContrast(WhereTone(slot), WhereFill(slot), SolidMinContrast);

    // Right-aligned 104×20 chip; regular 11 via the TMP face (RichEmoji) so "Floating · Bar row" fits. One element with a
    // live label + fill: the state change never rebuilds or resizes it.
    private HudElement WhereChipCell(int slot)
    {
        var hover = _slotChipHover[slot];
        var chip = new BubbleElement(new SelectableElement(
            new RowElement(new HudElement[]
            {
                new SpacerElement(0f, WhereChipH),
                new TextElement(() => WhereText(slot), Color: () => WhereLabel(slot), Width: WhereChipW - 8f,
                    Align: TextAlign.Center, NoWrap: true, FontSize: 11) { RichEmoji = true, Ellipsize = true },
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => OpenItemFromSlot(slot)) { Bare = true, OnHover = over => hover.On = over })
        {
            FillColorFn = () => Fade(WhereFill(slot)),
            CornerRadius = RoundRadius(WhereChipH), PaddingX = 4f, PaddingY = 0f, MaxWidth = WhereChipW,
        };
        return new ConditionalElement(() => SlotWhere(slot) != WhereChip.None, chip);
    }

    // Round 22 px icon-only gear: clear at rest, a soft MenuText @10 % wash on hover; white PNG tinted muted → text.
    private HudElement GearButtonSmall(int slot)
    {
        var hover = _slotGearHover[slot];
        float pad = (RowGearSize - RowGearGlyph) / 2f;
        return new CellElement(new BubbleElement(new SelectableElement(new RowElement(new HudElement[]
            {
                new SpacerElement(pad, RowGearSize),
                new ImageElement(() => CachedPng("gear-16.png"), RowGearGlyph, RowGearGlyph)
                    { Tint = () => hover.On ? TextColor() : MutedText() },
                new SpacerElement(pad, RowGearSize),
            }, Gap: 0.01f, Justify: RowJustify.Center),
            OnClick: () => OpenItemFromSlot(slot)) { Bare = true, OnHover = over => hover.On = over })
        {
            FillColorFn = () => hover.On ? Fade(TextColor() with { A = HoverMix }) : Transparent,
            CornerRadius = RoundRadius(RowGearSize), PaddingX = 0f, PaddingY = 0f,
        }, Width: RowGearSize);
    }
}
