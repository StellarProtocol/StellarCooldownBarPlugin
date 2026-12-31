using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// Time-sliced picker table loads (Plugin-Performance-Rules.md §1 "long jobs → time-slice"). The SkillTable walk is ~4.9k
// reflected rows and the BuffTable ~10k: done in one go at world entry they cost a single 11–30 ms plugin tick
// ([Hitch] stellar.cooldownbar, 2026-11-13). Each load is now a resumable job: the eager world-entry load
// (Plugin.Normalize.cs) advances it within a per-tick ms budget and resumes next tick; a caller that needs the table NOW
// (Settings shown, a kind switch, the Hidden-effects toggle) finishes the same job synchronously (deadline = unbounded).
// Nothing is published until a job completes: the plugin fields swap in one step, so the bar's fallback skill mapping
// (Plugin.Seen.cs ResolveNamedBaseSkill — never memoised) stands in until then.
public sealed partial class Plugin
{
    private const long Unbounded = long.MaxValue;

    private SkillTableLoad? _stJob;   // in-flight SkillTable walk, or null
    private BuffTableLoad?  _btJob;   // in-flight BuffTable walk, or null

    // Advance (or start) the skill load until the deadline (Stopwatch timestamp). True = the attempt finished — success
    // publishes and sets _stBaseLoaded; a failed open / empty table leaves it false (the caller retries later).
    private bool StepSkillLoad(long deadline)
    {
        if (_stJob == null)
        {
            var walk = TableWalk.Open("Bokura.SkillTableBase", "SkillTableBase", _services.Log, "SkillTable");
            if (walk == null) return true;
            _stJob = new SkillTableLoad(walk);
        }
        bool done;
        try { done = _stJob.Step(deadline); }
        catch (Exception ex)
        {
            _services.Log.Warning($"[Settings] LoadSkillTable: {ex.InnerException?.Message ?? ex.Message}");
            _stJob = null;
            return true;
        }
        if (!done) return false;
        var j = _stJob; _stJob = null;
        _stIds = j.Ids.ToArray(); _stNames = j.Names.ToArray(); _stGameNames = j.GameNames.ToArray();
        _stDescs = j.Descs.ToArray();
        _stHidden = j.Hidden.ToArray(); _stCount = _stIds.Length;
        _stListSet = j.Named;
        _stShownSet = j.Shown;
        _stAllSet  = j.All;
        _baseSkillMemo.Clear();   // memoised mappings were made against the previous table
        _stBaseLoaded = _stCount > 0;
        _skillTabDirty = true;
        _services.Log.Info($"[Settings] loaded {_stCount} skills ({j.Named.Count} named) in {j.Slices} slices, "
            + $"{j.WorkMs:F1} ms");
        return true;
    }

    // Same contract for the buff table. On success: _buffTabLoaded, the placed set re-syncs, the active filters re-apply.
    private bool StepBuffLoad(long deadline)
    {
        if (_btJob == null)
        {
            var walk = TableWalk.Open("Bokura.BuffTableBase", "BuffTableBase", _services.Log, "BuffTable");
            if (walk == null) return true;
            _btJob = new BuffTableLoad(walk);
        }
        bool done;
        try { done = _btJob.Step(deadline); }
        catch (Exception ex)
        {
            _services.Log.Warning($"[Settings] LoadBuffTable: {ex.InnerException?.Message ?? ex.Message}");
            _btJob = null;
            return true;
        }
        if (!done) return false;
        var j = _btJob; _btJob = null;
        _buffAllSet = j.All;
        j.Debuffs.Export(out _dtIds, out _dtNames, out _dtDescs, out _dtMembers, out _dtHidden, out _dtCount);
        j.Buffs.Export(out _btIds, out _btNames, out _btDescs, out _btMembers, out _btHidden, out _btCount);
        _services.Log.Info($"[Settings] loaded {_dtCount} debuff groups, {_btCount} buff groups in {j.Slices} slices, "
            + $"{j.WorkMs:F1} ms");
        _buffTabLoaded = _dtCount > 0 || _btCount > 0;
        if (_buffTabLoaded) OnTrackedChanged();   // new groups → the placed set re-syncs (Plugin.Placed.cs)
        if (_dtCount > 0) ApplyDebuffTabFilter(_dtFilter);
        if (_btCount > 0) ApplyBuffTabFilter(_btFilter);
        return true;
    }

    // Drop in-flight walks whose rows were read under settings that just changed (Hidden effects, translated labels),
    // or whose world went down mid-walk. The next Ensure / eager tick starts them again.
    private void CancelTableLoads() { _stJob = null; _btJob = null; }

    // IGameText.Ready after the skill table was published: unnamed rows carry "Skill <id>" (the pre-ready fallback).
    // Re-resolve every label in place from the kept raw names — one pass of dictionary lookups, once per session, and
    // cheaper than a new reflected walk; the id sets and hidden flags don't depend on the labels, so they stay. Then
    // re-filter (search matches the new labels) and re-sync the Floating rows (their names come from _stNames).
    private void RelabelSkills()
    {
        for (int i = 0; i < _stCount; i++) _stNames[i] = EffectText.ResolveSkillLabel(_stIds[i], _stGameNames[i]);
        _skillTabDirty = true;
        AfterSkillLoad();
    }

    // ── resumable reflection walk over Bokura.<X>TableBase.GetTable(false).Values ────────────────────────────────────
    private sealed class TableWalk
    {
        private readonly object _enumerator;
        private readonly MethodInfo _moveNext;
        private readonly PropertyInfo _current;
        private PropertyInfo? _kvpValue;   // set when the enumerator yields KeyValuePairs (probed on the first row)
        private bool _probed;

        private TableWalk(object e, MethodInfo next, PropertyInfo cur) { _enumerator = e; _moveNext = next; _current = cur; }

        public static TableWalk? Open(string typeName, string fallbackName, IPluginLog log, string label)
        {
            var t = StellarInterop.FindType(typeName) ?? StellarInterop.FindType(fallbackName);
            if (t == null) { log.Warning($"[Settings] {fallbackName} not found"); return null; }
            MethodInfo? miGet = null;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "GetTable") continue;
                var ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(bool)) { miGet = m; break; }
            }
            if (miGet == null) { log.Warning($"[Settings] {fallbackName}.GetTable not found"); return null; }
            try
            {
                var tbl = miGet.Invoke(null, new object[] { false });
                if (tbl == null) return null;
                var values = tbl.GetType().GetProperty("Values", BindingFlags.Public | BindingFlags.Instance)
                                 ?.GetValue(tbl) ?? tbl;
                var ct = values.GetType();
                var miEnum = ct.GetMethod("GetEnumerator", BindingFlags.Public | BindingFlags.Instance);
                var e = miEnum?.Invoke(values, null);
                if (e == null) return null;
                var et = e.GetType();
                var next = et.GetMethod("MoveNext", BindingFlags.Public | BindingFlags.Instance);
                var cur  = et.GetProperty("Current", BindingFlags.Public | BindingFlags.Instance);
                return next == null || cur == null ? null : new TableWalk(e, next, cur);
            }
            catch (Exception ex)
            {
                log.Warning($"[Settings] Load{label}: {ex.InnerException?.Message ?? ex.Message}");
                return null;
            }
        }

        // Next row (a KeyValuePair unwrapped to its Value); false once the table is exhausted. row may be null.
        public bool TryNext(out object? row)
        {
            row = null;
            if (!(bool)(_moveNext.Invoke(_enumerator, null) ?? false)) return false;
            var item = _current.GetValue(_enumerator);
            if (item == null) return true;
            if (!_probed) { _probed = true; _kvpValue = item.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance); }
            row = _kvpValue != null ? _kvpValue.GetValue(item) : item;
            return true;
        }
    }

    // Shared slice loop: rows until the walk ends (true) or the deadline passes (false, resume next call). The clock is
    // read every 32 rows — one reflected row is a few µs, so a slice overshoots its budget by well under 0.5 ms.
    private abstract class TableLoadJob
    {
        private readonly TableWalk _walk;
        private long _workTicks;
        public int Slices { get; private set; }
        public double WorkMs => _workTicks * 1000.0 / Stopwatch.Frequency;

        protected TableLoadJob(TableWalk walk) { _walk = walk; }

        public bool Step(long deadline)
        {
            long start = Stopwatch.GetTimestamp();
            Slices++;
            try
            {
                for (int n = 1; ; n++)
                {
                    if (!_walk.TryNext(out var row)) return true;
                    if (row != null) Row(row);
                    if ((n & 31) == 0 && deadline != Unbounded && Stopwatch.GetTimestamp() >= deadline) return false;
                }
            }
            finally { _workTicks += Stopwatch.GetTimestamp() - start; }
        }

        protected abstract void Row(object row);
    }

    // 2.5.0: the Always-show list ALWAYS includes hidden rows (tagged "hidden"), so both loads keep every row and record
    // whether it is hidden; "Show hidden items" now only filters the bar's automatic part (Plugin.Seen.cs).
    private sealed class SkillTableLoad : TableLoadJob
    {
        public readonly List<int> Ids = new();
        public readonly List<string> Names = new();       // display label (resolved)
        public readonly List<string> GameNames = new();   // the row's raw game Name ("" = unnamed)
        public readonly List<string> Descs = new();
        public readonly List<bool> Hidden = new();
        public readonly HashSet<int> All = new();
        // Named rows (name AND icon — EffectText.IsSkillRowNamed): the "listed" set of SelectionNormalizer.MapSkill — the
        // mapping keeps its pre-2.5.0 (Hidden effects off) answer, so a 392301 cooldown still lands on 3923 now that
        // hidden rows are listed too. Deliberately WITHOUT the transformation-skill exemption (owner 2026-12-29): listing
        // 2701 there would pull the unrelated hidden row 270101 onto it through the id / 100 step.
        public readonly HashSet<int> Named = new();
        // Not-hidden rows (EffectText.IsSkillRowHidden = Named + the 24 transformation skills): the bar's Show-hidden test.
        public readonly HashSet<int> Shown = new();
        private PropertyInfo? _piId, _piName, _piIcon, _piDesc;
        private bool _bound;

        public SkillTableLoad(TableWalk walk) : base(walk) { }

        protected override void Row(object row)
        {
            if (!_bound)
            {
                _bound = true;
                var rt = row.GetType();
                _piId   = rt.GetProperty("Id",   BindingFlags.Public | BindingFlags.Instance);
                _piName = rt.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
                _piIcon = rt.GetProperty("Icon", BindingFlags.Public | BindingFlags.Instance);
                _piDesc = rt.GetProperty("Desc", BindingFlags.Public | BindingFlags.Instance);
            }
            int id = (int)(_piId?.GetValue(row) ?? 0);
            if (id <= 0) return;
            All.Add(id);   // every row (SelectionNormalizer.MapSkill)
            string name = (string?)(_piName?.GetValue(row)) ?? "";
            string icon = (string?)(_piIcon?.GetValue(row)) ?? "";
            bool hidden = EffectText.IsSkillRowHidden(name, icon);   // + transformation skills count as normal
            if (!hidden) Shown.Add(id);
            if (EffectText.IsSkillRowNamed(name, icon)) Named.Add(id);   // mapping set: the rule before the exemption
            // `hidden` stays decided by the RAW name/icon; only the label changes: an unnamed skill shows its English
            // design name (EffectText.ResolveSkillLabel), else "Skill <id>". The raw name is kept for the re-label on
            // IGameText.Ready (Plugin.cs OnGameTextReady → RelabelSkills).
            string desc = (string?)(_piDesc?.GetValue(row)) ?? "";
            Ids.Add(id); Names.Add(EffectText.ResolveSkillLabel(id, name)); GameNames.Add(name); Descs.Add(desc);
            Hidden.Add(hidden);
        }
    }

    private sealed class BuffTableLoad : TableLoadJob
    {
        // Grouped by display Name (exact match, first-seen order) — hidden and normal rows in SEPARATE groups.
        public readonly BuffGroupAccumulator Debuffs = new();
        public readonly BuffGroupAccumulator Buffs = new();
        public readonly HashSet<int> All = new();
        private PropertyInfo? _piId, _piName, _piIcon, _piType, _piDesc;
        private bool _bound;

        public BuffTableLoad(TableWalk walk) : base(walk) { }

        protected override void Row(object row)
        {
            if (!_bound)
            {
                _bound = true;
                var rt = row.GetType();
                _piId   = rt.GetProperty("Id",       BindingFlags.Public | BindingFlags.Instance);
                _piName = rt.GetProperty("Name",     BindingFlags.Public | BindingFlags.Instance);
                _piIcon = rt.GetProperty("Icon",     BindingFlags.Public | BindingFlags.Instance);
                _piType = rt.GetProperty("BuffType", BindingFlags.Public | BindingFlags.Instance);
                _piDesc = rt.GetProperty("Desc",     BindingFlags.Public | BindingFlags.Instance);
            }
            int id = (int)(_piId?.GetValue(row) ?? 0);
            if (id <= 0) return;
            All.Add(id);
            string gameName = (string?)(_piName?.GetValue(row)) ?? "";
            string icon = (string?)(_piIcon?.GetValue(row)) ?? "";
            // A curated override (EffectText.cs) makes a hidden row a normal one (AlwaysShow), gives it its name, and files
            // it under Buffs whatever its BuffType (AsBuff — placeholder rows default to type 0 "Debuff").
            bool hasOv = EffectText.TryGetOverride(id, out var ov);
            bool hidden = !(hasOv && ov.AlwaysShow) && (string.IsNullOrEmpty(gameName) || string.IsNullOrEmpty(icon));
            string desc = (string?)(_piDesc?.GetValue(row)) ?? "";
            int buffType = (int)(_piType?.GetValue(row) ?? -1);
            // Normal rows: the raw game Name (a curated override name wins), grouped exactly as before 2.5.0, so a group's
            // members — and so its ticked state — are unchanged by the migration. Hidden rows: the resolved label (the
            // English design name) for display AND grouping, so distinct hidden buffs don't collapse into one placeholder
            // blob — in their OWN groups: a hidden variant must not join (and so "untick") a normal group.
            string name = hidden || (hasOv && ov.Name.Length > 0) ? EffectText.ResolveLabel(id, gameName) : gameName;
            bool debuff = buffType == 0 && !(hasOv && ov.AsBuff);
            (debuff ? Debuffs : Buffs).Add(name, id, desc, hidden);
        }
    }
}
