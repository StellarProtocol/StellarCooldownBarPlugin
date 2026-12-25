using System.Linq;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// The one-time 2.5.0 migration (approved 2026-12-25): the old Only-ticked / All-except modes and the Bar-or-Placed switch
// become Show all + per-item ShowOn, so an existing player sees exactly the pre-update screen. Old keys stay untouched.
public class MigrationTests
{
    private static TestConfig Legacy(int skillsMode, int debuffsMode, int buffsMode, int displayMode)
    {
        var cfg = new TestConfig();
        cfg.Store["track.skills"]  = new[] { 3923, 2233 };
        cfg.Store["track.debuffs"] = new[] { 500 };
        cfg.Store["track.buffs"]   = new[] { 900, 901 };
        cfg.Store["track.buffGroups"] = new[] { 900 };
        cfg.Store["mode.skills"]  = skillsMode;
        cfg.Store["mode.debuffs"] = debuffsMode;
        cfg.Store["mode.buffs"]   = buffsMode;
        cfg.Store["display.mode"] = displayMode;
        cfg.Store["track.normalized"] = 2;
        return cfg;
    }

    [Fact]
    public void Only_ticked_becomes_show_all_off_with_the_ticks_picked_on_the_bar()
    {
        var p = CooldownBarProfile.FromLegacy(Legacy(0, 0, 0, 0));
        Assert.All(p.ShowAll, on => Assert.False(on));
        Assert.True(p.Selection.IsCooldownTracked(3923) && p.Selection.IsCooldownTracked(2233));
        Assert.True(p.Selection.IsDebuffTracked(500));
        Assert.Equal(ShowOn.Bar, p.Selection.Item(TileKind.Cooldown, 3923).ShowOn);
        Assert.Empty(p.Selection.Items);   // Bar / Tile / Default size = nothing stored
    }

    [Fact]
    public void All_except_becomes_show_all_on_with_the_ticks_set_to_never()
    {
        var p = CooldownBarProfile.FromLegacy(Legacy(0, 1, 1, 0));
        Assert.False(p.ShowAll[0]);
        Assert.True(p.ShowAll[1] && p.ShowAll[2]);
        Assert.Equal(ShowOn.Bar,   p.Selection.Item(TileKind.Cooldown, 3923).ShowOn);
        Assert.Equal(ShowOn.Never, p.Selection.Item(TileKind.Debuff, 500).ShowOn);
        Assert.Equal(ShowOn.Never, p.Selection.Item(TileKind.Buff, 900).ShowOn);
        Assert.Equal(ShowOn.Never, p.Selection.Item(TileKind.Buff, 901).ShowOn);
        // Still picked (a Never item is on the Always-show list).
        Assert.True(p.Selection.IsDebuffTracked(500));
    }

    [Fact]
    public void Placed_mode_makes_every_tick_floating_keeping_sizes_and_order()
    {
        var cfg = Legacy(0, 0, 0, 1);
        long k3923 = ShowRules.Key(TileKind.Cooldown, 3923), k500 = ShowRules.Key(TileKind.Debuff, 500);
        cfg.Store["placed.size"] = 125;
        cfg.Store["placed.order"] = new[] { k500, k3923 };
        cfg.Store["placed.sizeKeys"] = new[] { k3923 };
        cfg.Store["placed.sizeVals"] = new[] { 150 };
        var p = CooldownBarProfile.FromLegacy(cfg);
        Assert.All(p.ShowAll, on => Assert.False(on));
        Assert.Equal(new ItemCfg(ShowOn.Floating, FloatStyle.Tile, 150), p.Selection.Item(TileKind.Cooldown, 3923));
        Assert.Equal(new ItemCfg(ShowOn.Floating, FloatStyle.Tile, 0),   p.Selection.Item(TileKind.Cooldown, 2233));
        Assert.Equal(ShowOn.Floating, p.Selection.Item(TileKind.Buff, 901).ShowOn);
        Assert.Equal(125, p.FloatSize);
        Assert.Equal(new[] { k500, k3923 }, p.FloatOrder);
    }

    // Placed mode forced "Only ticked" (the old bar ignored the mode there), so that is what the player saw.
    [Fact]
    public void Placed_mode_with_all_except_migrates_as_only_ticked()
    {
        var p = CooldownBarProfile.FromLegacy(Legacy(1, 1, 1, 1));
        Assert.All(p.ShowAll, on => Assert.False(on));
        Assert.Equal(ShowOn.Floating, p.Selection.Item(TileKind.Debuff, 500).ShowOn);
    }

    [Fact]
    public void Show_hidden_background_and_hide_when_empty_are_carried_over()
    {
        var cfg = Legacy(0, 0, 0, 0);
        cfg.Store["bar.show_hidden"] = true;
        cfg.Store["bar.bg_opacity"] = 0.4f;
        cfg.Store["bar.hide_empty"] = true;
        var p = CooldownBarProfile.FromLegacy(cfg);
        Assert.All(p.ShowHidden, on => Assert.True(on));
        Assert.Equal(0.4f, p.BgOpacity);
        Assert.True(p.HideEmpty);
        Assert.Equal(100, p.FloatSize);
    }

    [Fact]
    public void A_new_install_gets_the_new_defaults()
    {
        var p = CooldownBarProfile.FromLegacy(new TestConfig());
        Assert.All(p.ShowAll, on => Assert.True(on));
        Assert.All(p.ShowHidden, on => Assert.False(on));
        Assert.Equal(0, p.Selection.SkillCount + p.Selection.DebuffCount + p.Selection.BuffCount);
        Assert.Equal(100, p.FloatSize);
        Assert.Equal(0f, p.BgOpacity);
        Assert.False(p.HideEmpty);
    }

    [Fact]
    public void Migration_runs_once_writes_profile_0_and_leaves_the_old_keys_untouched()
    {
        var cfg = Legacy(0, 1, 0, 0);
        var before = cfg.Store.ToDictionary(kv => kv.Key, kv => kv.Value);
        var p = CooldownBarProfile.LoadOrMigrate(cfg);
        Assert.Equal(1, cfg.Saves);
        foreach (var kv in before) Assert.Same(kv.Value, cfg.Store[kv.Key]);   // old keys: same objects, never rewritten
        Assert.Equal(CooldownBarProfile.Schema, cfg.Store[CooldownBarProfile.SchemaKey]);
        Assert.Equal(2, cfg.Store[CooldownBarProfile.NormalizedKey]);

        // Second start: loaded from "p0.", no re-migration even if an old key changes (a 2.4.x downgrade wrote it).
        cfg.Store["mode.debuffs"] = 0;
        var again = CooldownBarProfile.LoadOrMigrate(cfg);
        Assert.Equal(1, cfg.Saves);
        Assert.True(again.ShowAll[1]);
        Assert.Equal(ShowOn.Never, again.Selection.Item(TileKind.Debuff, 500).ShowOn);
        Assert.Equal(p.Selection.SkillIds.OrderBy(i => i), again.Selection.SkillIds.OrderBy(i => i));
    }

    [Fact]
    public void Profile_write_load_round_trips_every_setting()
    {
        var p = CooldownBarProfile.NewInstall();
        p.ShowAll[1] = false; p.ShowHidden[2] = true; p.BgOpacity = 0.25f; p.HideEmpty = true; p.FloatSize = 150;
        p.Selection.SetBuff(42, true);
        p.Selection.SetItem(TileKind.Buff, 42, new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 200));
        p.FloatOrder.Add(ShowRules.Key(TileKind.Buff, 42));
        var cfg = new TestConfig();
        p.Write(cfg, CooldownBarProfile.Prefix(3));
        var q = CooldownBarProfile.Load(cfg, CooldownBarProfile.Prefix(3));
        Assert.Equal(p.ShowAll, q.ShowAll);
        Assert.Equal(p.ShowHidden, q.ShowHidden);
        Assert.Equal((0.25f, true, 150), (q.BgOpacity, q.HideEmpty, q.FloatSize));
        Assert.Equal(new ItemCfg(ShowOn.Floating, FloatStyle.BarRow, 200), q.Selection.Item(TileKind.Buff, 42));
        Assert.Equal(p.FloatOrder, q.FloatOrder);
        Assert.DoesNotContain(cfg.Store.Keys, k => !k.StartsWith("p3.", System.StringComparison.Ordinal));
    }
}
