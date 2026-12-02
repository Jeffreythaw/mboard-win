using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MBoard.Core;

namespace MBoard.Server;

public partial class CandidateWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly FontFamily _burmeseFont;
    private IReadOnlyList<SuggestionItem> _items = Array.Empty<SuggestionItem>();
    private int? _selectedIndex;

    public event Action<SuggestionItem>? CandidateClicked;

    public bool IsShowing => IsVisible && _items.Count > 0;

    public CandidateWindow()
    {
        InitializeComponent();

        var fontDir = Path.Combine(AppContext.BaseDirectory, "resources");
        _burmeseFont = File.Exists(Path.Combine(fontDir, "MasterpieceYayChanZin.ttf"))
            ? new FontFamily(new Uri(fontDir + Path.DirectorySeparatorChar), "./#Masterpiece Yay Chan Zin")
            : new FontFamily("Segoe UI");

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    public void ShowCandidates(IReadOnlyList<SuggestionItem> items, int screenX, int screenY, int? selectedIndex)
    {
        _items = items;
        _selectedIndex = selectedIndex;

        if (items.Count == 0)
        {
            Hide();
            return;
        }

        RowsPanel.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int idx = i;
            bool isActive = _selectedIndex.HasValue && _selectedIndex.Value == i;
            bool isDefaultTab = !_selectedIndex.HasValue && i == 0;

            var rowBg = isActive
                ? new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xE5))
                : isDefaultTab
                    ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF))
                    : Brushes.Transparent;

            var grid = new Grid { Margin = new Thickness(6, 4, 6, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var num = new TextBlock
            {
                Text = (i + 1).ToString(),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF))
            };
            Grid.SetColumn(num, 0);

            var word = new TextBlock
            {
                Text = item.Title,
                FontFamily = _burmeseFont,
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.White,
                Margin = new Thickness(4, 0, 12, 0)
            };
            Grid.SetColumn(word, 1);

            string aiBadge = item.IsAI ? "✦ " : "";
            string hintText = isActive ? $"{aiBadge}⏎" : isDefaultTab ? $"{aiBadge}⇥" : (item.IsAI ? "✦" : "");
            var hint = new TextBlock
            {
                Text = hintText,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = item.IsAI
                    ? new SolidColorBrush(Color.FromRgb(0xC0, 0x84, 0xFC))
                    : new SolidColorBrush(Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF))
            };
            Grid.SetColumn(hint, 2);

            grid.Children.Add(num);
            grid.Children.Add(word);
            grid.Children.Add(hint);

            var border = new Border
            {
                Background = rowBg,
                CornerRadius = new CornerRadius(5),
                Child = grid,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            border.MouseLeftButtonDown += (_, _) => CandidateClicked?.Invoke(item);
            RowsPanel.Children.Add(border);
        }

        // Convert physical screen pixels to WPF DIPs
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        Left = screenX * dpiX;
        Top = (screenY + 26) * dpiY;

        if (!IsVisible) Show();
    }
}
