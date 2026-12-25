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

    [Fact]
    public void Groups_PickedOnlyWhenEveryMemberIs()
    {
        // Row 3's group {3, 2}: 3 is not picked → the group is unpicked → hidden + Off = dropped.
        var members = new[] { new[] { 1 }, new[] { 2 }, new[] { 3, 2 }, new[] { 4 } };
        Assert.Equal(new[] { 2, 4, 1 }, Run("", showHidden: false, members));
    }
}
