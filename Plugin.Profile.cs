using System;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// The ACTIVE profile (CooldownBarProfile.cs): every setting of the Settings window lives in it, so the rest of the plugin
// reads _prof.* (and _selection = its picks). Every change edits the active profile and is saved at once, under its key
// prefix — the pre-2.5.0 keys are never written (downgrade safety).
public sealed partial class Plugin
{
    private CooldownBarProfile _prof = null!;
    private string _profPrefix = CooldownBarProfile.Prefix(0);

    private CooldownBarSelection _selection => _prof.Selection;
    private float _bgOpacity => _prof.BgOpacity;
    private bool  _hideEmpty => _prof.HideEmpty;

    private ProfileStore _store = null!;
    private int _profId;
    private long _profCharId;   // the CharId the active profile was chosen for (0 = none yet / logged out)

    private void InitProfile()
    {
        // One-time versioned migration on the first 2.5.0 start (→ "Default"); then the profile used last, until the
        // logged-in character is known (TickProfileChar).
        _store = ProfileStore.Open(_cfg, out _prof, out _profId);
        _profPrefix = CooldownBarProfile.Prefix(_profId);
        ApplyReadMode();
    }

    // OnUpdate, first thing (before the 10 Hz read), so the first in-world tick already draws the right profile.
    // CharId comes from the character record (known before the world entity syncs) and resets to 0 on logout, so a
    // relog / character change shows up as a new value. Silent: no toast. One long compare per tick otherwise.
    private void TickProfileChar()
    {
        long cid = _services.PlayerState.CharId;
        if (cid == _profCharId) return;
        _profCharId = cid;
        if (cid == 0) return;
        SwitchProfile(_store.ProfileFor(cid), remember: false);
    }

    // Choosing a profile (Settings dropdown) switches at once and records it for the current character.
    // Everything re-applies live, on this call only (no per-frame work): the bar's next 10 Hz read uses the new picks;
    // Floating windows re-sync by diff (an item in both profiles keeps its window — positions are shared); the Bar
    // presence, the buff-list source, the stale-id conversion and the list sort follow.
    private void SwitchProfile(int id, bool remember)
    {
        if (!_store.Exists(id)) id = ProfileStore.DefaultId;
        if (remember) _store.Remember(_profCharId, id);
        if (id == _profId) return;
        FlushBgSave();                               // a pending slider value belongs to the profile we leave
        _prof = _store.Load(id);
        _profId = id;
        _profPrefix = CooldownBarProfile.Prefix(id);
        if (!remember) _store.Remember(0, id);      // "used last" only (the character's choice is untouched)
        ReapplyProfile();
    }

    private void ReapplyProfile()
    {
        _isDebuffTrackedFn = _isBuffTrackedFn = null;   // bound to the old selection
        ApplyBarNameLayout();                           // the Bar's tile height may differ
        ApplyReadMode();
        _normDone = false;                              // convert stale ids of this profile too (Plugin.Normalize.cs)
        _placedSyncVer = -1;
        ClearKept();                                    // Plugin.Kept.cs — the old profile's kept rows; re-synced below
        OnTrackedChanged();                             // Bar presence + Floating set
        CloseItemWindow();                              // it edited a row of the old profile
        if (_stBaseLoaded) ApplySkillTabFilter(_stFilter);
        if (_buffTabLoaded) { ApplyDebuffTabFilter(_dtFilter); ApplyBuffTabFilter(_btFilter); }
        _selVersion++;
    }

    // One click = one save (selection-change path; never per frame).
    private void SaveProfile()
    {
        _prof.Write(_cfg, _profPrefix);
        _cfg.Save();
    }

    // The buff list the bar reads: the full one while the debuff or the buff type shows hidden items (the bar filters
    // per type), else the game's display list + the curated always-shown and the picked ids (BuffTrackPatch.Tables.cs).
    private void ApplyReadMode() => BuffTrackPatch.ShowHidden = _prof.ShowHidden[1] || _prof.ShowHidden[2];

    // On a selection change (TickBarPresence): a picked hidden buff / debuff always shows, so the bar must read it.
    private void RefreshPickedBuffIds()
    {
        var s = BuffTrackPatch.PickedIds;
        s.Clear();
        s.UnionWith(_selection.DebuffIds);
        s.UnionWith(_selection.BuffIds);
    }

    // ── SHOW AUTOMATICALLY (Plugin.Settings.Auto.cs) ──────────────────────────────────────────────────────────────
    private void SetShowAll(int kind, bool on)
    {
        if (_prof.ShowAll[kind] == on) return;
        _prof.ShowAll[kind] = on;
        SaveProfile();
        OnTrackedChanged();   // the Bar may appear / go (Plugin.Placed.cs TickBarPresence)
        _selVersion++;        // header status
    }

    private void SetShowHiddenOf(int kind, bool on)
    {
        if (_prof.ShowHidden[kind] == on) return;
        _prof.ShowHidden[kind] = on;
        SaveProfile();
        ApplyReadMode();
    }

    // ── DISPLAY ───────────────────────────────────────────────────────────────────────────────────────────────────
    // Bar mode: hide the bar while it has no active tile (Plugin.cs BarHiddenWhenEmpty). One click → one save.
    private void SetHideEmpty(bool on)
    {
        _prof.HideEmpty = on;
        SaveProfile();
    }

    // "Show names on tiles": the Bar's tiles get a caption line, so the bar's row height changes → re-lay it out (once).
    private void SetTileNames(bool on)
    {
        if (_prof.ShowTileNames == on) return;
        _prof.ShowTileNames = on;
        SaveProfile();
        ApplyBarNameLayout();
    }

    // The Bar's height limits are exactly 1..3 tile rows, and a tile is taller with its caption: set the new limits FIRST
    // (WindowBuilder-Patterns §IWindowSizeLimits: the old max would clamp the new rect), then keep the same number of
    // visible rows. Runs on the switch or a profile switch only, never per frame.
    private bool _barNamesFor;   // the caption state the Bar's limits were set for

    private void ApplyBarNameLayout()
    {
        if (_bar == null || _barNamesFor == _prof.ShowTileNames) return;
        _barNamesFor = _prof.ShowTileNames;
        int rows = Math.Max(1, _rowsVisible);
        _bar.SetSizeLimits(150f, BarHeightFor(1), 1600f, BarHeightFor(MaxRows));
        var r = _bar.Rect;
        if (r.Width > 1f) _bar.SetRect(new WindowRect(r.X, r.Y, r.Width, BarHeightFor(rows)));
    }

    // SliderElement calls this on EVERY drag frame, and a config Save is a file write — one per frame while dragging
    // hitched the game thread. Apply live + set in memory now; write to disk ~0.5 s after the last change (BgSaveTick in
    // OnUpdate), and flush on Dispose. Mirrors StatInspector 7fc445a (Plugin-Performance-Rules.md §5).
    private const long BgSaveDelayMs = 500;
    private long _bgSaveAt = -1;   // Environment.TickCount64 when the pending save is due; -1 = nothing pending

    private void SetBgOpacity(float v)
    {
        if (v == _prof.BgOpacity) return;
        _prof.BgOpacity = v;
        _cfg.Set(_profPrefix + "bar.bg_opacity", v);
        _bgSaveAt = Environment.TickCount64 + BgSaveDelayMs;
    }

    private void BgSaveTick()
    {
        if (_bgSaveAt < 0 || Environment.TickCount64 < _bgSaveAt) return;
        FlushBgSave();
    }

    private void FlushBgSave()
    {
        if (_bgSaveAt < 0) return;
        _bgSaveAt = -1;
        _cfg.Save();
    }
}
