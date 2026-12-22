using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SptAuth.Host;

/// <summary>
/// A small message window at the bottom right of the screen, above all windows, without focus. Used for crashes,
/// restarts and updates, also while the main window is hidden in the notification area. Plain Avalonia: the host
/// needs no Windows Forms (and so no Windows Desktop runtime). A click opens the main window.
/// </summary>
public sealed class Toast : Window
{
    private static Toast? _current;

    private Toast(string title, string text, bool problem, Action? onClick)
    {
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        CanResize = false;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        Background = AppTheme.Brush("Surface");
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        Content = new Border
        {
            BorderBrush = AppTheme.Brush("Line"),
            BorderThickness = new Thickness(1),
            Child = new DockPanel
            {
                Children =
                {
                    new Border { Width = 4, Background = problem ? new SolidColorBrush(Color.Parse("#E5534B")) : AppTheme.Brush("Accent"), [DockPanel.DockProperty] = Dock.Left },
                    new StackPanel
                    {
                        Margin = new Thickness(16, 12),
                        Spacing = 4,
                        Children =
                        {
                            new TextBlock { Text = "SPT AUTH Host", FontSize = 11, Foreground = AppTheme.Brush("Muted") },
                            new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = AppTheme.Brush("Heading"), TextWrapping = TextWrapping.Wrap },
                            new TextBlock { Text = text, FontSize = 13, Foreground = AppTheme.Brush("Text"), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch },
                        },
                    },
                },
            },
        };
        PointerPressed += (_, _) =>
        {
            Close();
            onClick?.Invoke();
        };
        Title = "SPT AUTH Host";
        // the height is known only after layout (SizeToContent): place again whenever it changes
        Opened += (_, _) => Place();
        SizeChanged += (_, _) => Place();
        DispatcherTimer.RunOnce(() => { if (IsVisible) Close(); }, TimeSpan.FromSeconds(10));
    }

    private void Place()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is null) return;
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        int width = (int)(Bounds.Width * scale), height = (int)(Bounds.Height * scale);
        Position = new PixelPoint(area.Right - width - (int)(16 * scale), area.Bottom - height - (int)(16 * scale));
    }

    /// <summary>Shows a message; a newer one replaces the one on screen.</summary>
    public static void Show(string title, string text, bool problem = false, Action? onClick = null)
    {
        try
        {
            _current?.Close();
            _current = new Toast(title, text, problem, onClick);
            _current.Show();
        }
        catch
        {
            // a message is not worth a crash of the host
        }
    }
}
