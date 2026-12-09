using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;
using Xunit;

namespace SteamRecordingCompanion.Gui.Tests;

/// <summary>A library with three processed clips: one kept whole, one cut to a reel, one whose file has gone.</summary>
internal sealed class ProcessedLibrary : IDisposable
{
    public SampleLibrary Library { get; } = new();
    public string Trash => Path.Combine(Library.Root, "trash");

    public ProcessedLibrary()
    {
        foreach (SampleLibrary.Sample sample in SampleLibrary.Default()) Library.Write(sample);
    }

    public void Dispose() => Library.Dispose();

    public sealed class Hasher : IVideoStreamHasher
    {
        public Task<string> HashAsync(string filePath, CancellationToken ct = default) => Task.FromResult(File.ReadAllText(filePath));
    }

    public sealed class Bin(string trash) : IRecycleBin
    {
        public bool IsAvailable => true;

        public bool Recycle(string folder)
        {
            Directory.CreateDirectory(trash);
            Directory.Move(folder, Path.Combine(trash, Path.GetFileName(folder)));
            return true;
        }
    }

    public ClipFolder Clip(string map) =>
        ClipFolder.Discover(Library.Root).Single(c => File.ReadAllText(c.TimelinePath!).Contains($"\"{map}\"", StringComparison.Ordinal));

    public MainWindow Open(ThemeVariant? theme = null)
    {
        AppState state = Library.State();
        void Mark(string map, string output, bool cut, bool write = true)
        {
            ClipFolder clip = Clip(map);
            string path = Path.Combine(Library.Output, output);
            if (write) File.WriteAllText(path, "video of " + map);
            state.Processed.MarkRemuxed(clip.Manifest.Id, clip.FolderName, "CS2 - " + map + (cut ? " highlights" : ""), path,
                cutToHighlights: cut, outputVideoMd5: "video of " + map, sourceBytes: ClipFolder.ContentBytes(clip.Path));
        }

        Mark("Dust II", "Dust II.mp4", cut: false);
        Mark("Inferno", "Inferno - Highlights.mp4", cut: true);
        Mark("Nuke", "Nuke.mp4", cut: false, write: false);

        var window = new MainWindow(state)
        {
            Width = 1280, Height = 780,
            Bin = new Bin(Trash),
            CleanupHasher = new Hasher(),
        };
        if (theme is not null) window.RequestedThemeVariant = theme;
        window.Show();
        Settle();
        return window;
    }

    public static void Settle()
    {
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }
}

public sealed class CleanupTests : IDisposable
{
    private readonly ProcessedLibrary _lib = new();

    public void Dispose() => _lib.Dispose();

    private static List<CleanupRow> RowsOf(Window w, string name) =>
        ((IEnumerable<CleanupRow>)w.FindControl<ItemsControl>(name)!.ItemsSource!).ToList();

    [AvaloniaFact]
    public void Whole_clips_start_ticked_cut_ones_unticked_and_a_missing_file_says_why()
    {
        MainWindow main = _lib.Open();
        CleanupWindow window = main.OpenCleanup()!;
        window.Show();
        ProcessedLibrary.Settle();

        CleanupRow whole = Assert.Single(RowsOf(window, "WholeRows"));
        CleanupRow cut = Assert.Single(RowsOf(window, "PartialRows"));
        CleanupRow kept = Assert.Single(RowsOf(window, "BlockedRows"));

        Assert.True(whole.IsChecked);
        Assert.False(cut.IsChecked);
        Assert.False(kept.CanDelete);
        Assert.Contains("no longer where it was written", kept.Note);
        Assert.StartsWith("Move 1 clip", window.FindControl<TextBlock>("RecycleText")!.Text);

        cut.IsChecked = true;
        Assert.StartsWith("Move 2 clips", window.FindControl<TextBlock>("RecycleText")!.Text);
        Assert.Contains("lose the footage", window.FindControl<TextBlock>("Summary")!.Text);
    }

    [AvaloniaFact]
    public void Recycling_moves_the_ticked_clip_marks_the_log_and_leaves_the_rest()
    {
        MainWindow main = _lib.Open();
        ClipFolder dust = _lib.Clip("Dust II");
        ClipFolder inferno = _lib.Clip("Inferno");
        CleanupWindow window = main.OpenCleanup()!;
        window.Show();
        ProcessedLibrary.Settle();

        window.FindControl<Button>("RecycleButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        TextBlock summary = window.FindControl<TextBlock>("Summary")!;
        for (int i = 0; i < 300 && !(summary.Text ?? "").StartsWith("Moved", StringComparison.Ordinal); i++) ProcessedLibrary.Settle();

        Assert.StartsWith("Moved 1 clip", summary.Text);
        Assert.False(Directory.Exists(dust.Path));
        Assert.True(Directory.Exists(Path.Combine(_lib.Trash, dust.FolderName)));
        Assert.True(Directory.Exists(inferno.Path));
        Assert.Equal("Moved to the Recycle Bin.", Assert.Single(RowsOf(window, "WholeRows")).Note);
        Assert.NotNull(ProcessedClipLog.Load(Path.Combine(_lib.Library.Data, "processed.json")).Find(dust.Manifest.Id)!.SourceDeletedAt);
    }
}

public sealed class CleanupScreenshots : IDisposable
{
    private readonly ProcessedLibrary _lib = new();

    public void Dispose() => _lib.Dispose();

    [AvaloniaFact]
    public void Cleanup_window_dark()
    {
        MainWindow main = _lib.Open(ThemeVariant.Dark);
        CleanupWindow window = main.OpenCleanup()!;
        window.RequestedThemeVariant = ThemeVariant.Dark;
        window.Show();
        ProcessedLibrary.Settle();

        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(Path.Combine(dir, "cleanup-dark.png"));
        }
    }
}
