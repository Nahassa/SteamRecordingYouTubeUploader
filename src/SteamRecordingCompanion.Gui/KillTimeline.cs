using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SteamRecordingCompanion.Core.Configuration;
using SteamRecordingCompanion.Core.Highlights;
using SteamRecordingCompanion.Core.Steam;

namespace SteamRecordingCompanion.Gui;

/// <summary>What a gesture on the timeline asks for.</summary>
public enum SectionAction
{
    /// <summary>Keep these chunks: a section dragged out, or a piece's edge pulled outward.</summary>
    Keep,

    /// <summary>Drop these chunks: a piece deleted, or an edge pulled inward.</summary>
    Drop,

    /// <summary>Hand these chunks back to the automatic cut: a dropped fight clicked to bring it back.</summary>
    Restore,
}

public sealed class SectionEditEventArgs : EventArgs
{
    public SectionEditEventArgs(ChunkSpan span, SectionAction action)
    {
        Span = span;
        Action = action;
    }

    public ChunkSpan Span { get; }
    public SectionAction Action { get; }
}

/// <summary>
/// The clip as a strip: where the match is on, where each fight happened, and which stretches are
/// kept. Redrawn as the options change, and edited by hand:
///
/// <list type="bullet">
/// <item>Drag across it to mark a section to keep.</item>
/// <item>Click a kept piece to select it; Delete or right-click drops it.</item>
/// <item>Drag a selected piece's edge to move it.</item>
/// <item>Click a dropped fight, drawn dashed, to bring it back.</item>
/// <item>The wheel zooms around the pointer, Shift+wheel pans, and 0 fits the whole clip: on a
/// forty-minute match a chunk is well under a pixel until zoomed.</item>
/// </list>
///
/// Everything snaps to Steam's three-second chunks as it is dragged, because a chunk is the finest
/// a copy can cut: what is drawn while dragging is exactly what the run will keep.
/// </summary>
public sealed class KillTimeline : Control
{
    public static readonly StyledProperty<HighlightPreview?> PreviewProperty =
        AvaloniaProperty.Register<KillTimeline, HighlightPreview?>(nameof(Preview));

    /// <summary>False when the clip is whole and untouched: the fights are drawn, nothing is shaded.</summary>
    public static readonly StyledProperty<bool> CuttingProperty =
        AvaloniaProperty.Register<KillTimeline, bool>(nameof(Cutting), true);

    /// <summary>Whether gestures edit the clip. Off while a run is going.</summary>
    public static readonly StyledProperty<bool> EditableProperty =
        AvaloniaProperty.Register<KillTimeline, bool>(nameof(Editable), true);

    /// <summary>How near an edge, in pixels, a press grabs it rather than starting a new section.</summary>
    private const double Grab = 6;

    /// <summary>How far, in pixels, a press must move before it is a drag rather than a click.</summary>
    private const double DragThreshold = 4;

    private enum Gesture { None, Marking, ResizeStart, ResizeEnd }

    private Gesture _gesture;
    private Point _pressedAt;
    private bool _moved;
    private int _anchor, _current;
    private PreviewRun? _selectedRun;

    private PreviewRun? _selected
    {
        get => _selectedRun;
        set
        {
            if (ReferenceEquals(_selectedRun, value)) return;
            _selectedRun = value;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The stretch of footage on show, in seconds. Zero length means all of it.</summary>
    private double _viewStart, _viewLength;

    /// <summary>The narrowest zoom: ten chunks, so a chunk is never wider than a tenth of the strip.</summary>
    private const double MinimumView = 10 * HighlightPreview.ChunkSeconds;

    static KillTimeline()
    {
        AffectsRender<KillTimeline>(PreviewProperty, CuttingProperty, EditableProperty);
        FocusableProperty.OverrideDefaultValue<KillTimeline>(true);
    }

    public KillTimeline()
    {
        Height = 48;
        Cursor = new Cursor(StandardCursorType.Cross);
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public HighlightPreview? Preview
    {
        get => GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    public bool Cutting
    {
        get => GetValue(CuttingProperty);
        set => SetValue(CuttingProperty, value);
    }

    public bool Editable
    {
        get => GetValue(EditableProperty);
        set => SetValue(EditableProperty, value);
    }

    /// <summary>
    /// Whether the automatic cut is the base, so pieces it chose and the edits dropped are drawn
    /// dashed to be clicked back. On for a reel; off for a whole clip, which has no automatic cut.
    /// </summary>
    public bool ShowsAutomatic
    {
        get => _showsAutomatic;
        set { _showsAutomatic = value; InvalidateVisual(); }
    }

    private bool _showsAutomatic = true;

    /// <summary>The kept piece last clicked, which Delete drops.</summary>
    public PreviewRun? Selected => _selected;

    public event EventHandler<SectionEditEventArgs>? SectionEdited;

    /// <summary>Raised when a different piece is selected, or none.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when the zoom or pan changes, so a "Show all" button can follow it.</summary>
    public event EventHandler? ViewChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // A new preview is a new clip or new options: the old selection may not exist any more,
        // and a piece kept at the same chunks is the same piece, so it stays selected.
        if (change.Property == PreviewProperty)
        {
            _selected = _selected is { } s && Preview is { } p
                ? p.Runs.FirstOrDefault(r => r.FirstChunk == s.FirstChunk && r.LastChunk == s.LastChunk)
                : null;
            _gesture = Gesture.None;

            // Another clip starts fitted; the same clip redrawn keeps where it was zoomed to.
            var before = change.OldValue as HighlightPreview;
            if (Preview is null || before is null || Math.Abs(before.Length - Preview.Length) > 0.001) Fit();
            else ClampView();
        }
    }

    // ------------------------------------------------------------------ geometry

    private double ViewLength => _viewLength > 0 ? _viewLength : Preview?.Length ?? 0;

    private double Scale => ViewLength > 0 ? Bounds.Width / ViewLength : 0;

    /// <summary>Seconds into the footage, as a position on the strip. Off the strip when out of view.</summary>
    private double X(double seconds) => (seconds - _viewStart) * Scale;

    private double SecondsAt(double x) => _viewStart + (Math.Clamp(x, 0, Bounds.Width) / Math.Max(Scale, 1e-9));

    private int ChunkAtX(double x) => Preview!.ChunkAt(SecondsAt(x));

    /// <summary>Whether the strip is zoomed in rather than showing the whole clip.</summary>
    public bool IsZoomed => Preview is { } p && ViewLength < p.Length - 0.001;

    /// <summary>The footage on show, in seconds from the start.</summary>
    public PreviewSpan View => new(_viewStart, _viewStart + ViewLength);

    /// <summary>Shows the whole clip.</summary>
    public void Fit()
    {
        _viewStart = 0;
        _viewLength = 0;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zooms by a factor around a point on the strip; above 1 zooms in.</summary>
    public void Zoom(double factor, double atX)
    {
        if (Preview is not { Length: > 0 } p) return;

        double anchor = SecondsAt(atX);
        double length = Math.Clamp(ViewLength / factor, Math.Min(MinimumView, p.Length), p.Length);
        _viewStart = anchor - ((atX / Math.Max(Bounds.Width, 1)) * length);
        _viewLength = length;
        ClampView();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves the view by a share of its own width; positive moves later.</summary>
    public void Pan(double share)
    {
        _viewStart += share * ViewLength;
        ClampView();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zooms so a stretch fills the strip, with a little room either side.</summary>
    public void ZoomTo(double start, double end)
    {
        if (Preview is not { Length: > 0 } p) return;
        double margin = Math.Max(HighlightPreview.ChunkSeconds * 2, (end - start) * 0.2);
        _viewLength = Math.Clamp(end - start + (2 * margin), Math.Min(MinimumView, p.Length), p.Length);
        _viewStart = start - margin;
        ClampView();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClampView()
    {
        if (Preview is not { Length: > 0 } p) { _viewStart = 0; _viewLength = 0; return; }
        if (_viewLength >= p.Length - 0.001) _viewLength = 0;
        _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, p.Length - ViewLength));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Preview is not { Length: > 0 }) return;

        double x = e.GetPosition(this).X;
        bool pan = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);
        double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;

        if (pan) Pan(-delta * 0.15);
        else Zoom(Math.Pow(1.5, delta), x);

        e.Handled = true;
    }

    private IEnumerable<PreviewRun> KeptRuns() => Cutting ? Preview?.Runs ?? Array.Empty<PreviewRun>() : Array.Empty<PreviewRun>();

    private PreviewRun? RunAt(double x) =>
        KeptRuns().FirstOrDefault(r => x >= X(r.Span.Start) && x <= X(r.Span.End));

    /// <summary>Automatic pieces, or parts of them, that the edits have dropped.</summary>
    private IEnumerable<(int First, int Last)> Dropped()
    {
        if (Preview is not { } p || !Cutting || !ShowsAutomatic) yield break;

        var kept = new HashSet<int>(p.Runs.SelectMany(r => Enumerable.Range(r.FirstChunk, r.LastChunk - r.FirstChunk + 1)));

        foreach (PreviewRun auto in p.AutomaticRuns)
        {
            int? from = null;
            for (int c = auto.FirstChunk; c <= auto.LastChunk + 1; c++)
            {
                bool gone = c <= auto.LastChunk && !kept.Contains(c);
                if (gone && from is null) from = c;
                if (!gone && from is { } f) { yield return (f, c - 1); from = null; }
            }
        }
    }

    private (int First, int Last)? DroppedAt(double x) =>
        Dropped().Select(d => ((int, int)?)d).FirstOrDefault(d =>
        {
            PreviewSpan span = Preview!.SpanOf(d!.Value.Item1, d.Value.Item2);
            return x >= X(span.Start) && x <= X(span.End);
        });

    // ------------------------------------------------------------------ gestures

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!Editable || Preview is not { Length: > 0 }) return;

        Focus();
        Point at = e.GetPosition(this);
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;

        if (props.IsRightButtonPressed)
        {
            // Right-click drops the piece under the pointer, selected or not.
            if (RunAt(at.X) is { } run) Raise(new ChunkSpan(run.FirstChunk, run.LastChunk), SectionAction.Drop);
            e.Handled = true;
            return;
        }

        if (!props.IsLeftButtonPressed) return;

        _pressedAt = at;
        _moved = false;

        if (_selected is { } s && Math.Abs(at.X - X(s.Span.Start)) <= Grab)
        {
            _gesture = Gesture.ResizeStart;
            _anchor = s.LastChunk;
        }
        else if (_selected is { } t && Math.Abs(at.X - X(t.Span.End)) <= Grab)
        {
            _gesture = Gesture.ResizeEnd;
            _anchor = t.FirstChunk;
        }
        else
        {
            _gesture = Gesture.Marking;
            _anchor = ChunkAtX(at.X);
        }

        _current = ChunkAtX(at.X);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Preview is not { Length: > 0 } preview) return;

        Point at = e.GetPosition(this);
        int chunk = ChunkAtX(at.X);
        PreviewSpan span = preview.SpanOf(chunk, chunk);
        ToolTip.SetTip(this, $"{Clock(SecondsAt(at.X))}  ·  chunk {chunk} ({Clock(span.Start)}-{Clock(span.End)})");

        if (_gesture == Gesture.None) return;

        if (Math.Abs(at.X - _pressedAt.X) > DragThreshold) _moved = true;
        if (_moved && chunk != _current)
        {
            _current = chunk;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_gesture == Gesture.None) return;

        Gesture gesture = _gesture;
        _gesture = Gesture.None;
        e.Pointer.Capture(null);
        e.Handled = true;

        if (!_moved)
        {
            Click(_pressedAt.X);
            return;
        }

        int a = Math.Min(_anchor, _current), b = Math.Max(_anchor, _current);

        if (gesture == Gesture.Marking)
        {
            Raise(new ChunkSpan(a, b), SectionAction.Keep);

            // The section just marked is the one most likely to be played or adjusted next.
            _selected = Preview?.Runs.FirstOrDefault(r => r.FirstChunk <= a && r.LastChunk >= a);
            InvalidateVisual();
            return;
        }

        // An edge pulled: keep what it grew over, drop what it pulled back from.
        PreviewRun run = _selected!;
        int oldFirst = run.FirstChunk, oldLast = run.LastChunk;
        int newFirst = gesture == Gesture.ResizeStart ? Math.Min(_current, oldLast) : oldFirst;
        int newLast = gesture == Gesture.ResizeEnd ? Math.Max(_current, oldFirst) : oldLast;

        if (newFirst < oldFirst) Raise(new ChunkSpan(newFirst, oldFirst - 1), SectionAction.Keep);
        if (newFirst > oldFirst) Raise(new ChunkSpan(oldFirst, newFirst - 1), SectionAction.Drop);
        if (newLast > oldLast) Raise(new ChunkSpan(oldLast + 1, newLast), SectionAction.Keep);
        if (newLast < oldLast) Raise(new ChunkSpan(newLast + 1, oldLast), SectionAction.Drop);
    }

    private void Click(double x)
    {
        if (RunAt(x) is { } run)
        {
            _selected = ReferenceEquals(_selected, run) ? null : run;
            InvalidateVisual();
        }
        else if (DroppedAt(x) is { } dropped)
        {
            Raise(new ChunkSpan(dropped.First, dropped.Last), SectionAction.Restore);
        }
        else
        {
            _selected = null;
            InvalidateVisual();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Editable) return;

        if (e.Key is Key.Delete or Key.Back && _selected is { } run)
        {
            _selected = null;
            Raise(new ChunkSpan(run.FirstChunk, run.LastChunk), SectionAction.Drop);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _selected is not null)
        {
            _selected = null;
            InvalidateVisual();
            e.Handled = true;
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            Fit();
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add)
        {
            Zoom(2, Bounds.Width / 2);
            e.Handled = true;
        }
        else if (e.Key is Key.OemMinus or Key.Subtract)
        {
            Zoom(0.5, Bounds.Width / 2);
            e.Handled = true;
        }
    }

    private void Raise(ChunkSpan span, SectionAction action) =>
        SectionEdited?.Invoke(this, new SectionEditEventArgs(span, action));

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    // ------------------------------------------------------------------ drawing

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush
            ? brush
            : fallback;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        IBrush track = Brush("Track", Brushes.Black);
        IBrush line = Brush("Line", Brushes.Gray);
        IBrush mute = Brush("Mute", Brushes.Gray);

        context.DrawRectangle(track, new Pen(line), bounds.Deflate(0.5), 5, 5);

        if (Preview is not { Length: > 0 } preview) return;

        using DrawingContext.PushedState clip = context.PushClip(bounds.Deflate(1));

        double top = 1, height = bounds.Height - 6;

        // The chunk grid, where there is room to see it: the only places a cut can land.
        double chunkWidth = HighlightPreview.ChunkSeconds * Scale;
        if (chunkWidth >= 6)
        {
            var grid = new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0x8F, 0xA3, 0xBD)), 1);
            int firstVisible = Math.Max(1, (int)(_viewStart / HighlightPreview.ChunkSeconds));
            int lastVisible = Math.Min(preview.ChunkCount - 1, (int)((_viewStart + ViewLength) / HighlightPreview.ChunkSeconds) + 1);
            for (int c = firstVisible; c <= lastVisible; c++)
            {
                double x = Math.Round(X(c * HighlightPreview.ChunkSeconds)) + 0.5;
                context.DrawLine(grid, new Point(x, top), new Point(x, top + height));
            }
        }

        // Zoomed in: a bar along the top says which part of the clip is on show.
        if (IsZoomed)
        {
            double from = _viewStart / preview.Length * bounds.Width;
            double width = Math.Max(4, ViewLength / preview.Length * bounds.Width);
            context.DrawRectangle(Brush("Mute", Brushes.Gray), null, new Rect(from, 1, width, 2));
        }

        // The match, as a thin rule along the bottom.
        var matchPen = new Pen(new SolidColorBrush(Color.Parse("#3A5679")), 3);
        foreach (PreviewSpan match in preview.Matches)
            context.DrawLine(matchPen, new Point(X(match.Start), bounds.Bottom - 3), new Point(X(match.End), bounds.Bottom - 3));

        if (Cutting)
        {
            IBrush keep = new SolidColorBrush(Color.FromArgb(0x55, 0x2F, 0x8F, 0xD1));
            IBrush framing = new SolidColorBrush(Color.FromArgb(0x44, 0x8F, 0xA3, 0xBD));
            var edge = new Pen(new SolidColorBrush(Color.Parse("#2F8FD1")), 1);

            foreach (PreviewRun run in preview.Runs)
            {
                var rect = new Rect(X(run.Span.Start), top, Math.Max(2, X(run.Span.End) - X(run.Span.Start)), height);
                bool framingOnly = run.Kind is RunKind.Intro or RunKind.Outro;
                context.DrawRectangle(framingOnly ? framing : keep, framingOnly ? null : edge, rect);
            }

            // Dropped automatic pieces: dashed, so they can be found and clicked back.
            var dashed = new Pen(mute, 1, new DashStyle(new double[] { 3, 3 }, 0));
            foreach ((int first, int last) in Dropped())
            {
                PreviewSpan span = preview.SpanOf(first, last);
                context.DrawRectangle(null, dashed, new Rect(X(span.Start) + 0.5, top + 0.5, Math.Max(2, X(span.End) - X(span.Start)) - 1, height - 1));
            }

            if (_selected is { } selected)
            {
                var ring = new Pen(Brush("Ink", Brushes.White), 2);
                var rect = new Rect(X(selected.Span.Start), top, Math.Max(2, X(selected.Span.End) - X(selected.Span.Start)), height);
                context.DrawRectangle(null, ring, rect.Deflate(1));

                // Handles on both edges, the grab points for a resize.
                foreach (double x in new[] { rect.Left, rect.Right })
                    context.DrawRectangle(Brush("Ink", Brushes.White), null, new Rect(x - 2, top + (height / 2) - 8, 4, 16), 2, 2);
            }
        }

        // The section being dragged out or resized, snapped as it goes.
        if (_gesture != Gesture.None && _moved)
        {
            int a = Math.Min(_anchor, _current), b = Math.Max(_anchor, _current);
            PreviewSpan span = preview.SpanOf(a, b);
            var rect = new Rect(X(span.Start), top, Math.Max(2, X(span.End) - X(span.Start)), height);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                new Pen(Brush("Ink", Brushes.White), 1, new DashStyle(new double[] { 4, 2 }, 0)), rect);
        }

        IBrush kill = Brush("Kill", Brushes.OrangeRed);
        foreach (PreviewFight f in preview.Fights)
        {
            double x = X(f.Span.Start);
            double width = Math.Max(2, X(f.Span.End) - x);
            // Taller for more kills, so an ace stands out from a single.
            double tall = Math.Min(height - 8, 10 + (f.Kills * 3));
            var rect = new Rect(x - 1, top + ((height - tall) / 2), width, tall);
            context.DrawRectangle(f.Kept || !Cutting ? kill : mute, null, rect, 1, 1);
        }
    }
}
