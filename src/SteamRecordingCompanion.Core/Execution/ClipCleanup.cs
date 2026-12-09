using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Steam;

namespace SteamRecordingCompanion.Core.Execution;

/// <summary>Where deleted clips go. The app only ever recycles; it never deletes outright.</summary>
public interface IRecycleBin
{
    /// <summary>Whether there is a bin to send to on this machine.</summary>
    bool IsAvailable { get; }

    /// <summary>Sends a folder to the bin. False when it was not moved, e.g. the user declined.</summary>
    bool Recycle(string folder);
}

/// <summary>How a processed clip stands for deletion.</summary>
public enum CleanupGroup
{
    /// <summary>The output holds all of the clip, so the folder can go.</summary>
    Whole,

    /// <summary>The output holds only part of the clip - a reel, or sections marked by hand. Only if ticked.</summary>
    Partial,

    /// <summary>Cannot be deleted; <see cref="CleanupCandidate.Reason"/> says why.</summary>
    Blocked,
}

public sealed record CleanupCandidate
{
    public required ClipFolder Clip { get; init; }
    public required ProcessedClip Entry { get; init; }
    public required CleanupGroup Group { get; init; }

    /// <summary>Why a blocked clip cannot be deleted. Empty otherwise.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>What deleting it frees, the whole folder.</summary>
    public long Bytes { get; init; }

    /// <summary>Processed before fingerprints were recorded: checked by comparing the output with the clip itself.</summary>
    public bool CheckedLive => Entry.OutputVideoMd5 is null;
}

public sealed record CleanupOutcome(ClipFolder Clip, bool Recycled, string Reason);

/// <summary>
/// Deletes Steam clips that have been processed, to the Recycle Bin, and only when the file they
/// were turned into is proved to still be there.
///
/// The proof is the video stream: when a clip is processed its output's video is hashed and the
/// hash kept in the log, right after the run has checked that video against the clip itself.
/// Before deleting, the output is hashed again; only the same hash lets the clip go. A clip
/// processed before hashes were kept is checked the long way, by comparing the output with the
/// clip directly, which works for a clip remuxed whole on its own and for nothing else.
///
/// Every check is made again immediately before each clip is recycled, not trusted from when
/// the list was drawn up.
/// </summary>
public sealed class ClipCleanup
{
    private readonly IVideoStreamHasher _hasher;
    private readonly ClipRemuxService? _remux;
    private readonly IRecycleBin _bin;
    private readonly IPipelineLog _log;

    public ClipCleanup(IVideoStreamHasher hasher, IRecycleBin bin, ClipRemuxService? remux = null, IPipelineLog? log = null)
    {
        _hasher = hasher;
        _bin = bin;
        _remux = remux;
        _log = log ?? NullPipelineLog.Instance;
    }

    /// <summary>Every processed clip, grouped by whether and how it can be deleted. Cheap: nothing is hashed.</summary>
    public static IReadOnlyList<CleanupCandidate> Plan(IEnumerable<ClipFolder> clips, ProcessedClipLog log)
    {
        var shared = log.Entries
            .Where(e => e.OutputPath.Length > 0)
            .GroupBy(e => e.OutputPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var candidates = new List<CleanupCandidate>();
        foreach (ClipFolder clip in clips)
        {
            if (log.Find(clip.Manifest.Id) is not { RemuxedAt: not null } entry) continue;

            long bytes = 0;
            try { bytes = ClipFolder.ContentBytes(clip.Path) + new FileInfo(Path.Combine(clip.Path, "clip.pb")).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            string? blocked = Blocked(clip, entry, shared);
            candidates.Add(new CleanupCandidate
            {
                Clip = clip,
                Entry = entry,
                Bytes = bytes,
                Group = blocked is not null ? CleanupGroup.Blocked
                    : entry.CutToHighlights ? CleanupGroup.Partial
                    : CleanupGroup.Whole,
                Reason = blocked ?? string.Empty,
            });
        }

        return candidates;
    }

    /// <summary>The folder older versions moved an output into after uploading it.</summary>
    public const string LegacyUploadedFolderName = "uploaded";

    /// <summary>
    /// Where a clip's output is now. Before the log followed uploads it kept the path the file
    /// was written to, and an upload moves the file into "uploaded" beside it, so that is looked
    /// at too. Safe either way: whatever is found is proved by hash before anything is deleted.
    /// </summary>
    public static string? LocateOutput(ProcessedClip entry)
    {
        if (entry.OutputPath.Length == 0) return null;
        if (File.Exists(entry.OutputPath)) return entry.OutputPath;

        string? folder = Path.GetDirectoryName(entry.OutputPath);
        if (folder is null) return null;
        string uploaded = Path.Combine(folder, LegacyUploadedFolderName, Path.GetFileName(entry.OutputPath));
        return File.Exists(uploaded) ? uploaded : null;
    }

    /// <summary>Why a clip may not be deleted, or null when it may.</summary>
    private static string? Blocked(ClipFolder clip, ProcessedClip entry, IReadOnlyDictionary<string, int> shared)
    {
        if (!clip.FolderName.StartsWith("clip_", StringComparison.OrdinalIgnoreCase))
            return "it is not a Steam clip folder";

        if (LocateOutput(entry) is null)
        {
            return entry.OutputPath.Length == 0
                ? "the log does not say what it was turned into"
                : $"{Path.GetFileName(entry.OutputPath)} is no longer where it was written";
        }

        if (entry.SourceBytes is { } recorded)
        {
            long now;
            try { now = ClipFolder.ContentBytes(clip.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"the folder could not be read ({ex.Message})"; }

            if (now != recorded) return "the clip folder has changed since it was processed";
        }

        if (entry.OutputVideoMd5 is null)
        {
            if (entry.CutToHighlights)
                return "it was cut before fingerprints were kept, so its output cannot be checked; process it again to delete it";
            if (shared.TryGetValue(entry.OutputPath, out int n) && n > 1)
                return "it was joined with other clips before fingerprints were kept, so its output cannot be checked; process it again to delete it";
        }

        return null;
    }

    /// <summary>
    /// Recycles the chosen clips one at a time, each only after its checks pass again and its
    /// output is proved by hash. A clip that fails is left where it is and reported; the rest
    /// carry on.
    /// </summary>
    public async Task<IReadOnlyList<CleanupOutcome>> RecycleAsync(
        IReadOnlyList<CleanupCandidate> chosen,
        ProcessedClipLog log,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (!_bin.IsAvailable)
            throw new InvalidOperationException("There is no Recycle Bin here, and clips are never deleted outright.");

        var outcomes = new List<CleanupOutcome>();
        var verified = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var shared = log.Entries
            .Where(e => e.OutputPath.Length > 0)
            .GroupBy(e => e.OutputPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < chosen.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((i, chosen.Count));
            ClipFolder clip = chosen[i].Clip;

            CleanupOutcome outcome;
            try
            {
                outcome = await RecycleOneAsync(clip, log, shared, verified, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or IntegrityCheckException or InvalidOperationException)
            {
                outcome = new CleanupOutcome(clip, false, ex.Message);
            }

            if (outcome.Recycled) _log.Success($"  {clip.FolderName}: moved to the Recycle Bin");
            else _log.Warning($"  {clip.FolderName}: kept, {outcome.Reason}");
            outcomes.Add(outcome);
        }

        progress?.Report((chosen.Count, chosen.Count));
        return outcomes;
    }

    private async Task<CleanupOutcome> RecycleOneAsync(
        ClipFolder clip, ProcessedClipLog log, IReadOnlyDictionary<string, int> shared,
        Dictionary<string, string> verified, CancellationToken ct)
    {
        // Again, now: the list may be minutes old.
        if (log.Find(clip.Manifest.Id) is not { RemuxedAt: not null } entry)
            return new CleanupOutcome(clip, false, "it is not in the processed log");
        if (Blocked(clip, entry, shared) is { } reason)
            return new CleanupOutcome(clip, false, reason);

        string output = LocateOutput(entry)!;
        if (entry.OutputVideoMd5 is { } expected)
        {
            if (!verified.TryGetValue(output, out string? actual))
            {
                actual = await _hasher.HashAsync(output, ct).ConfigureAwait(false);
                verified[output] = actual;
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                return new CleanupOutcome(clip, false, $"{Path.GetFileName(output)} is not the file that was checked against it");
        }
        else
        {
            if (_remux is null)
                return new CleanupOutcome(clip, false, "it was processed before fingerprints were kept and cannot be checked here");
            if (!await _remux.MatchesAsync(clip, output, ct).ConfigureAwait(false))
                return new CleanupOutcome(clip, false, $"{Path.GetFileName(output)} does not hold this clip's video");
        }

        if (!_bin.Recycle(clip.Path) || Directory.Exists(clip.Path))
            return new CleanupOutcome(clip, false, "the Recycle Bin did not take it");

        log.MarkSourceDeleted(entry.Id);
        log.Save(onError: m => _log.Warning(m));
        return new CleanupOutcome(clip, true, string.Empty);
    }
}
