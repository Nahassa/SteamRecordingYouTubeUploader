using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SteamRecordingCompanion.Core.Highlights;

namespace SteamRecordingCompanion.Gui;

/// <summary>
/// A row of still frames under the timeline, following its zoom: each slot shows the first frame
/// of the chunk at its middle, which is the frame a cut on that chunk would open on. Frames are
/// asked for only for the slots on show and kept once loaded, so zooming back is instant.
/// </summary>
public sealed class FrameStrip : Control
{
    /// <summary>How wide a slot is, roughly; the strip fits as many whole ones as it can.</summary>
    private const double SlotWidth = 84;

    private readonly Dictionary<int, Bitmap?> _frames = new();
    private readonly HashSet<int> _asked = new();
    private HighlightPreview? _preview;
    private PreviewSpan _view;
    private string _clip = string.Empty;

    public FrameStrip()
    {
        Height = 50;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Fetches a chunk's frame. Set by the window; null in a test that does not care.</summary>
    public Func<string, int, Task<Bitmap?>>? Source { get; set; }

    /// <summary>The chunks the slots show, left to right, for the view as it stands.</summary>
    public IReadOnlyList<int> SlotChunks
    {
        get
        {
            if (_preview is not { Length: > 0 } p || Bounds.Width <= 0) return Array.Empty<int>();
            int slots = Math.Max(1, (int)(Bounds.Width / SlotWidth));
            double step = _view.Length / slots;
            return Enumerable.Range(0, slots).Select(i => p.ChunkAt(_view.Start + ((i + 0.5) * step))).ToList();
        }
    }

    /// <summary>Shows a clip's frames over a stretch of it. A new clip drops the old one's frames.</summary>
    public void Show(string clip, HighlightPreview? preview, PreviewSpan view)
    {
        if (clip != _clip)
        {
            foreach (Bitmap? frame in _frames.Values) frame?.Dispose();
            _frames.Clear();
            _asked.Clear();
            _clip = clip;
        }

        _preview = preview;
        _view = view.Length > 0 ? view : new PreviewSpan(0, preview?.Length ?? 0);
        Load();
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Load();
    }

    private void Load()
    {
        if (Source is not { } source || _clip.Length == 0) return;

        string clip = _clip;
        foreach (int chunk in SlotChunks.Distinct())
        {
            if (!_asked.Add(chunk)) continue;

            _ = Fetch(source, clip, chunk);
        }
    }

    private async Task Fetch(Func<string, int, Task<Bitmap?>> source, string clip, int chunk)
    {
        Bitmap? frame = null;
        try
        {
            frame = await source(clip, chunk);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            // A frame that will not decode leaves its slot as a placeholder; nothing else depends on it.
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (clip != _clip) { frame?.Dispose(); return; }
            _frames[chunk] = frame;
            InvalidateVisual();
        });
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        IBrush raise = this.TryFindResource("Raise", ActualThemeVariant, out object? r) && r is IBrush b ? b : Brushes.DimGray;

        IReadOnlyList<int> chunks = SlotChunks;
        if (chunks.Count == 0) return;

        double width = bounds.Width / chunks.Count;
        for (int i = 0; i < chunks.Count; i++)
        {
            var slot = new Rect(i * width, 0, width, bounds.Height).Deflate(new Thickness(i == 0 ? 0 : 1, 0, i == chunks.Count - 1 ? 0 : 1, 0));

            if (_frames.TryGetValue(chunks[i], out Bitmap? frame) && frame is not null)
            {
                // Fill the slot, cropping the frame's middle: a strip of matching thumbnails reads
                // better than letterboxed ones.
                Size size = frame.Size;
                double scale = Math.Max(slot.Width / size.Width, slot.Height / size.Height);
                double w = slot.Width / scale, h = slot.Height / scale;
                var source = new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h);
                using (context.PushClip(new RoundedRect(slot, 3)))
                    context.DrawImage(frame, source, slot);
            }
            else
            {
                context.DrawRectangle(raise, null, slot, 3, 3);
            }
        }
    }
}
