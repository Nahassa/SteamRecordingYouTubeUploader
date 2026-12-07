using System.Text.Json;
using System.Text.Json.Serialization;

namespace SteamClipRemuxer.Core.Configuration;

/// <summary>What the user has changed about how one clip is cut. Null means the clip's default.</summary>
public sealed record ClipEdit
{
    /// <summary>Cut the quiet stretches between fights, or keep each round in one piece.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CutQuietStretches { get; init; }

    [JsonIgnore]
    public bool IsEmpty => CutQuietStretches is null;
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
