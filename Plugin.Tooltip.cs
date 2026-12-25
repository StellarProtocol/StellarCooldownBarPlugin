using System.Text.RegularExpressions;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;
using UnityEngine;

namespace Stellar.CooldownBar;

// Click-to-tooltip for bar tiles and settings icons. Left-clicking shows a context-menu-style panel popup
// (PanelElement — themed background + 1px border) with the icon, name, and description.
// DismissOnOutsideClick (framework per-frame ticker, never misses a one-frame edge) handles click-away dismiss;
// clicking the same bar tile again also dismisses.
public sealed partial class Plugin
{
    private string  _tipName = "";
    private string  _tipDesc = "";
    private object? _tipTex;
    private UvRect  _tipUv;
    private int     _tipShownFor = -1;   // bar tile index; -1 when opened from settings
    private bool    _tipOpen;
    private bool    _tipPlaced;
    private WindowRect _tipRect;

    private static readonly Regex TagPattern = new(@"<[^>]+>", RegexOptions.Compiled);
    private static string StripTags(string? s) => s == null ? "" : TagPattern.Replace(s, "");

    private IWindowControl BuildAndRegisterTooltip()
        => _services.Windows.Register(new WindowRegistration(
            new WindowSpec(
                Id:          "cooldownbar.tip",
                Title:       "",
                DefaultRect: new WindowRect(897f, 830f, 380f, 130f),
                Category:    WindowCategory.HUD,
                Style:       WindowPanelStyle.Borderless)
            { StartVisible = false, DismissOnOutsideClick = true,
              // Transient tooltip for the in-world bar/settings: draw only while in-world, and hide during loading screens.
              ShouldRender = () => _services.ClientState.Phase == GamePhase.World
                                   && (_services.ClientState.UiState & GameUIState.Loading) == 0 },
            new PanelElement(
                new ColumnElement(new HudElement[]
                {
                    new RowElement(new HudElement[]
                    {
                        new CellElement(
                            new GameTextureElement(() => _tipTex, 36, 36, () => _tipUv),
                            Width: 44f),
                        new TextElement(() => _tipName, Emphasis: true),
                    }, Gap: 6f),
                    new SeparatorElement(),
                    new TextElement(() => _tipDesc),
                }, Gap: 4f),
                Padding: 8f),
            OnClose: CloseTooltip));

    // Re-assert cursor position after the window remounts (destroy-on-hide: SetRect no-ops on the null token at
    // open time; IsShown becoming true signals the mount landed). Called from OnUpdate.
    internal void TickTooltipPlace()
    {
        // Layout editor opened: a tip left open from play would sit over the tiles being arranged → close it, once.
        bool editing = _services.Windows.IsLayoutEditing;
        if (editing != _tipWasEditing)
        {
            _tipWasEditing = editing;
            if (editing && _tipOpen) CloseTooltip();
        }
        if (!_tipOpen || _tipPlaced) return;
        if (_tooltip.IsShown) { _tooltip.SetRect(_tipRect); _tipPlaced = true; }
    }

    private void CloseTooltip()
    {
        _tipOpen     = false;
        _tipPlaced   = false;
        _tipShownFor = -1;
        _tooltip.SetVisible(false);
    }

    // Shared: position the tooltip above-right of the current cursor and show it.
    private void ShowTipAtCursor()
    {
        const float TipW = 380f, TipH = 130f;   // canvas units (match DefaultRect)
        var fw = _services.Framework;
        // Input.mousePosition & Screen.* are physical pixels; WindowRect is canvas units → divide by the UI scale factor.
        float sf = fw.CanvasWidth > 0 ? (float)fw.ScreenWidth / fw.CanvasWidth : 1f;
        float mxCanvas = Input.mousePosition.x / sf;
        float myCanvas = (fw.ScreenHeight - Input.mousePosition.y) / sf;   // flip to top-left origin, in canvas units
        float mx = System.Math.Clamp(mxCanvas + 8f,        0f, fw.CanvasWidth  - TipW);
        float my = System.Math.Clamp(myCanvas - TipH - 8f, 0f, fw.CanvasHeight - TipH);
        _tipRect   = new WindowRect(mx, my, TipW, TipH);
        _tipPlaced = false;
        _tipOpen   = true;
        _tooltip.SetRect(_tipRect);   // may no-op if still unmounted; TickTooltipPlace re-asserts
        _tooltip.SetVisible(true);
    }

    private bool _tipWasEditing;

    // Called when a bar tile (or a placed tile) is left-clicked. In the layout editor a tile is being DRAGGED, and the
    // press-release of a drag still reaches the tile's Selectable as a click (user report 2026-11-13): ignore it there.
    // The Selectable itself stays — the framework's edit-mode drag owns the move, the click is just a no-op.
    internal void OnTileClick(int idx)
    {
        if (_services.Windows.IsLayoutEditing) return;
        if (!SlotValid(idx) || (_tipShownFor == idx && _tooltip.IsShown))
        {
            CloseTooltip();
            return;
        }
        var t = _tiles[idx];
        if (t.Kind == TileKind.Cooldown)
        {
            var info = _services.GameData.Combat.GetSkill(t.Id);
            _tipName = StripTags(EffectText.ResolveSkillLabel(t.Id, info?.Name));
            _tipDesc = StripTags(EffectText.ResolveSkillDesc(t.Id, info?.Description));
        }
        else
        {
            var info = _services.GameData.Combat.GetBuff(t.Id);
            _tipName = StripTags(EffectText.ResolveLabel(t.Id, info?.Name));
            _tipDesc = StripTags(EffectText.ResolveDesc(t.Id, info?.Description));
        }
        _tipTex      = TileIcon(idx);
        _tipUv       = _uv[idx];
        _tipShownFor = idx;
        ShowTipAtCursor();
    }

    // Called when a settings list icon is left-clicked (Skills / Debuffs / Buffs tabs).
    internal void OnSettingIconClick(TileKind kind, int idx)
    {
        if (kind == TileKind.Cooldown)
        {
            int fi = _stOffset + idx;
            if (fi >= _stFiltCount) return;
            int sid = _stFiltIds[fi];
            var info = _services.GameData.Combat.GetSkill(sid);
            _tipName = StripTags(EffectText.ResolveSkillLabel(sid, info?.Name));
            _tipDesc = StripTags(EffectText.ResolveSkillDesc(sid, info?.Description));
            _tipTex  = StIcon(idx);
            _tipUv   = _stUv[idx];
        }
        else if (kind == TileKind.Debuff)
        {
            int fi = _dtOffset + idx;
            if (fi >= _dtFiltCount) return;
            int bid = _dtFiltIds[fi];
            var info = _services.GameData.Combat.GetBuff(bid);
            _tipName = StripTags(EffectText.ResolveLabel(bid, info?.Name));
            _tipDesc = StripTags(EffectText.ResolveDesc(bid, info?.Description));
            _tipTex  = DtIcon(idx);
            _tipUv   = _dtUv[idx];
        }
        else
        {
            int fi = _btOffset + idx;
            if (fi >= _btFiltCount) return;
            int bid = _btFiltIds[fi];
            var info = _services.GameData.Combat.GetBuff(bid);
            _tipName = StripTags(EffectText.ResolveLabel(bid, info?.Name));
            _tipDesc = StripTags(EffectText.ResolveDesc(bid, info?.Description));
            _tipTex  = BtIcon(idx);
            _tipUv   = _btUv[idx];
        }
        _tipShownFor = -1;
        ShowTipAtCursor();
    }
}
