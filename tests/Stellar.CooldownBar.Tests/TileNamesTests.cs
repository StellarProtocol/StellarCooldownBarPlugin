using Xunit;

namespace Stellar.CooldownBar.Tests;

// "Show names on tiles" (owner 2026-12-25): the DISPLAY switch decides for the Bar's tiles and is the default for
// Floating Tiles; a Floating Tile's own On / Off wins.
public class TileNamesTests
{
    [Theory]
    [InlineData((int)TileNames.Default, false, false)]
    [InlineData((int)TileNames.Default, true,  true)]
    [InlineData((int)TileNames.On,      false, true)]    // the item's own On beats the switch
    [InlineData((int)TileNames.Off,     true,  false)]   // the item's own Off beats the switch
    [InlineData((int)TileNames.On,      true,  true)]
    [InlineData((int)TileNames.Off,     false, false)]
    public void Item_override_wins_over_the_global_switch(int own, bool global, bool shown)
        => Assert.Equal(shown, ShowRules.TileNameShown((TileNames)own, global));

    [Fact]
    public void Names_pack_round_trip_and_older_saves_read_as_default()
    {
        var c = new ItemCfg(ShowOn.Floating, FloatStyle.Tile, 150, TileNames.Off);
        Assert.Equal(c, ItemCfg.Unpack(c.Pack()));
        // A 2.5.0-before-names value (bits 16+ zero) → Default.
        Assert.Equal(TileNames.Default, ItemCfg.Unpack((int)ShowOn.Floating | (150 << 8)).Names);
        // Names alone makes an item non-default (it is stored).
        Assert.False(new ItemCfg(ShowOn.Bar, FloatStyle.Tile, 0, TileNames.On).IsDefault);
    }

    [Fact]
    public void The_switch_defaults_off_and_is_saved_in_the_profile()
    {
        Assert.False(CooldownBarProfile.NewInstall().ShowTileNames);
        Assert.False(CooldownBarProfile.FromLegacy(new TestConfig { }).ShowTileNames);
        var cfg = new TestConfig();
        cfg.Store["track.skills"] = new[] { 1 };
        Assert.False(CooldownBarProfile.FromLegacy(cfg).ShowTileNames);   // migrated users: off

        var p = CooldownBarProfile.NewInstall();
        p.ShowTileNames = true;
        p.Write(cfg, CooldownBarProfile.Prefix(1));
        Assert.True(CooldownBarProfile.Load(cfg, CooldownBarProfile.Prefix(1)).ShowTileNames);
        Assert.True(p.Clone().ShowTileNames);
    }
}
