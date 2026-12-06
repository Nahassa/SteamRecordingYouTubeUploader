using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SteamClipRemuxer.Core.Highlights;
using SteamClipRemuxer.Core.Steam;

namespace SteamClipRemuxer.Gui;

/// <summary>
/// The clip as a strip: where the match is on, where each fight happened, and which stretches a
/// reel keeps with the options as they stand. Redrawn as min kills, intro and outro change, so
/// what a run will contain is seen before a run is spent finding out.
/// </summary>
public sealed class KillTimeline : Control
{
    public static readonly StyledProperty<HighlightPreview?> PreviewProperty =
        AvaloniaProperty.Register<KillTimeline, HighlightPreview?>(nameof(Preview));

    /// <summary>False when the clip is set to whole: the fights are still drawn, nothing is cut.</summary>
    public static readonly StyledProperty<bool> CuttingProperty =
        AvaloniaProperty.Register<KillTimeline, bool>(nameof(Cutting), true);

    static KillTimeline()
    {
        AffectsRender<KillTimeline>(PreviewProperty, CuttingProperty);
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

    public KillTimeline()
    {
        Height = 40;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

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

        double scale = bounds.Width / preview.Length;
        double X(double seconds) => Math.Clamp(seconds * scale, 0, bounds.Width);

        // The match, as a thin rule along the bottom.
        var matchPen = new Pen(new SolidColorBrush(Color.Parse("#3A5679")), 3);
        foreach (PreviewSpan match in preview.Matches)
            context.DrawLine(matchPen, new Point(X(match.Start), bounds.Bottom - 3), new Point(X(match.End), bounds.Bottom - 3));

        if (Cutting)
        {
            var fight = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x66, 0x2F, 0x8F, 0xD1), 0),
                    new GradientStop(Color.FromArgb(0x66, 0x8A, 0x5B, 0xB0), 1),
                },
            };
            IBrush framing = new SolidColorBrush(Color.FromArgb(0x44, 0x8F, 0xA3, 0xBD));
            var edge = new Pen(new SolidColorBrush(Color.Parse("#2F8FD1")), 1);

            foreach (PreviewRun run in preview.Runs)
            {
                var rect = new Rect(X(run.Span.Start), 1, Math.Max(2, X(run.Span.End) - X(run.Span.Start)), bounds.Height - 6);
                context.DrawRectangle(run.Kind == RunKind.Fight ? fight : framing,
                    run.Kind == RunKind.Fight ? edge : null, rect);
            }
        }

        IBrush kill = Brush("Kill", Brushes.OrangeRed);
        foreach (PreviewFight f in preview.Fights)
        {
            double x = X(f.Span.Start);
            double width = Math.Max(2, X(f.Span.End) - x);
            // Taller for more kills, so an ace stands out from a single.
            double height = Math.Min(bounds.Height - 14, 10 + (f.Kills * 3));
            var rect = new Rect(x - 1, (bounds.Height - 4 - height) / 2, width, height);
            context.DrawRectangle(f.Kept || !Cutting ? kill : mute, null, rect, 1, 1);
        }
    }
}
