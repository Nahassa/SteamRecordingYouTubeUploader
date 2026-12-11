namespace SteamRecordingCompanion.Core.Configuration;

/// <summary>How the main window lays out the clips.</summary>
public enum LibraryView
{
    /// <summary>Thumbnail tiles, as Steam's own Recordings view shows them.</summary>
    Grid,

    /// <summary>One row per clip, with its name and details.</summary>
    List,
}
