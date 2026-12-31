using System;
using System.Collections.Generic;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// The Always-show list's data: every SkillTable / BuffTable row (hidden ones included, tagged — 2.5.0), loaded by the
// sliced jobs in Plugin.Settings.TableLoad.cs, plus the per-kind search filter and the "Hidden" list filter (Plugin.Settings.Show.cs).
// Picked rows float to the top.
public sealed partial class Plugin
{
    // ≥ the rows the two-column window's ≈426 px list can show at once (15.2 → up to 17 partly visible) + 1 margin row.
    private const int SettingsPoolSize = 18;

    // ── Skills tab raw + filtered data ────────────────────────────────────────
    private int[]    _stIds       = Array.Empty<int>();   // every SkillTable row (id > 0)
    private string[] _stNames     = Array.Empty<string>();   // display labels (EffectText.ResolveSkillLabel)
    private string[] _stGameNames = Array.Empty<string>();   // raw game names, for RelabelSkills on IGameText.Ready
    private string[] _stDescs     = Array.Empty<string>();
    private bool[]   _stHidden    = Array.Empty<bool>();  // no name or no icon → the "hidden" tag
    private int      _stCount     = 0;
    private bool     _stBaseLoaded;
    private bool     _skillTabDirty;                      // a fresh load: re-filter + re-sync once (AfterSkillLoad)
    // Id sets for SelectionNormalizer.MapSkill (the bar's resolution + the stale-id conversion): the NAMED rows (the
    // pre-2.5.0 "listed" set) and every SkillTable row. Replaced per load.
    private HashSet<int> _stListSet = new();
    private HashSet<int> _stShownSet = new();   // not-hidden rows incl. transformation skills (SkillHidden)
    private HashSet<int> _stAllSet  = new();
    private int[]    _stFiltIds   = Array.Empty<int>();
    private string[] _stFiltNames = Array.Empty<string>();
    private string[] _stFiltDescs = Array.Empty<string>();
    private bool[]   _stFiltHidden = Array.Empty<bool>();
    private int      _stFiltCount = 0;
    private string   _stFilter    = "";
    private int      _stOffset    = 0;
    private readonly UvRect[] _stUv = new UvRect[SettingsPoolSize];

    // ── Debuffs tab raw + filtered data ──────────────────────────────────────
    // Rows are GROUPED by display Name: _dtIds/_dtNames/_dtDescs hold one representative per group (first-seen
    // member), _dtMembers holds every id sharing that Name. Selection stays per-id (a toggle writes all members).
    private int[]    _dtIds       = Array.Empty<int>();     // representative id per group (icon + tooltip)
    private string[] _dtNames     = Array.Empty<string>();
    private string[] _dtDescs     = Array.Empty<string>();
    private int[][]  _dtMembers   = Array.Empty<int[]>();   // all ids sharing each group's Name
    private bool[]   _dtHidden    = Array.Empty<bool>();
    private int      _dtCount     = 0;
    private int[]    _dtFiltIds   = Array.Empty<int>();
    private string[] _dtFiltNames = Array.Empty<string>();
    private string[] _dtFiltDescs = Array.Empty<string>();
    private int[][]  _dtFiltMembers = Array.Empty<int[]>();
    private bool[]   _dtFiltHidden = Array.Empty<bool>();
    private int      _dtFiltCount = 0;
    private string   _dtFilter    = "";
    private int      _dtOffset    = 0;
    private readonly UvRect[] _dtUv = new UvRect[SettingsPoolSize];

    // ── Buffs tab raw + filtered data ─────────────────────────────────────────
    // Grouped by display Name — see the Debuffs block above.
    private int[]    _btIds       = Array.Empty<int>();     // representative id per group
    private string[] _btNames     = Array.Empty<string>();
    private string[] _btDescs     = Array.Empty<string>();
    private int[][]  _btMembers   = Array.Empty<int[]>();   // all ids sharing each group's Name
    private bool[]   _btHidden    = Array.Empty<bool>();
    private int      _btCount     = 0;
    private int[]    _btFiltIds   = Array.Empty<int>();
    private string[] _btFiltNames = Array.Empty<string>();
    private string[] _btFiltDescs = Array.Empty<string>();
    private int[][]  _btFiltMembers = Array.Empty<int[]>();
    private bool[]   _btFiltHidden = Array.Empty<bool>();
    private int      _btFiltCount = 0;
    private string   _btFilter    = "";
    private int      _btOffset    = 0;
    private readonly UvRect[] _btUv = new UvRect[SettingsPoolSize];
    private bool     _buffTabLoaded = false;
    // Every BuffTable row id (debuffs and buffs, unfiltered — hidden effects included): the stale-id conversion keeps a
    // saved tick that is in no listed group but still a real effect (SelectionNormalizer.Groups). Replaced on each load.
    private HashSet<int> _buffAllSet = new();

    // ── Lazy loaders (idempotent: called from VirtualListElement Count func) ──
    // Both finish any in-flight sliced walk synchronously (Plugin.Settings.TableLoad.cs): the caller needs the rows now.

    private void EnsureSkillTabLoaded()
    {
        if (!_stBaseLoaded) StepSkillLoad(Unbounded);
        AfterSkillLoad();
    }

    // The filter and the Floating set, once after a load.
    private void AfterSkillLoad()
    {
        if (_stBaseLoaded && _skillTabDirty) { _skillTabDirty = false; ApplySkillTabFilter(_stFilter); OnTrackedChanged(); }
    }

    private void EnsureBuffTabLoaded()
    {
        if (!_buffTabLoaded) StepBuffLoad(Unbounded);   // publishes, re-syncs the Floating set and re-applies the filters
    }

    // ── Filters ───────────────────────────────────────────────────────────────
    private static readonly int[][] NoMembers = Array.Empty<int[]>();

    private void ApplySkillTabFilter(string text)
    {
        _stFilter = text; _stOffset = 0;
        _selVersion++; _selScrollReset = true;   // re-sorted rows: slot caches + counts recompute, list back to the top
        SettingsFilter(text, _stIds, _stNames, _stDescs, null, _stHidden, _stCount, _selection.IsCooldownTracked, _listShowHidden,
            out _stFiltIds, out _stFiltNames, out _stFiltDescs, out _, out _stFiltHidden, out _stFiltCount);
    }

    private void ApplyDebuffTabFilter(string text)
    {
        _dtFilter = text; _dtOffset = 0;
        _selVersion++; _selScrollReset = true;
        SettingsFilter(text, _dtIds, _dtNames, _dtDescs, _dtMembers, _dtHidden, _dtCount, _isDebuffTrackedFn ??= _selection.IsDebuffTracked,
            _listShowHidden,
            out _dtFiltIds, out _dtFiltNames, out _dtFiltDescs, out _dtFiltMembers, out _dtFiltHidden, out _dtFiltCount);
    }

    private void ApplyBuffTabFilter(string text)
    {
        _btFilter = text; _btOffset = 0;
        _selVersion++; _selScrollReset = true;
        SettingsFilter(text, _btIds, _btNames, _btDescs, _btMembers, _btHidden, _btCount, _isBuffTrackedFn ??= IsBuffTrackedOrGrouped,
            _listShowHidden,
            out _btFiltIds, out _btFiltNames, out _btFiltDescs, out _btFiltMembers, out _btFiltHidden, out _btFiltCount);
    }

    // Search (case-insensitive "contains") + a stable sort that floats picked rows to the top. Skills pass no members
    // (a row = its id); debuffs / buffs pass their name groups (a row is picked only when EVERY member is).
    // `showHidden` = the list's "Hidden" chip (owner 2026-12-25): off drops the rows tagged hidden EXCEPT picked ones (a
    // pick must stay reachable to untick it); on lists everything. List-only: counts, the bar and picks never read it.
    // Internal for the unit tests (tests/…/ListFilterTests.cs).
    internal static void SettingsFilter(string text, int[] srcIds, string[] srcNames, string[] srcDescs, int[][]? srcMembers,
        bool[] srcHidden, int srcCount, Func<int, bool> isTracked, bool showHidden,
        out int[] ids, out string[] names, out string[] descs, out int[][] members, out bool[] hidden, out int count)
    {
        var q = text?.Trim() ?? "";
        // An all-digit query ALSO matches ids by prefix (approved 2026-12-29: "250" lists Lucy's 2501-2507); a group
        // matches when ANY member id does. Parsed once per filter run, then compared arithmetically (no per-row string).
        bool idQuery = TryParseIdQuery(q, out long qv);
        var top = new List<int>(); var rest = new List<int>();
        for (int i = 0; i < srcCount; i++)
        {
            if (q.Length > 0 && srcNames[i].IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                && !(idQuery && RowIdMatches(srcIds[i], srcMembers?[i], qv, q.Length))) continue;
            bool picked = srcMembers != null ? GroupAllTracked(srcMembers[i], isTracked) : isTracked(srcIds[i]);
            if (!showHidden && !picked && i < srcHidden.Length && srcHidden[i]) continue;
            (picked ? top : rest).Add(i);
        }
        top.AddRange(rest);
        count = top.Count;
        ids = new int[count]; names = new string[count]; descs = new string[count]; hidden = new bool[count];
        members = srcMembers != null ? new int[count][] : NoMembers;
        for (int r = 0; r < count; r++)
        {
            int i = top[r];
            ids[r] = srcIds[i]; names[r] = srcNames[i]; descs[r] = srcDescs[i];
            hidden[r] = i < srcHidden.Length && srcHidden[i];
            if (srcMembers != null) members[r] = srcMembers[i];
        }
    }

    // "250" → 250 with 3 digits. Not an id query: empty, any non-digit, a leading 0 (no id starts with 0), or more digits
    // than an int can hold.
    private static bool TryParseIdQuery(string q, out long value)
    {
        value = 0;
        if (q.Length == 0 || q.Length > 10 || q[0] == '0') return false;
        foreach (char c in q)
        {
            if (c < '0' || c > '9') return false;
            value = value * 10 + (c - '0');
        }
        return true;
    }

    private static bool RowIdMatches(int id, int[]? members, long qv, int qLen)
    {
        if (members == null) return IdHasPrefix(id, qv, qLen);
        foreach (int m in members) if (IdHasPrefix(m, qv, qLen)) return true;
        return false;
    }

    // Do the decimal digits of `id` start with the qLen-digit number qv? (2505, 250, 3 → true; 250, 2505, 4 → false)
    private static bool IdHasPrefix(int id, long qv, int qLen)
    {
        if (id <= 0) return false;
        long v = id;
        int digits = 1;
        for (long t = v; t >= 10; t /= 10) digits++;
        if (digits < qLen) return false;
        for (int d = digits; d > qLen; d--) v /= 10;
        return v == qv;
    }

    // A group is "tracked" (toggle ON) only when every member id is tracked. A partially-tracked group — only
    // reachable from a pre-existing per-id config — reads OFF, so one tap then selects the whole group.
    private static bool GroupAllTracked(int[] members, Func<int, bool> isTracked)
    {
        if (members.Length == 0) return false;
        for (int i = 0; i < members.Length; i++) if (!isTracked(members[i])) return false;
        return true;
    }

    // Collapses per-id buff/debuff rows into Name-groups in first-seen order. The first row of a Name becomes the
    // group's representative (id + desc, used for the icon and click-tooltip); later rows just add their id. Hidden rows
    // are keyed apart ("\u0001" + label), so a hidden variant never joins a normal row of the same name.
    private sealed class BuffGroupAccumulator
    {
        private readonly Dictionary<string, int> _index = new();   // key → group slot
        private readonly List<int>       _ids   = new();           // representative id per group
        private readonly List<string>    _names = new();
        private readonly List<string>    _descs = new();           // representative desc per group
        private readonly List<bool>      _hidden = new();
        private readonly List<List<int>> _members = new();         // all ids sharing the Name

        public void Add(string name, int id, string desc, bool hidden)
        {
            string key = hidden ? "\u0001" + name : name;
            if (_index.TryGetValue(key, out int gi)) { _members[gi].Add(id); return; }
            _index[key] = _ids.Count;
            _ids.Add(id); _names.Add(name); _descs.Add(desc); _hidden.Add(hidden); _members.Add(new List<int> { id });
        }

        public void Export(out int[] ids, out string[] names, out string[] descs, out int[][] members, out bool[] hidden, out int count)
        {
            ids = _ids.ToArray(); names = _names.ToArray(); descs = _descs.ToArray(); hidden = _hidden.ToArray();
            var m = new int[_members.Count][];
            for (int i = 0; i < _members.Count; i++) m[i] = _members[i].ToArray();
            members = m; count = _ids.Count;
        }
    }
}
