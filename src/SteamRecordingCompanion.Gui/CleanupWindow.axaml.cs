using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;

namespace SteamRecordingCompanion.Gui;

/// <summary>One processed clip on the cleanup list.</summary>
public sealed class CleanupRow : INotifyPropertyChanged
{
    public required CleanupCandidate Candidate { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public string Size => CleanupWindow.Gigabytes(Candidate.Bytes);
    public bool CanDelete => Candidate.Group != CleanupGroup.Blocked;

    private bool _checked;
    public bool IsChecked { get => _checked; set { if (_checked == value) return; _checked = value; Raise(); } }

    private bool _pending = true;
    /// <summary>False once the row has been dealt with, either way.</summary>
    public bool IsPending { get => _pending; set { _pending = value; Raise(); } }

    private string _note = string.Empty;
    public string Note { get => _note; set { _note = value; Raise(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Lists processed clips and moves the ticked ones to the Recycle Bin, through
/// <see cref="ClipCleanup"/>, which proves each output by hash first. Whole clips start ticked;
/// clips whose output holds only part of them start unticked, so losing footage is always a
/// choice made here.
/// </summary>
public sealed partial class CleanupWindow : Window
{
    private readonly ObservableCollection<CleanupRow> _whole = new();
    private readonly ObservableCollection<CleanupRow> _partial = new();
    private readonly ObservableCollection<CleanupRow> _blocked = new();
    private readonly ClipCleanup? _cleanup;
    private readonly ProcessedClipLog? _log;
    private readonly bool _binAvailable;
    private CancellationTokenSource? _running;

    /// <summary>For the designer.</summary>
    public CleanupWindow() : this(Array.Empty<CleanupCandidate>(), null, null, binAvailable: true) { }

    public CleanupWindow(IReadOnlyList<CleanupCandidate> candidates, ClipCleanup? cleanup, ProcessedClipLog? log, bool binAvailable)
    {
        InitializeComponent();
        _cleanup = cleanup;
        _log = log;
        _binAvailable = binAvailable;

        foreach (CleanupCandidate c in candidates.OrderByDescending(c => c.Clip.Manifest.SessionStart + c.Clip.Manifest.StartInSession))
        {
            var row = new CleanupRow
            {
                Candidate = c,
                // What it was published as is what the user will recognise.
                Title = c.Entry.Title.Length > 0 ? c.Entry.Title : c.Clip.Manifest.SuggestedName ?? c.Clip.FolderName,
                Detail = DetailOf(c),
                IsChecked = c.Group == CleanupGroup.Whole,
                Note = c.Group == CleanupGroup.Blocked ? Capitalised(c.Reason) : string.Empty,
            };
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CleanupRow.IsChecked)) Summarise(); };
            (c.Group switch { CleanupGroup.Whole => _whole, CleanupGroup.Partial => _partial, _ => _blocked }).Add(row);
        }

        WholeRows.ItemsSource = _whole;
        PartialRows.ItemsSource = _partial;
        BlockedRows.ItemsSource = _blocked;
        WholeSection.IsVisible = _whole.Count > 0;
        PartialSection.IsVisible = _partial.Count > 0;
        BlockedSection.IsVisible = _blocked.Count > 0;
        Empty.IsVisible = candidates.Count == 0;

        CloseButton.Click += (_, _) => Close();
        RecycleButton.Click += async (_, _) => await RecycleAsync();
        Closing += (_, _) => _running?.Cancel();
        Summarise();
    }

    private static string DetailOf(CleanupCandidate c)
    {
        string output = Path.GetFileName(ClipCleanup.LocateOutput(c.Entry) ?? c.Entry.OutputPath);
        string when = c.Entry.RemuxedAt is { } at ? at.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        string detail = $"{c.Clip.FolderName} → {output}" + (when.Length > 0 ? $" · processed {when}" : "");
        if (c.Entry.YouTubeVideoId is not null) detail += " · on YouTube";
        if (c.Group != CleanupGroup.Blocked && c.CheckedLive)
            detail += " · processed before fingerprints, so it is compared with the clip itself (slower)";
        return detail;
    }

    private static string Capitalised(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + ".";

    public static string Gigabytes(long bytes) =>
        bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB"
        : Math.Max(1, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    private IEnumerable<CleanupRow> Ticked() => _whole.Concat(_partial).Where(r => r.IsChecked && r.IsPending);

    private void Summarise()
    {
        List<CleanupRow> ticked = Ticked().ToList();
        long bytes = ticked.Sum(r => r.Candidate.Bytes);

        RecycleText.Text = ticked.Count == 0
            ? "Move to the Recycle Bin"
            : $"Move {ticked.Count} {(ticked.Count == 1 ? "clip" : "clips")} ({Gigabytes(bytes)}) to the Recycle Bin";
        RecycleButton.IsEnabled = ticked.Count > 0 && _running is null && _binAvailable && _cleanup is not null;

        if (!_binAvailable)
            Summary.Text = "There is no Recycle Bin on this system, and clips are never deleted outright.";
        else if (_running is null)
            Summary.Text = ticked.Any(r => r.Candidate.Group == CleanupGroup.Partial)
                ? "Ticked clips that were cut down lose the footage their file does not hold."
                : string.Empty;
    }

    private async Task RecycleAsync()
    {
        if (_cleanup is null || _log is null) return;

        List<CleanupRow> ticked = Ticked().ToList();
        _running = new CancellationTokenSource();
        RecycleButton.IsEnabled = false;
        foreach (CleanupRow r in _whole.Concat(_partial)) r.IsPending = false;

        var progress = new Progress<(int Done, int Total)>(p =>
            Summary.Text = $"Checking and moving {Math.Min(p.Done + 1, p.Total)} of {p.Total}...");

        int moved = 0;
        long freed = 0;
        try
        {
            IReadOnlyList<CleanupOutcome> outcomes = await Task.Run(() =>
                _cleanup.RecycleAsync(ticked.Select(r => r.Candidate).ToList(), _log, progress, _running.Token));

            foreach ((CleanupRow row, CleanupOutcome outcome) in ticked.Zip(outcomes))
            {
                row.IsChecked = false;
                if (outcome.Recycled)
                {
                    moved++;
                    freed += row.Candidate.Bytes;
                    row.Note = "Moved to the Recycle Bin.";
                }
                else
                {
                    row.Note = "Kept: " + outcome.Reason + ".";
                }
            }

            int kept = ticked.Count - moved;
            Summary.Text = $"Moved {moved} {(moved == 1 ? "clip" : "clips")} ({Gigabytes(freed)}) to the Recycle Bin."
                + (kept > 0 ? $" Kept {kept}; the reason is under each." : "");
        }
        catch (OperationCanceledException)
        {
            Summary.Text = "Stopped. Clips already moved are in the Recycle Bin.";
        }
        catch (InvalidOperationException ex)
        {
            Summary.Text = ex.Message;
        }
        finally
        {
            _running = null;
            foreach (CleanupRow r in _whole.Concat(_partial).Where(r => r.Note.Length == 0)) r.IsPending = true;
            RecycleButton.IsEnabled = Ticked().Any() && _binAvailable;
        }
    }

    /// <summary>How many clips were moved, so the main window knows to read the folder again.</summary>
    public int Moved => _whole.Concat(_partial).Count(r => r.Note.StartsWith("Moved", StringComparison.Ordinal));
}
