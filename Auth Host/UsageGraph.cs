using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace SptAuth.Host;

/// <summary>Values of the last minutes, one per second; the oldest falls out.</summary>
public sealed class UsageHistory(int capacity)
{
    private readonly Queue<double> _values = new(capacity);

    public int Capacity => capacity;
    public IReadOnlyCollection<double> Values => _values;
    public double Peak { get; private set; }

    public void Add(double value)
    {
        if (_values.Count == capacity) _values.Dequeue();
        _values.Enqueue(value);
        Peak = Math.Max(Peak, value);
    }

    public void Clear()
    {
        _values.Clear();
        Peak = 0;
    }
}

/// <summary>One line over time with its own scale; the mouse shows the value at a moment.</summary>
public sealed class UsageGraph : Control
{
    private double? _mouse;

    public UsageHistory? History { get; set; }

    /// <summary>Upper end of the scale for the highest value shown.</summary>
    public Func<double, double> Scale { get; set; } = v => v;
    public Func<double, string> Format { get; set; } = v => v.ToString("0", CultureInfo.CurrentCulture);

    public UsageGraph()
    {
        Height = 64;
        ClipToBounds = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _mouse = e.GetPosition(this).X;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _mouse = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double width = Bounds.Width, height = Bounds.Height;
        context.FillRectangle(AppTheme.Brush("Field"), new Rect(0, 0, width, height));
        var grid = new Pen(AppTheme.Brush("Line"), 1);
        using (context.PushOpacity(0.45))
            context.DrawLine(grid, new Point(0, Math.Round(height / 2) + .5), new Point(width, Math.Round(height / 2) + .5));

        var values = History?.Values.ToArray() ?? [];
        double top = Math.Max(Scale(values.Length == 0 ? 0 : values.Max()), 0.0001);
        if (values.Length > 1)
        {
            // the newest value is at the right edge, an unfilled history leaves the left side empty
            double step = width / (History!.Capacity - 1);
            Point At(int i) => new(width - (values.Length - 1 - i) * step, height - 2 - values[i] / top * (height - 4));
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(At(0), false);
                for (int i = 1; i < values.Length; i++) g.LineTo(At(i));
                g.EndFigure(false);
            }
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(At(0).X, height), true);
                for (int i = 0; i < values.Length; i++) g.LineTo(At(i));
                g.LineTo(new Point(width, height));
                g.EndFigure(true);
            }
            var accent = AppTheme.Brush("Accent");
            using (context.PushOpacity(0.16)) context.DrawGeometry(accent, null, area);
            context.DrawGeometry(null, new Pen(accent, 2, lineJoin: PenLineJoin.Round), line);

            if (_mouse is { } x)
            {
                int i = values.Length - 1 - (int)Math.Round((width - x) / step);
                if (i >= 0 && i < values.Length)
                {
                    var p = At(i);
                    context.DrawLine(new Pen(AppTheme.Brush("Muted"), 1), new Point(p.X, 0), new Point(p.X, height));
                    context.DrawEllipse(accent, new Pen(AppTheme.Brush("Field"), 2), p, 5, 5);
                    int ago = values.Length - 1 - i;
                    var text = Label($"{Format(values[i])}  ·  -{ago / 60}:{ago % 60:00}", "Heading");
                    double left = Math.Clamp(p.X - text.Width / 2 - 5, 0, Math.Max(0, width - text.Width - 10));
                    double y = p.Y < height / 2 ? height - text.Height - 5 : 1;
                    context.FillRectangle(AppTheme.Brush("Raised"), new Rect(left, y, text.Width + 10, text.Height + 4));
                    context.DrawText(text, new Point(left + 5, y + 2));
                }
            }
        }
        if (_mouse is null)
        {
            void Corner(FormattedText text, double y)
            {
                // the line may run behind the label
                using (context.PushOpacity(0.75)) context.FillRectangle(AppTheme.Brush("Field"), new Rect(2, y, text.Width + 6, text.Height));
                context.DrawText(text, new Point(5, y));
            }
            Corner(Label(Format(top), "Muted"), 2);
            int span = History?.Capacity ?? 0;
            var start = Label($"-{span / 60}:{span % 60:00}", "Muted");
            Corner(start, height - start.Height - 2);
        }
        context.DrawRectangle(null, grid, new Rect(.5, .5, Math.Max(0, width - 1), Math.Max(0, height - 1)));
    }

    private static FormattedText Label(string text, string brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, AppTheme.Brush(brush));
}
