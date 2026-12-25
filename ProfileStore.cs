using System;
using System.Collections.Generic;
using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

/// <summary>
/// The profile list (approved 2026-12-25, "Profiles" in <c>_scratch\prototypes\cooldownbar-showall-floating-APPROVED.md</c>):
/// ids + names, and which profile each character last used ("remember per character", key = the game's char id, which
/// survives a rename). Profile 0 is "Default": always there, can't be deleted, can be renamed (an empty stored name =
/// the localized "Default"). One profile can serve many characters; an unknown character gets Default. Each profile's
/// settings live under its own key prefix (CooldownBarProfile.Prefix); deleting one removes its keys. Unity-free — tested.
/// </summary>
internal sealed class ProfileStore
{
    public const int DefaultId = 0;
    public const int MaxNameLength = 24;
    private const string IdsKey = "prof.ids", NamesKey = "prof.names", NextKey = "prof.next", LastKey = "prof.last";
    private const string CharKeysKey = "prof.char.keys", CharValsKey = "prof.char.vals";

    private readonly IConfigSection _cfg;
    private readonly List<int> _ids = new();
    private readonly List<string> _names = new();
    private readonly Dictionary<long, int> _byChar = new();
    private int _next;

    private ProfileStore(IConfigSection cfg) => _cfg = cfg;

    /// <summary>Opens the list; the first 2.5.0 start migrates the old settings into profile 0 (CooldownBarProfile.Migration.cs).
    /// <paramref name="active"/> = the profile used last (Default when it is gone), already loaded.</summary>
    public static ProfileStore Open(IConfigSection cfg, out CooldownBarProfile active, out int activeId)
    {
        var s = new ProfileStore(cfg);
        var p0 = CooldownBarProfile.LoadOrMigrate(cfg);
        var ids = cfg.Get<int[]?>(IdsKey, null) ?? new[] { DefaultId };
        var names = cfg.Get<string[]?>(NamesKey, null) ?? Array.Empty<string>();
        for (int i = 0; i < ids.Length; i++)
        {
            if (s._ids.Contains(ids[i])) continue;
            s._ids.Add(ids[i]);
            s._names.Add(i < names.Length ? names[i] ?? string.Empty : string.Empty);
        }
        if (!s._ids.Contains(DefaultId)) { s._ids.Insert(0, DefaultId); s._names.Insert(0, string.Empty); }
        s._next = Math.Max(cfg.Get(NextKey, 1), MaxId(s._ids) + 1);
        var ck = cfg.Get(CharKeysKey, Array.Empty<long>()) ?? Array.Empty<long>();
        var cv = cfg.Get(CharValsKey, Array.Empty<int>()) ?? Array.Empty<int>();
        for (int i = 0; i < ck.Length && i < cv.Length; i++) if (ck[i] != 0 && s.Exists(cv[i])) s._byChar[ck[i]] = cv[i];
        activeId = cfg.Get(LastKey, DefaultId);
        if (!s.Exists(activeId)) activeId = DefaultId;
        active = activeId == DefaultId ? p0 : s.Load(activeId);
        return s;
    }

    private static int MaxId(List<int> ids) { int m = 0; foreach (var i in ids) m = Math.Max(m, i); return m; }

    public IReadOnlyList<int> Ids => _ids;
    public int Count => _ids.Count;
    public bool Exists(int id) => _ids.Contains(id);

    /// <summary>The stored name ("" = Default not renamed: show the localized "Default").</summary>
    public string NameOf(int id) { int i = _ids.IndexOf(id); return i >= 0 ? _names[i] : string.Empty; }

    public CooldownBarProfile Load(int id) => CooldownBarProfile.Load(_cfg, CooldownBarProfile.Prefix(id));

    /// <summary>Trimmed, length-capped name; null when it is empty.</summary>
    public static string? CleanName(string? name)
    {
        var n = (name ?? string.Empty).Trim();
        if (n.Length == 0) return null;
        return n.Length > MaxNameLength ? n.Substring(0, MaxNameLength) : n;
    }

    /// <summary>Another profile already has this name (case-insensitive). <paramref name="defaultName"/> = the localized
    /// "Default", so an unrenamed Default also blocks it.</summary>
    public bool NameTaken(string name, int exceptId, string defaultName)
    {
        for (int i = 0; i < _ids.Count; i++)
        {
            if (_ids[i] == exceptId) continue;
            string n = _names[i].Length == 0 && _ids[i] == DefaultId ? defaultName : _names[i];
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>A new profile with <paramref name="settings"/> (a copy of the current one, or new-install defaults).
    /// Returns its id; one save.</summary>
    public int Create(string name, CooldownBarProfile settings)
    {
        int id = _next++;
        settings.Write(_cfg, CooldownBarProfile.Prefix(id));
        _ids.Add(id);
        _names.Add(CleanName(name) ?? string.Empty);
        WriteIndex();
        _cfg.Save();
        return id;
    }

    public bool Rename(int id, string name)
    {
        int i = _ids.IndexOf(id);
        var n = CleanName(name);
        if (i < 0 || n == null) return false;
        _names[i] = n;
        WriteIndex();
        _cfg.Save();
        return true;
    }

    /// <summary>Deletes a profile (never Default): its keys go, and every character that used it goes back to Default.</summary>
    public bool Delete(int id)
    {
        int i = _ids.IndexOf(id);
        if (id == DefaultId || i < 0) return false;
        _ids.RemoveAt(i);
        _names.RemoveAt(i);
        var drop = new List<long>();
        foreach (var kv in _byChar) if (kv.Value == id) drop.Add(kv.Key);
        foreach (var k in drop) _byChar.Remove(k);
        _cfg.RemoveByPrefix(CooldownBarProfile.Prefix(id));
        if (_cfg.Get(LastKey, DefaultId) == id) _cfg.Set(LastKey, DefaultId);
        WriteIndex();
        _cfg.Save();
        return true;
    }

    /// <summary>The profile <paramref name="charId"/> used last; Default for an unknown (or 0) character.</summary>
    public int ProfileFor(long charId) => charId != 0 && _byChar.TryGetValue(charId, out int id) && Exists(id) ? id : DefaultId;

    /// <summary>How many characters remember profile <paramref name="id"/>.</summary>
    public int CharCount(int id) { int n = 0; foreach (var v in _byChar.Values) if (v == id) n++; return n; }

    /// <summary>True when <paramref name="charId"/> is remembered as using <paramref name="id"/> (so it is one of <see cref="CharCount"/>).</summary>
    public bool Remembers(long charId, int id) => charId != 0 && _byChar.TryGetValue(charId, out int cur) && cur == id;

    /// <summary>Records that <paramref name="charId"/> uses <paramref name="id"/> (and that it is the last active one).
    /// Saves only on a change.</summary>
    public void Remember(long charId, int id)
    {
        bool changed = false;
        if (charId != 0 && (!_byChar.TryGetValue(charId, out int cur) || cur != id)) { _byChar[charId] = id; changed = true; }
        if (_cfg.Get(LastKey, DefaultId) != id) { _cfg.Set(LastKey, id); changed = true; }
        if (!changed) return;
        WriteIndex();
        _cfg.Save();
    }

    private void WriteIndex()
    {
        _cfg.Set(IdsKey, _ids.ToArray());
        _cfg.Set(NamesKey, _names.ToArray());
        _cfg.Set(NextKey, _next);
        var keys = new long[_byChar.Count];
        var vals = new int[_byChar.Count];
        int i = 0;
        foreach (var kv in _byChar) { keys[i] = kv.Key; vals[i] = kv.Value; i++; }
        _cfg.Set(CharKeysKey, keys);
        _cfg.Set(CharValsKey, vals);
    }
}
