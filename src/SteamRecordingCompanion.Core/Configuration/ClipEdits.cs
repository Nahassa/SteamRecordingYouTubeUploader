using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamRecordingCompanion.Core.Configuration;

/// <summary>
/// A run of Steam's chunks, numbered from 1 as Steam numbers them, inclusive at both ends.
///
/// Sections are stored as chunk numbers rather than seconds because a chunk is the unit a copy
/// cuts in: a section can only ever be whole chunks, and the numbers mean the same thing to the
/// preview, which assumes three-second chunks, and to the cut, which reads the real keyframes.
/// </summary>
public readonly record struct ChunkSpan(int First, int Last)
{
    public bool Contains(int chunk) => chunk >= First && chunk <= Last;

    /// <summary>The same span with its ends in order and inside 1..count, or null if nothing is left.</summary>
    public ChunkSpan? Clamp(int count)
    {
        int a = Math.Max(1, Math.Min(First, Last));
        int b = Math.Min(count, Math.Max(First, Last));
        return a <= b ? new ChunkSpan(a, b) : null;
    }
}

/// <summary>What the user has changed about how one clip is cut. Null or empty means the clip's default.</summary>
public sealed record ClipEdit
{
    /// <summary>Cut the quiet stretches between fights, or keep each round in one piece.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CutQuietStretches { get; init; }

    /// <summary>Sections marked to keep. On a whole clip, marking any means only those are kept.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChunkSpan>? Added { get; init; }

    /// <summary>Sections marked to drop: a fight clicked off, or a section deleted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChunkSpan>? Removed { get; init; }

    /// <summary>Whether any section has been marked or dropped by hand.</summary>
    [JsonIgnore]
    public bool HasSections => Added is { Count: > 0 } || Removed is { Count: > 0 };

    [JsonIgnore]
    public bool IsEmpty => CutQuietStretches is null && !HasSections;

    /// <summary>The same edit with every section dropped: Reset to automatic.</summary>
    public ClipEdit WithoutSections() => this with { Added = null, Removed = null };

    // Records compare lists by reference; two edits holding equal sections are the same edit.
    public bool Equals(ClipEdit? other) =>
        other is not null
        && CutQuietStretches == other.CutQuietStretches
        && (Added ?? Array.Empty<ChunkSpan>()).SequenceEqual(other.Added ?? Array.Empty<ChunkSpan>())
        && (Removed ?? Array.Empty<ChunkSpan>()).SequenceEqual(other.Removed ?? Array.Empty<ChunkSpan>());

    public override int GetHashCode() => HashCode.Combine(CutQuietStretches, Added?.Count, Removed?.Count);
}

/// <summary>
/// Per-clip editing choices, keyed by the clip's content identity, the way
/// <see cref="ClipNames"/> keeps names. Apart from the processed log for the same reason: editing a
/// clip says nothing about having handled it.
/// </summary>
public sealed class ClipEdits
{
    private readonly Dictionary<string, ClipEdit> _edits;

    public ClipEdits() : this(new Dictionary<string, ClipEdit>()) { }

    public ClipEdits(IDictionary<string, ClipEdit> edits) =>
        _edits = new Dictionary<string, ClipEdit>(edits.Where(e => !e.Value.IsEmpty), StringComparer.Ordinal);

    public int Count => _edits.Count;

    public IReadOnlyDictionary<string, ClipEdit> Entries => _edits;

    /// <summary>The clip's edit, or an empty one: callers never need a null check.</summary>
    public ClipEdit For(string id) => _edits.TryGetValue(id, out ClipEdit? edit) ? edit : new ClipEdit();

    /// <summary>Stores an edit, dropping it entirely once nothing in it differs from the default.</summary>
    public void Set(string id, ClipEdit edit)
    {
        if (edit.IsEmpty) _edits.Remove(id);
        else _edits[id] = edit;
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ClipEdits Load(string? path = null, Action<string>? onError = null)
    {
        path ??= AppPaths.ClipEditsFile;

        try
        {
            if (!File.Exists(path)) return new ClipEdits();

            Dictionary<string, ClipEdit>? edits =
                JsonSerializer.Deserialize<Dictionary<string, ClipEdit>>(File.ReadAllText(path));

            return new ClipEdits(edits ?? new Dictionary<string, ClipEdit>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            onError?.Invoke($"Could not read the clip edits ({ex.Message}); every clip is back to its default.");
            return new ClipEdits();
        }
    }

    /// <summary>Writes through a temporary file and renames over the original, as the processed log does.</summary>
    public void Save(string? path = null, Action<string>? onError = null)
    {
        path ??= AppPaths.ClipEditsFile;

        try
        {
            AppPaths.EnsureCreated();

            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_edits, Options));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Could not save the clip edits: {ex.Message}");
        }
    }
}
