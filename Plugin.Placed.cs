using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// Floating items (approved 2026-12-25, <c>_scratch\prototypes\cooldownbar-showall-floating-APPROVED.md</c>; the 2.4
/// "Placed" mode generalised per item): every PICKED list row whose ShowOn is Floating — a same-name variant group counts
/// as ONE — gets its own small Borderless window, a Tile (Plugin.Placed.Window.cs) or a Bar row
/// (Plugin.Floating.Row.cs), visible only while that effect is active; in the layout editor all of them show (inactive
/// ones as a faded sample). The Bar keeps showing everything else.
/// <list type="bullet">
/// <item>Max <see cref="MaxPlaced"/> (Tile + Bar row together). Placement is STABLE (ShowRules.PlaceFloating): rows already
/// placed keep their window (the profile's FloatOrder); new ones are appended in list order while there is room; the
/// rest show on the Bar ("Bar · limit").</item>
/// <item>Window lifecycle: windows are registered when the Floating set gains a row and removed when it loses one (or its
/// style changes) — decided only by <see cref="SyncPlaced"/>, which runs on a SELECTION change (<see cref="_trackVer"/>),
/// never per frame; the registrations themselves are spread over ticks (<see cref="PumpPlacedWindows"/>). The set needs the
/// picker tables (groups), so a profile with Floating items loads them at world entry (Plugin.Normalize.cs).</item>
/// <item>Data: no second game-reading path. RebuildSnapshot (Plugin.Seen.cs) puts every Floating effect's tile behind the
/// Bar tiles in <c>_tiles</c> and <see cref="AssignPlacedTiles"/> hands each window its index; the window Funcs read that.</item>
/// <item>Samples: each Floating row owns <c>_tiles[MaxTiles + slot]</c>, a frozen "12s" tile (rate 0) drawn while it is
/// not active — only ever visible in the layout editor (the window is hidden otherwise).</item>
/// </list>
/// The Bar window itself is registered only while something can show on it (<see cref="TickBarPresence"/>): a profile
/// whose every pick is Floating (the migrated Placed mode) has no Bar, exactly as before.
/// </summary>
public sealed partial class Plugin
{
    private const int MaxPlaced = ShowRules.MaxFloating;
    private const int TileCap   = MaxTiles + MaxPlaced;
    private static readonly int[] PlacedSizes = ItemCfg.Sizes;

    private sealed class PlacedEffect
    {
        public TileKind Kind;
        public int      Id;                       // the list row's representative id (window id + sample)
        public string   Name = string.Empty;
        public FloatStyle Style;                  // Tile or Bar row — a change re-registers the window (other id)
        public int      Size;                     // the item's own size %, 0 = the Floating default size
        public TileNames Names;                   // a Tile's own name caption choice (Default = the DISPLAY switch)
        public int      Slot;                     // 0..MaxPlaced-1: sample index + default column position
        public IWindowControl? Win;
        public int      TileIdx = -1;             // live _tiles index this refresh, -1 = not active
        // Default-grid bookkeeping (Plugin.Placed.Window.cs): the grid size its default spot was laid out for, and when
        // a pending grid check may run (after the saved rect has been applied).
        public int      GridPct;
        public long     GridCheckAt;
        public int      RowLimitPct;              // Bar row: the size its window's height limits were set for
        // Edit-mode icon fade (Plugin.Placed.Fade.cs).
        public UnityEngine.RectTransform? Root;
        public bool     FadeApplied;
        public long     FadeScanAt;
    }

    private bool _placedLive;                   // last OnUpdate's PlacedLive()
    private readonly PlacedEffect?[] _placed = new PlacedEffect?[MaxPlaced];
    private int _placedCount;
    private readonly Dictionary<long, PlacedEffect> _placedByMember = new();   // (kind, member id) → effect
    private readonly HashSet<long> _placedKeys    = new();                       // (kind, row id) placed
    private readonly HashSet<long> _notPlacedKeys = new();                       // Floating rows over the cap → Bar
    private int _trackVer, _placedSyncVer = -1;

    private static long PKey(TileKind k, int id) => ShowRules.Key(k, id);

    // A selection change (toggle, item settings, Show all, imagine auto-track, conversion, regrouped table, profile
    // switch): the Floating set and the Bar presence re-sync on the next tick (or at once from a click that needs it).
    private void OnTrackedChanged() => _trackVer++;

    private bool IsPlacedMember(TileKind k, int id) => _placedCount > 0 && _placedByMember.ContainsKey(PKey(k, id));

    private bool IsSampleSlot(int idx) => idx >= MaxTiles && idx < TileCap && _placed[idx - MaxTiles] != null;

    // In world, no blocking menu — or the layout editor (where every Floating tile shows).
    private bool PlacedGateOpen()
        => _services.ClientState.Phase == GamePhase.World
           && (_services.ClientState.UiState & (GameUIState.Blocking | GameUIState.AnyMenu)) == 0
           && !_perfOff;

    private bool PlacedLive()
        => _placedCount > 0
           && (PlacedGateOpen() || _services.Windows.IsLayoutEditing && _services.ClientState.Phase == GamePhase.World);

    // The _tiles index a Floating window shows: its live tile, else its sample. Outside the world (the layout editor can
    // open at the title screen) the last snapshot is stale → the sample.
    private int PlacedSlot(PlacedEffect p)
        => p.TileIdx >= 0 && _services.ClientState.Phase == GamePhase.World ? p.TileIdx : MaxTiles + p.Slot;

    private bool PlacedSample(PlacedEffect p) => PlacedSlot(p) >= MaxTiles;

    private int EffectiveSize(PlacedEffect p) => p.Size > 0 ? p.Size : _prof.FloatSize;

    // A Floating Tile's name caption: its own On / Off, else the DISPLAY "Show names on tiles" switch (ShowRules, tested).
    private bool PlacedNameShown(PlacedEffect p) => ShowRules.TileNameShown(p.Names, _prof.ShowTileNames);

    // RebuildSnapshot: the first live tile of each Floating row (a group may have several members active), from the
    // Floating segment [from, to) of _tiles.
    private void AssignPlacedTiles(int from, int to)
    {
        if (_placedCount == 0) return;
        for (int s = 0; s < MaxPlaced; s++) if (_placed[s] is { } p) p.TileIdx = -1;
        for (int i = from; i < to; i++)
            if (_placedByMember.TryGetValue(PKey(_tiles[i].Kind, _tiles[i].Id), out var p) && p.TileIdx < 0) p.TileIdx = i;
    }

    private void ClearPlacedTiles()
    {
        for (int s = 0; s < MaxPlaced; s++) if (_placed[s] is { } p) p.TileIdx = -1;
    }

    // OnUpdate. The sync is an int compare unless the selection moved; the fade is idle outside the layout editor.
    private void TickPlaced()
    {
        TickBarPresence();
        if (_placedSyncVer != _trackVer && _stBaseLoaded && _buffTabLoaded) SyncPlaced();
        if (_placedCount == 0 && !_placedPumpDue) return;
        PumpPlacedWindows();
        TickPlacedFade();   // Plugin.Placed.Fade.cs
    }

    // ── sync ──────────────────────────────────────────────────────────────────────────────────────────────────────
    // Picked rows set to Floating in LIST order (skills, debuffs, buffs; each in table order — the picker's own row data),
    // then the stable placement. Allocates (selection-change path only).
    private void SyncPlaced()
    {
        _placedSyncVer = _trackVer;
        var sel = _selection;
        var rows  = new List<(TileKind Kind, int Id, string Name, int[] Members)>();
        for (int i = 0; i < _stCount; i++)
            if (sel.IsCooldownTracked(_stIds[i]) && sel.Item(TileKind.Cooldown, _stIds[i]).ShowOn == ShowOn.Floating)
                rows.Add((TileKind.Cooldown, _stIds[i], _stNames[i], new[] { _stIds[i] }));
        var isDb = _isDebuffTrackedFn ??= sel.IsDebuffTracked;
        var isBf = _isBuffTrackedFn ??= IsBuffTrackedOrGrouped;
        for (int g = 0; g < _dtCount; g++)
            if (sel.Item(TileKind.Debuff, _dtIds[g]).ShowOn == ShowOn.Floating && GroupAllTracked(_dtMembers[g], isDb))
                rows.Add((TileKind.Debuff, _dtIds[g], _dtNames[g], _dtMembers[g]));
        for (int g = 0; g < _btCount; g++)
            if (sel.Item(TileKind.Buff, _btIds[g]).ShowOn == ShowOn.Floating && GroupAllTracked(_btMembers[g], isBf))
                rows.Add((TileKind.Buff, _btIds[g], _btNames[g], _btMembers[g]));

        var rowOf = new Dictionary<long, int>(rows.Count);
        var wanted = new List<long>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            long k = PKey(rows[i].Kind, rows[i].Id);
            if (rowOf.TryAdd(k, i)) wanted.Add(k);
        }
        var want = ShowRules.PlaceFloating(wanted, _prof.FloatOrder, MaxPlaced, out var over);
        var wantSet = new HashSet<long>(want);

        // Diff the windows: remove what left (or changed style), add what's new (free slots), refresh the rest.
        for (int s = 0; s < MaxPlaced; s++)
            if (_placed[s] is { } p && (!wantSet.Contains(PKey(p.Kind, p.Id)) || sel.Item(p.Kind, p.Id).Style != p.Style))
                RemovePlaced(s);
        _placedByMember.Clear();
        _placedKeys.Clear();
        foreach (var k in want)
        {
            var r = rows[rowOf[k]];
            var cfg = sel.Item(r.Kind, r.Id);
            var p = FindPlaced(k) ?? AddPlaced(r.Kind, r.Id, StripTags(r.Name), cfg.Style);
            if (p == null) break;            // no free slot (cannot happen: want ≤ MaxPlaced)
            string nm = StripTags(r.Name);
            if (!string.Equals(p.Name, nm, StringComparison.Ordinal)) { p.Name = nm; _rowNameStr[p.Slot] = null; }
            p.Size = cfg.Size;
            p.Names = cfg.Names;
            _placedKeys.Add(k);
            foreach (int m in r.Members) _placedByMember.TryAdd(PKey(r.Kind, m), p);
        }
        _notPlacedKeys.Clear();
        foreach (var k in over) _notPlacedKeys.Add(k);
        RegridPlaced();                      // Plugin.Placed.Window.cs — a size change may need a wider default grid
        ApplyRowLimits();                    // Plugin.Floating.Row.cs — Bar row heights follow their size

        if (!SameOrder(want, _prof.FloatOrder))
        {
            _prof.FloatOrder.Clear();
            _prof.FloatOrder.AddRange(want);
            SaveProfile();
        }
        _barPresVer = -1;                    // over-cap rows may need the Bar
        _selVersion++;                       // where-chips ("Bar · limit") and the counts recompute
    }

    private static bool SameOrder(List<long> a, List<long> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private PlacedEffect? FindPlaced(long key)
    {
        for (int s = 0; s < MaxPlaced; s++)
            if (_placed[s] is { } p && PKey(p.Kind, p.Id) == key) return p;
        return null;
    }

    private PlacedEffect? AddPlaced(TileKind kind, int id, string name, FloatStyle style)
    {
        int slot = Array.IndexOf(_placed, null);
        if (slot < 0) return null;
        var p = new PlacedEffect { Kind = kind, Id = id, Name = name, Style = style, Slot = slot };
        _placed[slot] = p;
        _placedCount++;
        _tiles[MaxTiles + slot] = SampleTile(kind, id);
        _placedPumpDue = true;              // the window is registered by PumpPlacedWindows, a few per tick
        return p;
    }

    // Registering a Floating window mounts and builds it (and the framework then persists its first settled rect — a
    // config write per window). All 18 in one frame was a 140 + 190 ms hitch when switching to Placed (in game 2026-11-13:
    // build:firstApply 57.8 ms/18, then cfg-save 11.1 ms/18). So AddPlaced only records the effect and this registers
    // PlacedRegisterPerTick windows per OnUpdate (~30 Hz → 18 windows in ~0.3 s), at a profile switch and at world entry
    // alike. Everything else (placed keys, members, samples) is set at once, so the picker's feedback is unchanged.
    // Idle cost: one bool test.
    private const int PlacedRegisterPerTick = 2;
    private bool _placedPumpDue;

    // The same pump moves unmoved tiles onto a new default grid (Plugin.Placed.Window.cs), within the same budget.
    private void PumpPlacedWindows()
    {
        if (!_placedPumpDue) return;
        RegridPlaced();   // a new effect may carry a larger size → grid first, so it registers on the right spot
        long now = Environment.TickCount64;
        int done = 0;
        bool waiting = false;
        for (int s = 0; s < MaxPlaced; s++)
        {
            var p = _placed[s];
            if (p == null) continue;
            if (p.Win == null)
            {
                if (done == PlacedRegisterPerTick) return;   // more left: next tick
                done++;
                // A Bar row has its own default column and a user-set width: never moved by the tile grid.
                if (p.Style == FloatStyle.BarRow) { p.Win = RegisterRowWindow(p); continue; }   // Plugin.Floating.Row.cs
                p.Win = RegisterPlacedWindow(p);
                // Its saved rect (if any) may be from the old fixed 100 % grid → check it against that once mounted.
                p.GridPct = LegacyGridPct;
                p.GridCheckAt = now + GridSettleMs;
                waiting |= p.GridPct != _placedGridPct;
            }
            else if (p.Style == FloatStyle.Tile && p.GridPct != _placedGridPct)
            {
                if (done == PlacedRegisterPerTick) return;
                if (MoveToGrid(p, now)) done++; else waiting = true;
            }
        }
        _placedPumpDue = waiting;
    }

    private void RemovePlaced(int slot)
    {
        var p = _placed[slot];
        if (p == null) return;
        p.Win?.Remove();
        if (p.FadeApplied) _fadeApplied--;
        p.Win = null; p.Root = null;
        _placed[slot] = null;
        _placedCount--;
        _secStr[MaxTiles + slot] = null!;   // the next effect in this slot re-formats its sample label
        _chipStr[MaxTiles + slot] = null!;
        _rowNameStr[slot] = null;           // Plugin.Floating.Row.cs
    }

    private void RemoveAllPlaced()
    {
        for (int s = 0; s < MaxPlaced; s++) RemovePlaced(s);
        _placedByMember.Clear();
        _placedKeys.Clear();
        _notPlacedKeys.Clear();
        _placedSyncVer = -1;
        _placedPumpDue = false;
        _placedGridPct = 0;
    }

    // A frozen sample for the layout editor: 12 s left of 20 (rate 0, so it never ticks), no chip. Icon source like the
    // bar's: the skill itself; a debuff's Imagine card when it is a lockout; a buff's own icon.
    private TrackedTile SampleTile(TileKind kind, int id)
    {
        int iconSkill = kind == TileKind.Cooldown ? id
                      : kind == TileKind.Debuff  ? DebuffAttribution.TileIconSkill(_attr.Classify(id, 0), 0)
                      : 0;
        return new TrackedTile(kind, id, false, iconSkill, 12f, 0L, 20f, 0f, 0, false);
    }

    // ── Floating default size (Settings › DISPLAY) ────────────────────────────────────────────────────────────────
    private void SetFloatSize(int pct)
    {
        pct = ItemCfg.NormalizeSize(pct);
        if (pct == _prof.FloatSize) return;
        _prof.FloatSize = pct;
        SaveProfile();
        RegridPlaced();     // Plugin.Placed.Window.cs — unmoved tiles follow the new default grid
        ApplyRowLimits();   // Plugin.Floating.Row.cs — Default-size Bar rows change height
    }

    // ── Bar presence ──────────────────────────────────────────────────────────────────────────────────────────────
    // The Bar window exists while something can show on it: a type with Show all on, a picked item on the Bar, a Floating
    // row over the cap — or nothing Floating at all (a profile with no picks keeps its empty Bar, as before 2.5.0). On a
    // selection change only; a removed window also leaves the layout editor, a hidden one would still be force-shown there.
    private int _barPresVer = -1;
    private bool _anyFloatingPick;   // a picked id set to Floating (Plugin.Normalize.cs loads the tables for it)

    private void TickBarPresence()
    {
        if (_barPresVer == _trackVer) return;
        _barPresVer = _trackVer;
        bool anyBarPick = ScanPicks();
        RefreshPickedBuffIds();   // BuffTrackPatch reads picked hidden buffs too (Plugin.Profile.cs)
        bool want = _prof.ShowAll[0] || _prof.ShowAll[1] || _prof.ShowAll[2] || anyBarPick || _notPlacedKeys.Count > 0
                    || !_anyFloatingPick;
        if (want && _bar == null) { _bar = RegisterBar(); _barNamesFor = _prof.ShowTileNames; }   // same id → the saved rect comes back
        else if (!want && _bar != null)
        {
            _bar.Remove();
            _bar = null;
            _tileCount = _totalTileCount = 0;
        }
    }

    // Any picked id on the Bar? Also sets _anyFloatingPick. Absent item settings = Bar. Selection-change path only.
    private bool ScanPicks()
    {
        var sel = _selection;
        bool bar = false, flt = false;
        void Look(TileKind k, IReadOnlyCollection<int> ids)
        {
            foreach (int id in ids)
            {
                var on = sel.Item(k, id).ShowOn;
                if (on == ShowOn.Bar) bar = true; else if (on == ShowOn.Floating) flt = true;
            }
        }
        Look(TileKind.Cooldown, sel.SkillIds);
        Look(TileKind.Debuff, sel.DebuffIds);
        Look(TileKind.Buff, sel.BuffIds);
        _anyFloatingPick = flt;
        return bar;
    }
}
