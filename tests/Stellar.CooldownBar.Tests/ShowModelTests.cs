using System.Collections.Generic;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// The 2.5.0 visibility model (approved 2026-12-25): Bar / Floating / Never per picked item, Show all + Show hidden per type
// for the automatic part, and the 50-window Floating cap (over it: Bar for existing configs, refused for new choices).
public class ShowModelTests
{
    // ── not picked: only the automatic part ─────────────────────────────────────────────────────────────────────
    [Theory]
    [InlineData(false, false, false, (int)Where.None)]   // Show all off → nothing automatic
    [InlineData(true, false, false, (int)Where.Bar)]    // Show all on, a normal item
    [InlineData(true,  false, true,  (int)Where.None)]   // a hidden item needs Show hidden
    [InlineData(true,  true,  true,  (int)Where.Bar)]
    [InlineData(false, true,  true,  (int)Where.None)]   // Show hidden alone shows nothing
    public void Unpicked_items_follow_show_all_and_show_hidden(bool showAll, bool showHidden, bool hidden, int want)
        => Assert.Equal((Where)want, ShowRules.Decide(false, ShowOn.Bar, false, showAll, showHidden, hidden));

    // ── picked: ShowOn decides, Show all / Show hidden never matter ─────────────────────────────────────────────
    [Theory]
    [InlineData((int)ShowOn.Bar, true, (int)Where.Bar)]
    [InlineData((int)ShowOn.Floating, true, (int)Where.Floating)]
    [InlineData((int)ShowOn.Floating, false, (int)Where.Bar)]    // over the cap (or not synced yet) → the Bar ("Bar · limit")
    [InlineData((int)ShowOn.Never, true, (int)Where.None)]
    public void Picked_items_follow_show_on(int on, bool placed, int want)
    {
        foreach (bool showAll in new[] { false, true })
        foreach (bool showHidden in new[] { false, true })
            Assert.Equal((Where)want, ShowRules.Decide(true, (ShowOn)on, placed, showAll, showHidden, hidden: false));
    }

    [Fact]
    public void A_picked_hidden_item_always_shows_even_with_show_hidden_off()
    {
        Assert.Equal(Where.Bar, ShowRules.Decide(true, ShowOn.Bar, false, showAll: false, showHidden: false, hidden: true));
        Assert.Equal(Where.Floating, ShowRules.Decide(true, ShowOn.Floating, true, showAll: true, showHidden: false, hidden: true));
    }

    [Fact]
    public void Never_hides_an_item_even_when_show_all_and_show_hidden_are_on()
        => Assert.Equal(Where.None, ShowRules.Decide(true, ShowOn.Never, false, showAll: true, showHidden: true, hidden: true));

    // ── Floating cap ─────────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Floating_cap_places_50_and_sends_the_rest_to_the_bar()
    {
        Assert.Equal(50, ShowRules.MaxFloating);
        var wanted = new List<long>();
        for (int i = 1; i <= 53; i++) wanted.Add(ShowRules.Key(TileKind.Buff, i));
        var placed = ShowRules.PlaceFloating(wanted, new List<long>(), ShowRules.MaxFloating, out var over);
        Assert.Equal(50, placed.Count);
        Assert.Equal(new[] { wanted[50], wanted[51], wanted[52] }, over);
        // Each over-cap item (an existing config past the cap) then shows on the Bar.
        Assert.Equal(Where.Bar, ShowRules.Decide(true, ShowOn.Floating, floatingPlaced: false, false, false, false));
    }

    // The 51st item can't be made Floating: the Item window refuses (and warns) instead of a silent Bar fallback.
    [Theory]
    [InlineData(0,  false, false)]
    [InlineData(49, false, false)]   // the 50th still fits
    [InlineData(50, false, true)]    // the 51st is refused
    [InlineData(50, true,  false)]   // one of the 50 keeps (or re-picks) Floating
    [InlineData(53, false, true)]    // a config already past the cap
    [InlineData(53, true,  false)]
    public void Floating_full_gates_only_items_without_a_window(int placedCount, bool itemPlaced, bool full)
        => Assert.Equal(full, ShowRules.FloatingFull(placedCount, itemPlaced));

    [Fact]
    public void Floating_placement_is_stable_already_placed_rows_keep_their_window()
    {
        long a = ShowRules.Key(TileKind.Cooldown, 1), b = ShowRules.Key(TileKind.Debuff, 2), c = ShowRules.Key(TileKind.Buff, 3);
        var placed = ShowRules.PlaceFloating(new[] { a, b, c }, new[] { c, b }, 2, out var over);
        Assert.Equal(new[] { c, b }, placed);   // the persisted order wins over list order
        Assert.Equal(new[] { a }, over);
    }

    // ── item settings ────────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Item_settings_pack_round_trip_and_bad_values_fall_back()
    {
        var c = new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 150);
        Assert.Equal(c, ItemCfg.Unpack(c.Pack()));
        Assert.Equal(ItemCfg.Default, ItemCfg.Unpack(0));
        Assert.Equal(new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0), ItemCfg.Unpack(0xF | (0xF << 4) | (123 << 8)));
    }

    // "When not active: Keep showing" (approved 2026-12-29): bit 20, so every older save reads Keep = false (Hide).
    [Fact]
    public void Keep_packs_in_bit_20_and_older_values_read_as_hide()
    {
        var c = new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 150, TileNames.On, Keep: true);
        Assert.Equal(c, ItemCfg.Unpack(c.Pack()));
        Assert.Equal(1 << 20, new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0, Keep: true).Pack());
        Assert.False(ItemCfg.Unpack(new ItemCfg(ShowOn.Floating, FloatStyle.Tile, 125, TileNames.Off).Pack()).Keep);
        Assert.False(new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0, Keep: true).IsDefault);   // so it is stored
        Assert.False(ItemCfg.Unpack(2 << 20).Keep);   // an unknown future value falls back to Hide
    }

    [Fact]
    public void KeepsShown_only_when_shown_somewhere()
    {
        Assert.True(new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0, Keep: true).KeepsShown);
        Assert.True(new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 0, Keep: true).KeepsShown);
        Assert.False(new ItemCfg(ShowOn.Never, FloatStyle.Tile, 0, Keep: true).KeepsShown);
        Assert.False(ItemCfg.Default.KeepsShown);
    }

    [Fact]
    public void Keep_round_trips_through_the_profile()
    {
        var p = CooldownBarProfile.NewInstall();
        p.Selection.SetCooldown(2505, true);
        p.Selection.SetItem(TileKind.Cooldown, 2505, new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0, Keep: true));
        var cfg = new TestConfig();
        p.Write(cfg, CooldownBarProfile.Prefix(1));
        Assert.True(CooldownBarProfile.Load(cfg, CooldownBarProfile.Prefix(1)).Selection.Item(TileKind.Cooldown, 2505).Keep);
        Assert.True(p.Clone().Selection.Item(TileKind.Cooldown, 2505).Keep);   // "New → Copy of …"
    }

    [Fact]
    public void Unticking_forgets_the_item_settings()
    {
        var sel = new CooldownBarSelection();
        sel.SetBuff(7, true);
        sel.SetItem(TileKind.Buff, 7, new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 125));
        sel.SetBuff(7, false);
        sel.SetBuff(7, true);
        Assert.Equal(ItemCfg.Default, sel.Item(TileKind.Buff, 7));
        sel.SetDebuff(8, true);
        sel.SetItem(TileKind.Debuff, 8, new ItemCfg(ShowOn.Never, FloatStyle.Tile, 0));
        sel.SetDebuff(8, false);
        Assert.False(sel.HasItem(TileKind.Debuff, 8));
    }

    [Fact]
    public void A_buff_picked_through_its_name_group_reads_the_representatives_settings()
    {
        var names = new Dictionary<int, string> { [10] = "Potion", [11] = "Potion", [12] = "Other" };
        string Raw(int id) => names.TryGetValue(id, out var n) ? n : "";
        var sel = new CooldownBarSelection();
        sel.SetBuff(10, true);
        sel.SetBuffGroup(10, "Potion", true, Raw);
        sel.SetItem(TileKind.Buff, 10, new ItemCfg(ShowOn.Floating, FloatStyle.Tile, 0));
        Assert.Equal(ShowOn.Floating, sel.BuffItem(11, "Potion", Raw).ShowOn);   // a new season's member
        Assert.Equal(ShowOn.Bar, sel.BuffItem(12, "Other", Raw).ShowOn);
    }
}
