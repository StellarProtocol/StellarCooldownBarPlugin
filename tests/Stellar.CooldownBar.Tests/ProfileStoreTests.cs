using System.Linq;
using Xunit;

namespace Stellar.CooldownBar.Tests;

// Profiles (approved 2026-12-25): every Settings-window setting per profile, "Default" always there, one profile per
// character remembered by char id, unknown character → Default.
public class ProfileStoreTests
{
    private static ProfileStore Fresh(out TestConfig cfg, out CooldownBarProfile active, out int activeId)
    {
        cfg = new TestConfig();
        return ProfileStore.Open(cfg, out active, out activeId);
    }

    [Fact]
    public void A_fresh_store_has_only_default_with_new_install_settings()
    {
        var s = Fresh(out _, out var active, out int id);
        Assert.Equal(new[] { ProfileStore.DefaultId }, s.Ids);
        Assert.Equal(ProfileStore.DefaultId, id);
        Assert.All(active.ShowAll, on => Assert.True(on));
        Assert.Equal(string.Empty, s.NameOf(0));   // the UI shows the localized "Default"
    }

    [Fact]
    public void The_migrated_settings_become_default()
    {
        var cfg = new TestConfig();
        cfg.Store["track.debuffs"] = new[] { 500 };
        cfg.Store["mode.debuffs"] = 1;
        var s = ProfileStore.Open(cfg, out var active, out _);
        Assert.True(active.ShowAll[1]);
        Assert.Equal(ShowOn.Never, active.Selection.Item(TileKind.Debuff, 500).ShowOn);
        Assert.Equal(ShowOn.Never, s.Load(0).Selection.Item(TileKind.Debuff, 500).ShowOn);
    }

    [Fact]
    public void Create_as_copy_or_fresh()
    {
        var s = Fresh(out var cfg, out var active, out _);
        active.ShowAll[0] = false;
        active.Selection.SetBuff(9, true);
        int copy = s.Create("Raid", active.Clone());
        int fresh = s.Create("Solo", CooldownBarProfile.NewInstall());
        Assert.NotEqual(copy, fresh);
        var c = s.Load(copy);
        Assert.False(c.ShowAll[0]);
        Assert.True(c.Selection.IsBuffTracked(9));
        var f = s.Load(fresh);
        Assert.True(f.ShowAll[0]);
        Assert.False(f.Selection.IsBuffTracked(9));
        Assert.Equal(("Raid", "Solo"), (s.NameOf(copy), s.NameOf(fresh)));

        // The list survives a restart.
        var again = ProfileStore.Open(cfg, out _, out _);
        Assert.Equal(new[] { 0, copy, fresh }, again.Ids);
        Assert.Equal("Raid", again.NameOf(copy));
    }

    [Fact]
    public void Rename_trims_caps_and_rejects_empty_and_default_can_be_renamed()
    {
        var s = Fresh(out _, out _, out _);
        Assert.True(s.Rename(0, "  Main  "));
        Assert.Equal("Main", s.NameOf(0));
        Assert.False(s.Rename(0, "   "));
        Assert.True(s.Rename(0, new string('x', 40)));
        Assert.Equal(ProfileStore.MaxNameLength, s.NameOf(0).Length);
        int id = s.Create("Raid", CooldownBarProfile.NewInstall());
        Assert.True(s.NameTaken("raid", 0, "Default"));
        Assert.False(s.NameTaken("Raid", id, "Default"));
    }

    [Fact]
    public void Default_cannot_be_deleted()
    {
        var s = Fresh(out _, out _, out _);
        Assert.False(s.Delete(ProfileStore.DefaultId));
        Assert.True(s.Exists(ProfileStore.DefaultId));
    }

    [Fact]
    public void Delete_removes_its_keys_and_its_characters_fall_back_to_default()
    {
        var s = Fresh(out var cfg, out _, out _);
        int raid = s.Create("Raid", CooldownBarProfile.NewInstall());
        int solo = s.Create("Solo", CooldownBarProfile.NewInstall());
        s.Remember(111, raid);
        s.Remember(222, raid);
        s.Remember(333, solo);
        Assert.Equal(2, s.CharCount(raid));
        Assert.True(s.Delete(raid));
        Assert.False(s.Exists(raid));
        Assert.Equal(ProfileStore.DefaultId, s.ProfileFor(111));
        Assert.Equal(ProfileStore.DefaultId, s.ProfileFor(222));
        Assert.Equal(solo, s.ProfileFor(333));
        Assert.DoesNotContain(cfg.Store.Keys, k => k.StartsWith(CooldownBarProfile.Prefix(raid), System.StringComparison.Ordinal));
        Assert.Contains(cfg.Store.Keys, k => k.StartsWith(CooldownBarProfile.Prefix(solo), System.StringComparison.Ordinal));
    }

    [Fact]
    public void Each_character_remembers_its_profile_and_an_unknown_one_gets_default()
    {
        var s = Fresh(out var cfg, out _, out _);
        int raid = s.Create("Raid", CooldownBarProfile.NewInstall());
        s.Remember(111, raid);
        Assert.Equal(raid, s.ProfileFor(111));
        Assert.Equal(ProfileStore.DefaultId, s.ProfileFor(999));   // never seen
        Assert.Equal(ProfileStore.DefaultId, s.ProfileFor(0));     // not known yet (logged out)

        // Remembered across a restart; the last active profile is loaded first.
        var again = ProfileStore.Open(cfg, out var active, out int activeId);
        Assert.Equal(raid, again.ProfileFor(111));
        Assert.Equal(raid, activeId);
        Assert.NotNull(active);
    }

    [Fact]
    public void Remember_saves_only_on_a_change()
    {
        var s = Fresh(out var cfg, out _, out _);
        s.Remember(111, 0);
        int saves = cfg.Saves;
        s.Remember(111, 0);
        Assert.Equal(saves, cfg.Saves);
    }

    [Fact]
    public void Ids_are_never_reused_after_a_delete()
    {
        var s = Fresh(out _, out _, out _);
        int a = s.Create("A", CooldownBarProfile.NewInstall());
        s.Delete(a);
        int b = s.Create("B", CooldownBarProfile.NewInstall());
        Assert.NotEqual(a, b);
        Assert.Equal(new[] { 0, b }, s.Ids.ToArray());
    }
}
