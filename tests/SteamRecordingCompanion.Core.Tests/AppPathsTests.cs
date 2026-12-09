using SteamRecordingCompanion.Core.Configuration;
using Xunit;

namespace SteamRecordingCompanion.Core.Tests;

/// <summary>The rename from Steam Clip Remuxer must not lose settings, the processed log or the YouTube sign-in.</summary>
public sealed class AppPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apppaths-" + Guid.NewGuid().ToString("N"));

    public AppPathsTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Legacy => Path.Combine(_root, AppPaths.LegacyFolderName);
    private string Current => Path.Combine(_root, AppPaths.FolderName);

    [Fact]
    public void A_fresh_install_uses_the_new_folder()
    {
        Assert.Equal(Current, AppPaths.Resolve(_root));
        Assert.False(Directory.Exists(Legacy));
    }

    [Fact]
    public void The_old_folder_is_copied_across_whole_and_left_in_place()
    {
        Directory.CreateDirectory(Path.Combine(Legacy, "youtube_token"));
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "{\"a\":1}");
        File.WriteAllText(Path.Combine(Legacy, "processed_clips.json"), "[]");
        File.WriteAllText(Path.Combine(Legacy, "youtube_token", "token"), "secret");

        Assert.Equal(Current, AppPaths.Resolve(_root));

        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(Current, "settings.json")));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(Current, "processed_clips.json")));
        Assert.Equal("secret", File.ReadAllText(Path.Combine(Current, "youtube_token", "token")));
        Assert.True(File.Exists(Path.Combine(Legacy, "settings.json")));
        Assert.False(Directory.Exists(Current + ".moving"));
    }

    [Fact]
    public void Once_the_new_folder_exists_the_old_one_is_never_copied_again()
    {
        Directory.CreateDirectory(Current);
        File.WriteAllText(Path.Combine(Current, "settings.json"), "new");
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "old");

        Assert.Equal(Current, AppPaths.Resolve(_root));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Current, "settings.json")));
    }

    [Fact]
    public void A_half_finished_copy_from_an_earlier_attempt_is_redone()
    {
        Directory.CreateDirectory(Current + ".moving");
        File.WriteAllText(Path.Combine(Current + ".moving", "partial"), "x");
        Directory.CreateDirectory(Legacy);
        File.WriteAllText(Path.Combine(Legacy, "settings.json"), "old");

        Assert.Equal(Current, AppPaths.Resolve(_root));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Current, "settings.json")));
        Assert.False(File.Exists(Path.Combine(Current, "partial")));
    }
}
