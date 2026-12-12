using SteamRecordingCompanion.Core.Probing;

namespace SteamRecordingCompanion.Core.Planning;

public sealed record RemuxOptions
{
    /// <summary>The display aspect the output should present at. Defaults to 16:9.</summary>
    public AspectRatio TargetDisplayAspect { get; init; } = AspectRatio.Widescreen;

    /// <summary>Rewrite the moov atom to the front so the file starts playing without a full read.</summary>
    public bool FastStart { get; init; } = true;
}
