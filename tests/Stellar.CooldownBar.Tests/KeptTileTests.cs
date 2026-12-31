using Xunit;

namespace Stellar.CooldownBar.Tests;

// "Keep showing" placeholders (approved 2026-12-29, option A): an inactive kept item draws an EMPTY bar whatever its kind
// — a ready skill must not read as a full "ready" bar, a missing buff not as a full duration.
public class KeptTileTests
{
    private static TrackedTile Tile(TileKind k, bool kept, float rem = 0f)
        => new(k, 1, false, 0, rem, 0L, 1f, 0f, 0, false, kept);

    [Fact]
    public void Kept_tiles_have_an_empty_bar()
    {
        Assert.Equal(0f, Tile(TileKind.Cooldown, kept: true).FillAt(0));
        Assert.Equal(0f, Tile(TileKind.Buff, kept: true).FillAt(0));
        Assert.Equal(0f, Tile(TileKind.Debuff, kept: true, rem: -1f).FillAt(0));   // even "permanent"
    }

    // An inactive kept buff / debuff's footer (changed 2026-12-29: "-" instead of a fade). Must stay the ASCII
    // hyphen-minus: the game font draws U+2212 (the real minus sign) blank.
    [Fact]
    public void Kept_inactive_footer_is_an_ascii_hyphen()
    {
        Assert.Equal("\u002D", CdTimeFormat.KeptInactive);
        Assert.DoesNotContain('\u2212', CdTimeFormat.KeptInactive);
    }

    [Fact]
    public void Live_tiles_are_unchanged()
    {
        Assert.Equal(1f, Tile(TileKind.Cooldown, kept: false).FillAt(0));   // a finished cooldown = full
        Assert.Equal(1f, Tile(TileKind.Buff, kept: false, rem: -1f).FillAt(0));
    }
}
