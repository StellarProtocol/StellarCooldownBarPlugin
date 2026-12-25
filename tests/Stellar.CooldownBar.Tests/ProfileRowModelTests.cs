using Xunit;

namespace Stellar.CooldownBar.Tests;

// The PROFILE picker rows (in-game 2026-12-25: a "TestA" row read only "1 character"): every row must carry its profile's
// name, Default's empty stored name shows as the localized "Default", and the right text counts the OTHER characters.
public class ProfileRowModelTests
{
    private const long Me = 111, Alt = 222;

    private static ProfileStore Fresh() => ProfileStore.Open(new TestConfig(), out _, out _);

    [Fact]
    public void Every_row_has_its_name_and_default_is_localized()
    {
        var s = Fresh();
        int a = s.Create("TestA", CooldownBarProfile.NewInstall());
        s.Remember(Alt, a);
        s.Remember(Me, ProfileStore.DefaultId);

        var rows = ProfileRowModel.Build(s, Me, "Bawaan");

        Assert.Equal(2, rows.Count);
        Assert.Equal(new ProfileRowInfo(ProfileStore.DefaultId, "Bawaan", Mine: true, Others: 0), rows[0]);
        Assert.Equal(new ProfileRowInfo(a, "TestA", Mine: false, Others: 1), rows[1]);
    }

    [Fact]
    public void A_renamed_default_shows_its_stored_name()
    {
        var s = Fresh();
        s.Rename(ProfileStore.DefaultId, "Main");
        Assert.Equal("Main", ProfileRowModel.Build(s, Me, "Default")[0].Name);
    }

    [Fact]
    public void Mine_is_not_counted_as_another_character()
    {
        var s = Fresh();
        int a = s.Create("Raid", CooldownBarProfile.NewInstall());
        s.Remember(Me, a);
        s.Remember(Alt, a);

        var row = ProfileRowModel.Build(s, Me, "Default")[1];
        Assert.True(row.Mine);
        Assert.Equal(1, row.Others);
    }

    [Fact]
    public void A_character_on_default_by_fallback_does_not_reduce_the_count()
    {
        var s = Fresh();
        s.Remember(Alt, ProfileStore.DefaultId);   // Me is unknown → Default without being remembered

        var row = ProfileRowModel.Build(s, Me, "Default")[0];
        Assert.True(row.Mine);
        Assert.Equal(1, row.Others);
    }

    [Fact]
    public void No_character_means_no_row_is_mine()
    {
        var s = Fresh();
        Assert.All(ProfileRowModel.Build(s, 0, "Default"), r => Assert.False(r.Mine));
    }
}
