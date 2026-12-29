using System;
using System.Collections.Generic;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// The ALWAYS SHOW list's "Hidden" chip (owner 2026-12-25): Off lists no hidden row unless it is picked; On lists every
// row. Search applies on top; picked rows still float to the top.
public class ListFilterTests
{
    // Rows: 1 normal, 2 hidden + picked, 3 hidden, 4 normal + picked.
    private static readonly int[]    Ids    = { 1, 2, 3, 4 };
    private static readonly string[] Names  = { "Alpha", "Bravo hidden", "Charlie hidden", "Delta" };
    private static readonly string[] Descs  = { "", "", "", "" };
    private static readonly bool[]   Hidden = { false, true, true, false };
    private static readonly HashSet<int> Picked = new() { 2, 4 };

    private static int[] Run(string q, bool showHidden, int[][]? members = null)
    {
        Plugin.SettingsFilter(q, Ids, Names, Descs, members, Hidden, Ids.Length, Picked.Contains, showHidden,
            out var ids, out _, out _, out _, out var hidden, out int count);
        Assert.Equal(count, ids.Length);
        for (int i = 0; i < count; i++) Assert.Equal(Hidden[Array.IndexOf(Ids, ids[i])], hidden[i]);   // tag carried
        return ids;
    }

    [Fact]
    public void Off_KeepsPickedHidden_DropsUnpickedHidden()
        => Assert.Equal(new[] { 2, 4, 1 }, Run("", showHidden: false));   // 3 (hidden, unpicked) gone; picked on top

    [Fact]
    public void On_ListsEverything()
        => Assert.Equal(new[] { 2, 4, 1, 3 }, Run("", showHidden: true));

    [Fact]
    public void Search_AppliesOnTopOfTheFilter()
    {
        Assert.Equal(new[] { 2 }, Run("hidden", showHidden: false));
        Assert.Equal(new[] { 2, 3 }, Run("hidden", showHidden: true));
    }

    // ── id search (approved 2026-12-29): an all-digit query also matches ids by PREFIX; groups match on any member ──
    private static readonly int[]    SkIds   = { 2501, 2505, 250, 1250, 25 };
    private static readonly string[] SkNames = { "Basic Attack I (Lucy)", "Celestial Guardian (Lucy)", "Short", "Other", "Tiny" };

    private static int[] RunIds(string q, int[] ids, string[] names, int[][]? members = null)
    {
        var none = new bool[ids.Length];
        Plugin.SettingsFilter(q, ids, names, new string[ids.Length], members, none, ids.Length, _ => false, true,
            out var outIds, out _, out _, out _, out _, out _);
        return outIds;
    }

    [Fact]
    public void IdQuery_MatchesIdPrefix()
    {
        Assert.Equal(new[] { 2501, 2505, 250 }, RunIds("250", SkIds, SkNames));   // not 1250 (contains, not prefix), not 25
        Assert.Equal(new[] { 2505 }, RunIds("2505", SkIds, SkNames));
        Assert.Empty(RunIds("25051", SkIds, SkNames));                            // longer than every id
        Assert.Equal(new[] { 2501, 2505, 250, 25 }, RunIds(" 25 ", SkIds, SkNames));   // trimmed like the name search
    }

    [Fact]
    public void IdQuery_LeadingZeroOrOverlongNeverMatchesAnId()
    {
        Assert.Empty(RunIds("0250", SkIds, SkNames));
        Assert.Empty(RunIds("25012345678901", SkIds, SkNames));
    }

    [Fact]
    public void IdQuery_GroupMatchesOnAnyMember()
    {
        int[] reps = { 55226, 2110 };
        string[] names = { "Physical Immunity", "Abundance" };
        var members = new[] { new[] { 55226, 55227 }, new[] { 2110, 552, 2112 } };
        Assert.Equal(new[] { 55226 }, RunIds("55227", reps, names, members));       // a non-representative member
        Assert.Equal(new[] { 55226, 2110 }, RunIds("552", reps, names, members));   // 2110's member 552
        Assert.Empty(RunIds("2111", reps, names, members));
    }

    [Fact]
    public void MixedQuery_IsNameOnly_AndDigitsStillMatchNames()
    {
        string[] names = { "Lucy 250 combo", "Plain", "Other" };
        int[] ids = { 1, 2500, 3 };
        Assert.Empty(RunIds("Lucy 2500", ids, names));                         // not all digits → no id match
        Assert.Equal(new[] { 1 }, RunIds("lucy 250", ids, names));             // name contains, case-insensitive
        Assert.Equal(new[] { 1, 2500 }, RunIds("250", ids, names));            // name "…250…" OR id prefix
    }

    [Fact]
    public void Groups_PickedOnlyWhenEveryMemberIs()
    {
        // Row 3's group {3, 2}: 3 is not picked → the group is unpicked → hidden + Off = dropped.
        var members = new[] { new[] { 1 }, new[] { 2 }, new[] { 3, 2 }, new[] { 4 } };
        Assert.Equal(new[] { 2, 4, 1 }, Run("", showHidden: false, members));
    }
}
