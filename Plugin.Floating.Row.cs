using Stellar.Abstractions.Services;

namespace Stellar.CooldownBar;

// Floating style "Bar row" — placeholder until its own window lands (next commit): a Bar-row item is drawn as a Tile.
public sealed partial class Plugin
{
    private readonly string?[] _rowNameStr = new string?[MaxPlaced];

    private IWindowControl RegisterRowWindow(PlacedEffect p) => RegisterPlacedWindow(p);

    private void ApplyRowLimits() { }
}
