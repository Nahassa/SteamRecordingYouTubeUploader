using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Execution;
using SteamRecordingCompanion.Core.Steam;
using SteamRecordingCompanion.Core.Timelines;

namespace SteamRecordingCompanion.Core.Highlights;

/// <summary>
/// Combines what the automatic cut keeps with the sections marked by hand.
///
/// The result is a set of whole chunks, so it is still a byte copy: marking a section never asks
/// for anything finer than Steam's own three-second chunks.
///
/// <list type="bullet">
/// <item>Highlights: the automatic runs, plus every section marked, minus every section dropped.</item>
/// <item>Whole, with sections marked: only those sections, minus anything dropped.</item>
/// <item>Whole, with only drops: the whole clip minus them.</item>
/// </list>
///
/// Pieces are split where a round changes, as the automatic cut does, so the buy time between
/// two rounds is not welded into one piece - unless a hand-marked section spans the change, which
/// says that footage is wanted. Pure: no FFmpeg, no filesystem.
/// </summary>
public static class ClipSections
{
    /// <summary>The chunks kept, oldest first, as runs ready to cut.</summary>
    /// <param name="automatic">What <see cref="ChunkWindows.Plan"/> keeps. Ignored for a whole clip.</param>
    /// <param name="chunkStarts">Where each chunk begins, in the video session's clock.</param>
    /// <param name="fights">Every fight in the footage, kept or not, to label the pieces.</param>
    public static IReadOnlyList<ChunkRun> Apply(
        IReadOnlyList<ChunkRun> automatic,
        ClipMode mode,
        ClipEdit edit,
        IReadOnlyList<double> chunkStarts,
        double streamEnd,
        double videoSessionOffsetSeconds,
        IReadOnlyList<Engagement> fights,
        IReadOnlyList<RoundStart> roundStarts)
    {
        int count = chunkStarts.Count;
        if (count == 0) return Array.Empty<ChunkRun>();

        List<ChunkSpan> added = Clamp(edit.Added, count);
        List<ChunkSpan> removed = Clamp(edit.Removed, count);

        if (mode == ClipMode.Highlights && added.Count == 0 && removed.Count == 0) return automatic;

        var kept = new SortedSet<int>();

        if (mode == ClipMode.Highlights)
        {
            foreach (ChunkRun run in automatic)
                for (int i = run.FirstIndex; i <= run.LastIndex; i++) kept.Add(i);
        }
        else if (added.Count == 0)
        {
            for (int i = 1; i <= count; i++) kept.Add(i);
        }

        foreach (ChunkSpan span in added)
            for (int i = span.First; i <= span.Last; i++) kept.Add(i);

        foreach (ChunkSpan span in removed)
            for (int i = span.First; i <= span.Last; i++) kept.Remove(i);

        if (kept.Count == 0) return Array.Empty<ChunkRun>();

        double offset = videoSessionOffsetSeconds;
        double StartOf(int chunk) => chunkStarts[chunk - 1] + offset;
        double EndOf(int chunk) => (chunk < count ? chunkStarts[chunk] : streamEnd) + offset;

        int? RoundOf(int chunk)
        {
            int? round = null;
            foreach (RoundStart start in roundStarts)
            {
                if (start.At.TotalSeconds <= StartOf(chunk)) round = start.Number;
                else break;
            }
            return round;
        }

        bool Marked(int chunk) => added.Any(s => s.Contains(chunk));

        // Contiguous chunks, broken where the round changes unless a marked section bridges it.
        var pieces = new List<(int First, int Last)>();
        int? from = null, previous = null;
        foreach (int chunk in kept)
        {
            bool split = previous is not { } p
                || chunk != p + 1
                || (RoundOf(chunk) != RoundOf(p) && !(Marked(chunk) && Marked(p)));

            if (split)
            {
                if (from is { } f) pieces.Add((f, previous!.Value));
                from = chunk;
            }

            previous = chunk;
        }
        pieces.Add((from!.Value, previous!.Value));

        // What the automatic cut called its intro and outro keeps that name while untouched.
        var framing = automatic
            .Where(r => r.Kind is RunKind.Intro or RunKind.Outro)
            .ToList();

        var runs = new List<ChunkRun>(pieces.Count);
        foreach ((int first, int last) in pieces)
        {
            double start = StartOf(first), end = EndOf(last);
            List<Engagement> inside = fights
                .Where(f => f.FirstKill.TotalSeconds >= start && f.FirstKill.TotalSeconds < end)
                .OrderBy(f => f.FirstKill)
                .ToList();

            RunKind kind = inside.Count > 0
                ? RunKind.Fight
                : framing.FirstOrDefault(r => r.FirstIndex <= first && r.LastIndex >= last) is { } frame
                    ? frame.Kind
                    : RunKind.Manual;

            int?[] rounds = inside.Select(f => f.Round).Distinct().ToArray();

            runs.Add(new ChunkRun
            {
                FirstIndex = first,
                LastIndex = last,
                Kind = kind,
                Round = rounds.Length == 1 ? rounds[0] : null,
                Engagements = inside,
            });
        }

        return runs;
    }

    /// <summary>
    /// Adds or removes one section, merging it with any it touches, and returns the new edit.
    /// Marking a section clears any drop it overlaps, and dropping clears any mark - the last
    /// thing done to a chunk is what holds.
    /// </summary>
    public static ClipEdit Mark(ClipEdit edit, ChunkSpan span, bool keep)
    {
        ChunkSpan s = new(Math.Min(span.First, span.Last), Math.Max(span.First, span.Last));

        List<ChunkSpan> into = Union(keep ? edit.Added : edit.Removed, s);
        List<ChunkSpan> other = Subtract(keep ? edit.Removed : edit.Added, s);

        return keep
            ? edit with { Added = Null(into), Removed = Null(other) }
            : edit with { Removed = Null(into), Added = Null(other) };
    }

    /// <summary>Drops a marked or dropped section's effect over a span, so it falls back to automatic.</summary>
    public static ClipEdit Clear(ClipEdit edit, ChunkSpan span) =>
        edit with { Added = Null(Subtract(edit.Added, span)), Removed = Null(Subtract(edit.Removed, span)) };

    private static List<ChunkSpan> Clamp(IReadOnlyList<ChunkSpan>? spans, int count) =>
        (spans ?? Array.Empty<ChunkSpan>())
            .Select(s => s.Clamp(count))
            .Where(s => s is not null)
            .Select(s => s!.Value)
            .ToList();

    private static IReadOnlyList<ChunkSpan>? Null(List<ChunkSpan> spans) => spans.Count == 0 ? null : spans;

    private static List<ChunkSpan> Union(IReadOnlyList<ChunkSpan>? spans, ChunkSpan add)
    {
        var all = (spans ?? Array.Empty<ChunkSpan>()).Append(add).OrderBy(s => s.First).ToList();
        var merged = new List<ChunkSpan>();
        foreach (ChunkSpan s in all)
        {
            if (merged.Count > 0 && s.First <= merged[^1].Last + 1)
                merged[^1] = new ChunkSpan(merged[^1].First, Math.Max(merged[^1].Last, s.Last));
            else
                merged.Add(s);
        }
        return merged;
    }

    private static List<ChunkSpan> Subtract(IReadOnlyList<ChunkSpan>? spans, ChunkSpan cut)
    {
        var left = new List<ChunkSpan>();
        foreach (ChunkSpan s in spans ?? Array.Empty<ChunkSpan>())
        {
            if (s.Last < cut.First || s.First > cut.Last) { left.Add(s); continue; }
            if (s.First < cut.First) left.Add(new ChunkSpan(s.First, cut.First - 1));
            if (s.Last > cut.Last) left.Add(new ChunkSpan(cut.Last + 1, s.Last));
        }
        return left;
    }
}
