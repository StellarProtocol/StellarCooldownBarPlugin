using System;
using System.Collections.Generic;
using UnityEngine;

namespace Stellar.CooldownBar;

public sealed partial class Plugin
{
    // Buff tracked by id OR by its name group (CooldownBarSelection.IsBuffGroupTracked) — the one predicate Settings'
    // ticked state, the placed sync and the group counts share. Raw names come from BuffTrackPatch's cached lookup.
    private static readonly Func<int, string> _rawBuffNameFn = BuffTrackPatch.RawBuffName;
    private bool IsBuffTrackedOrGrouped(int baseId)
        => _selection.IsBuffTracked(baseId) || _selection.IsBuffGroupTracked(BuffTrackPatch.RawBuffName(baseId), _rawBuffNameFn);

    // ── Bar geometry (redesign T1 tile, 2026-11-13) ──────────────────────────────────────────────────────────────
    // Every size below is PINNED by the element tree (Plugin.Bar.Tile.cs / Plugin.Bar.cs), not estimated from fonts:
    //   tile  = card padding 3 + [icon 40 | gap 2 | bar 4 | gap 2 | footer 16] + padding 3 = 70 tall;
    //           3 + 44 (the footer cell's fixed width) + 3 = 50 wide. The icon is a fixed 40×40 GameTexture (or a 40 px
    //           strut box), the bar track a 4 px BarElement, the footer a Text with Height 16 (chip 14 inside it).
    //   caption row = the 28 px gear button (texts are shorter and centre on it);
    //   window = Borderless chrome padding 12 on every side (WindowBuilder.Chrome.cs BuildBorderless).
    // Pitch: 56 px across (50 + gap 6), 76 px down (70 + gap 6). Window height for r rows:
    //   H(r) = 12 + 28 + 6 + r·70 + (r−1)·6 + 12 = 52 + 76·r  →  1 row 128 · 2 rows 204 · 3 rows 280.
    // Validate in game with the bridge (ui.inspect "CdTile*" Bubble rects) — these are the layout contracts, not a
    // screenshot measurement.
    private const float TileW      = 50f;   // card outer width
    private const float TileH      = 70f;   // card outer height
    private const float TileHGap   = 6f;    // horizontal gap between tiles (tile row Gap)
    private const float TileVGap   = 6f;    // vertical gap between tile rows (and caption → first row)
    private const float CaptionH   = 28f;   // caption row = the round gear button
    private const float ChromePad  = 12f;   // Borderless padding, each side
    private const int   MaxRows    = 3;     // rows in the UI

    // A bar tile's height now: the card, plus the name caption (gap + line) while "Show names on tiles" is on.
    private float TileHNow => _prof.ShowTileNames ? TileH + BarGeom.NameGap + BarGeom.NameH : TileH;

    // Window height that fits exactly `rows` tile rows under the caption (the HUD window's min = 1 row, max = 3).
    private float BarHeightFor(int rows)
        => ChromePad * 2f + CaptionH + TileVGap + rows * TileHNow + (rows - 1) * TileVGap;

    // Arrival-order tracking: maps (kind, id) → monotonic sequence number assigned on first appearance.
    // Pruned each tick so a re-activated tile gets a fresh (later) number instead of keeping its old position.
    private readonly Dictionary<(TileKind, int), int> _arrivalOrder = new();
    private readonly (TileKind, int)[] _activeBuf = new (TileKind, int)[MaxTiles];
    private readonly List<(TileKind, int)> _staleKeys = new();
    private int _arrivalSeq;
    private TileComparer? _tileComparer;

    // A _tiles index a tile Func may read: a live tile of the current snapshot (Bar tiles first, then Floating ones), or a
    // Floating effect's edit-mode sample.
    private int _liveCount;
    private bool SlotValid(int idx) => (uint)idx < (uint)_liveCount || IsSampleSlot(idx);   // + Plugin.Placed.cs samples

    private int _tilesPerRow;     // tiles that fit in current width (capped at MaxTiles/MaxRows)
    private int _rowsVisible;     // rows that fit in current height (1 or MaxRows)
    private int _totalTileCount;  // raw active count before display cap (for overflow indicator)

    // Live bar size while the user resizes: TickResize writes the window root's sizeDelta directly, bypassing SetRect.
    // Read the root RectTransform's rect. The framework names the window root GameObject after WindowSpec.Id
    // (WindowBuilder.Chrome*.cs: UGuiPrimitives.NewRect(spec.Id, parent)), so Find("cooldownbar.main") hits it.
    // (Framework 2.30's IWindowControl.Rect → WindowRenderer.GetRect also reads token.Rect.rect live — token.Rect IS
    // that root — so _bar.Rect is a correct fallback there; the cached-RT path keeps older frameworks live too.)
    // The window is destroyed on hide and remounted on show, so the cached RT can become Unity fake-null: re-validate
    // with Unity's == (the old `??=` used a plain reference check and kept a dead object), and retry Find at most once
    // per second while missing — GameObject.Find walks the whole scene.
    private RectTransform? _barRt;
    private long _barRtRetryAt;

    private RectTransform? BarRt()
    {
        var rt = _barRt;
        if (!ReferenceEquals(rt, null) && rt == null) rt = _barRt = null;   // destroyed (remount) → look it up again
        if (ReferenceEquals(rt, null))
        {
            long now = Environment.TickCount64;
            if (now < _barRtRetryAt) return null;
            _barRtRetryAt = now + 1000;
            var go = GameObject.Find("cooldownbar.main");
            rt = _barRt = go != null ? go.GetComponent<RectTransform>() : null;
        }
        return rt;
    }

    // Only while the bar is drawn: hidden ("Hide when empty") there is no root to find, and the 1 s Find retry would walk
    // the scene every second for nothing. The saved rect (unchanged while hidden) sizes the layout then.
    private RectTransform? LiveBarRt() => _bar != null && _bar.IsShown ? BarRt() : null;

    private float BarWidth  { get { var rt = LiveBarRt(); return rt != null ? rt.rect.width  : _bar?.Rect.Width ?? 0f;  } }
    private float BarHeight { get { var rt = LiveBarRt(); return rt != null ? rt.rect.height : _bar?.Rect.Height ?? 0f; } }

    private void UpdateArrivalOrder(int n)
    {
        for (int i = 0; i < n; i++)
        {
            var key = (_tiles[i].Kind, _tiles[i].Id);
            _activeBuf[i] = key;
            if (!_arrivalOrder.ContainsKey(key)) _arrivalOrder[key] = _arrivalSeq++;
        }
        _staleKeys.Clear();
        foreach (var k in _arrivalOrder.Keys)
        {
            bool found = false;
            for (int i = 0; i < n; i++) if (_activeBuf[i].Equals(k)) { found = true; break; }
            if (!found) _staleKeys.Add(k);
        }
        foreach (var k in _staleKeys) _arrivalOrder.Remove(k);
    }

    // Floating tiles of the current refresh, copied behind the Bar tiles once all three passes ran (no allocation).
    private readonly TrackedTile[] _floatBuf = new TrackedTile[MaxTiles];

    // 10 Hz (OnUpdate). Each live effect goes through ShowRules.Decide (ShowModel.cs, unit-tested): picked → its ShowOn
    // (Floating only while it has a window, else the Bar); not picked → the Bar when its type's Show all is on and it is
    // not hidden (or that type's Show hidden is on). Bar tiles land in _tiles[0, nb) (arrival-sorted), Floating ones in
    // [nb, nb + nf) — each Floating window picks its index (AssignPlacedTiles). All lookups are O(1) set / dict reads.
    private void RebuildSnapshot()
    {
        BuffTrackPatch.RefreshActiveBuffs();
        int nb = 0, nf = 0;
        long now = Environment.TickCount64;   // the bar's one clock (TrackedTile.SampleTick, BuffTrackEntry.SnapTick)
        _cdGen++;                             // Plugin.Smooth.cs — stamps live cooldown state; the rest is pruned below
        BeginKeptPass();                      // Plugin.Kept.cs — which "Keep showing" rows are live this refresh
        var sel = _selection;
        var showAll = _prof.ShowAll;
        var showHidden = _prof.ShowHidden;

        foreach (var entry in SkillCDPatch.ActiveCDs.Values)
        {
            if (nb + nf >= MaxTiles) break;
            int baseId = ResolveNamedBaseSkill(entry.SkillId);
            if (baseId == 0) continue;
            bool picked = sel.IsCooldownTracked(baseId);
            var where = ShowRules.Decide(picked, picked ? sel.Item(TileKind.Cooldown, baseId).ShowOn : ShowOn.Bar,
                IsPlacedMember(TileKind.Cooldown, baseId), showAll[0], showHidden[0], SkillHidden(baseId));
            if (where == Where.None) continue;
            float rem = SkillCDPatch.GetRemainSec(entry);
            if (rem <= 0f) continue;
            SampleCooldown(entry, rem, now, out float disp, out float rate);   // Plugin.Smooth.cs / CdSmooth.cs — measured rate, no jitter tick-up, resync
            bool isImagine = entry.MaxCharges > 1;
            Put(where, new TrackedTile(TileKind.Cooldown, baseId, isImagine, baseId,
                disp, now, entry.TotalSec, rate, isImagine ? entry.PendingCharges : 0, false), ref nb, ref nf);
            if (picked) MarkKeptSeen(TileKind.Cooldown, baseId);
        }
        PruneCdSmooth();

        foreach (var entry in BuffTrackPatch.ActiveBuffs.Values)
        {
            if (nb + nf >= MaxTiles) break;
            if (entry.BuffType != 0) continue;                               // only debuffs
            if (entry.Duration > 0 && entry.RemainSec < 0.05f) continue;

            var cls = ClassifyDebuff(entry);
            if (cls.IsImagine && sel.ShouldAutoTrackImagine(entry.BuffBaseId))
            {
                sel.AutoTrackImagine(entry.BuffBaseId);   // picked as ShowOn = Bar (the default item settings)
                _selVersion++;   // the picker's ticked counts / row ticks recompute (Plugin.Settings.Rows.cs)
                OnTrackedChanged();   // Plugin.Placed.cs — Bar presence / Floating set follow
            }
            bool picked = sel.IsDebuffTracked(entry.BuffBaseId);
            var where = ShowRules.Decide(picked, picked ? sel.Item(TileKind.Debuff, entry.BuffBaseId).ShowOn : ShowOn.Bar,
                IsPlacedMember(TileKind.Debuff, entry.BuffBaseId), showAll[1], showHidden[1], entry.Hidden);
            if (where == Where.None) continue;

            // Icon skill = the resolved Battle-Imagine CARD for a lockout (e.g. Mechanical Failure -> 3971), else the
            // live source skill. Passing entry.SkillId for a lockout drew the generic debuff icon (2.2.3 bug).
            // Sample = the entry's own server-clock snap (SnapRemain at SnapTick), drained at exactly 1.0 — the same
            // extrapolation BuffTrackEntry.RemainSec does, now evaluated per frame by the Funcs.
            Put(where, new TrackedTile(TileKind.Debuff, entry.BuffBaseId, cls.IsImagine,
                DebuffAttribution.TileIconSkill(cls, entry.SkillId),
                BuffSample(entry), entry.SnapTick, entry.Duration / 1000f, 1f, entry.Layer, false), ref nb, ref nf);
            if (picked) MarkKeptSeen(TileKind.Debuff, entry.BuffBaseId);
        }

        foreach (var entry in BuffTrackPatch.ActiveBuffs.Values)
        {
            if (nb + nf >= MaxTiles) break;
            if (entry.BuffType == 0) continue;                               // only buffs (not debuffs)
            if (entry.Duration > 0 && entry.RemainSec < 0.05f) continue;
            int id = entry.BuffBaseId;
            bool picked = sel.IsBuffTracked(id) || sel.IsBuffGroupTracked(entry.GroupName, _rawBuffNameFn);
            var where = ShowRules.Decide(picked, picked ? sel.BuffItem(id, entry.GroupName, _rawBuffNameFn).ShowOn : ShowOn.Bar,
                IsPlacedMember(TileKind.Buff, id), showAll[2], showHidden[2], entry.Hidden);
            if (where == Where.None) continue;

            Put(where, new TrackedTile(TileKind.Buff, id, false, entry.SkillId,
                BuffSample(entry), entry.SnapTick, entry.Duration / 1000f, 1f, entry.Layer, false), ref nb, ref nf);
            if (picked) MarkKeptSeen(TileKind.Buff, id);
        }
        AppendKeptTiles(ref nb, ref nf);      // Plugin.Kept.cs — placeholders for inactive "Keep showing" rows

        UpdateArrivalOrder(nb);
        _tileComparer ??= new TileComparer(this);
        if (nb > 1) Array.Sort(_tiles, 0, nb, _tileComparer);
        if (nf > 0) Array.Copy(_floatBuf, 0, _tiles, nb, nf);
        _liveCount = nb + nf;
        AssignPlacedTiles(nb, nb + nf);   // Plugin.Placed.cs — each Floating window picks its tile index

        _tilesPerRow    = ComputeTilesPerRow();
        _rowsVisible    = ComputeRowsVisible();
        _totalTileCount = nb;                 // kept placeholders included (they are drawn); the caption subtracts them
        // Overflow: the last visible slot gives way to the round "+N" chip, so the chip always sits inside the panel
        // (a full last row + the chip would run past the right edge).
        int cap = _tilesPerRow * _rowsVisible;
        _tileCount = nb <= cap ? nb : Math.Max(0, cap - 1);
    }

    private void Put(Where where, in TrackedTile t, ref int nb, ref int nf)
    {
        if (where == Where.Floating) _floatBuf[nf++] = t;
        else _tiles[nb++] = t;
    }

    // A skill is "hidden" (Show hidden items filters it from Show all) when its SkillTable row has no name or no icon.
    // Before the table loads nothing counts as hidden (the old bar had no such filter for cooldowns).
    // Transformation skills (EffectText.IsSkillRowHidden) count as shown though they are not in the mapping's Named set.
    private bool SkillHidden(int baseId) => _stBaseLoaded && !_stShownSet.Contains(baseId);

    // Classify a debuff entry as an imagine lockout (live source skill, BuffTable.SkillId, then the curated lockout
    // map) — the same decision CombatMeter's ResolveDebuffIcon makes. See DebuffAttribution.
    private DebuffAttribution.Result ClassifyDebuff(BuffTrackEntry entry) =>
        _attr.Classify(entry.BuffBaseId, entry.SkillId);

    // Tiles that FULLY fit across: n·50 + (n−1)·6 ≤ width − 24 (0.5 px slack for float rects). Never clips a tile.
    private int ComputeTilesPerRow()
    {
        float inner = BarWidth - ChromePad * 2f;
        if (inner <= 0f) return MaxTiles / MaxRows;
        return Math.Min(MaxTiles / MaxRows, Math.Max(1, (int)((inner + TileHGap + 0.5f) / (TileW + TileHGap))));
    }

    // Rows that FULLY fit down: BarHeightFor(r) ≤ height — a row appears only once the window is tall enough for all
    // of it (the window's min/max are exactly 1 and 3 rows, so this is 1..3).
    private int ComputeRowsVisible()
    {
        float h = BarHeight;
        if (h <= 0f) return 1;
        float avail = h - (ChromePad * 2f + CaptionH + TileVGap) + TileVGap + 0.5f;
        return Math.Min(MaxRows, Math.Max(1, (int)(avail / (TileHNow + TileVGap))));
    }

    // A buff/debuff tile's sample: -1 = permanent (Duration 0), else SnapRemain (remaining at SnapTick).
    private static float BuffSample(BuffTrackEntry e) => e.Duration == 0 ? -1f : (e.SnapRemain < 0f ? 0f : e.SnapRemain);

    // Live cooldown id → the skill id its tile (and its tick) uses: the SAME mapping as the stale-id conversion
    // (SelectionNormalizer.MapSkill — the id the Skills list shows, else id/100, else a hidden SkillTable row, else 0), so a
    // Furious Hammer cooldown reported as 392301 matches the tick on 3923. The game's own name lookup is NOT the test: it
    // answers with a name for sub-ids like 392301 (that kept it as its own skill, in game 2026-11-13).
    // Until the table is loaded (world entry; Plugin.Normalize.cs loads it eagerly) the old named-row guess stands in, and
    // is never memoised; list results are memoised until the next table load (which clears the memo).
    private readonly Dictionary<int, int> _baseSkillMemo = new();
    private int ResolveNamedBaseSkill(int cdId)
    {
        if (_baseSkillMemo.TryGetValue(cdId, out var cached)) return cached;
        if (_stBaseLoaded)
        {
            int m = SelectionNormalizer.MapSkill(cdId, _stListSet, _stAllSet);
            _baseSkillMemo[cdId] = m;
            return m;
        }
        var combat = _services.GameData.Combat;
        if (combat.GetSkill(cdId) is { Name.Length: > 0 }) return cdId;
        int b = cdId / 100;
        return b > 0 && combat.GetSkill(b) is { Name.Length: > 0 } ? b : 0;
    }

    // "Keep showing" rows first, pinned in list order (Plugin.Kept.cs KeptRank — so a kept tile never moves when it
    // starts or ends), then everything else in arrival order.
    private sealed class TileComparer : IComparer<TrackedTile>
    {
        private readonly Plugin _p;
        internal TileComparer(Plugin p) => _p = p;
        public int Compare(TrackedTile a, TrackedTile b)
        {
            int ra = _p.KeptRank(a), rb = _p.KeptRank(b);
            if (ra != rb) return ra.CompareTo(rb);
            _p._arrivalOrder.TryGetValue((a.Kind, a.Id), out int oa);
            _p._arrivalOrder.TryGetValue((b.Kind, b.Id), out int ob);
            return oa.CompareTo(ob);
        }
    }
}
