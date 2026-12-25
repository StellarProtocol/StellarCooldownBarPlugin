using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// Picker feedback (house rule 13 — every click answers where you clicked): a row click flashes that row green with bold
/// "Added" / "Removed" in its where-chip column for <see cref="SelFlashDurS"/> — keyed by the item's identity (kind +
/// representative id) + time, so a scroll, a re-filter or a re-bind keeps the flash on the right row.
/// (2.5.0: the approved ALWAYS SHOW panel has no footer, so the 2.4 footer note and the "Untick all" confirm are gone.)
/// </summary>
public sealed partial class Plugin
{
    private const float SelFlashDurS = 1.0f;

    private int   _selFlashTab = -1, _selFlashId;
    private float _selFlashAt;
    private bool  _selFlashAdded;

    private bool SlotFlashing(int slot)
    {
        if (_selFlashTab != _activeTab || _services.Framework.TimeNow - _selFlashAt >= SelFlashDurS) return false;
        int i = SelOffset + slot;
        return i >= 0 && i < SelFiltCount && SelFiltIds[i] == _selFlashId;
    }

    private string SelFlashLabel() => _loc.T(_selFlashAdded ? "cd.sel.added" : "cd.sel.removed");

    private ColorRgba SelFlashColor() => SuccessColor();

    // The green word sits on the green-washed tile; keep it readable on the Light theme too.
    private ColorRgba SelFlashTextColor()
        => EnsureContrast(SelFlashColor(), Over(SelFlashColor() with { A = FlashWashAlpha }, TileColor()), SolidMinContrast);

    private void OnEffectToggled(int tab, int id, string name, bool added)
    {
        _selFlashTab = tab; _selFlashId = id;
        _selFlashAt = _services.Framework.TimeNow;
        _selFlashAdded = added;
    }
}
