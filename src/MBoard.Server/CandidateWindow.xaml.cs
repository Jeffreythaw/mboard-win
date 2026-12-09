using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MBoard.Core;
// Explicit aliases: the project enables both WPF and WinForms, so these names must never resolve to System.Drawing.
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;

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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    /// <param name="caretLeft">Composition / caret left edge in physical screen pixels (from TSF GetTextExt).</param>
    /// <param name="caretBottom">Bottom of the caret line in physical screen pixels.</param>
    /// <param name="caretHeight">Line height in physical pixels, used to flip the popup above the line near the screen bottom.</param>
    public void ShowCandidates(IReadOnlyList<SuggestionItem> items, int caretLeft, int caretBottom, int caretHeight, int? selectedIndex)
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

            bool isActionRow = item.Kind == CandidateKind.Action;
            var num = new TextBlock
            {
                Text = isActionRow ? "✦" : (i + 1).ToString(),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isActionRow
                    ? new SolidColorBrush(Color.FromRgb(0xC0, 0x84, 0xFC))
                    : new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF))
            };
            Grid.SetColumn(num, 0);

            bool longText = item.Kind is CandidateKind.RewriteVariant or CandidateKind.Grammar or CandidateKind.Action;
            var word = new TextBlock
            {
                Text = item.Title,
                FontFamily = _burmeseFont,
                FontSize = isActionRow ? 13 : 16,
                FontStyle = isActionRow ? FontStyles.Italic : FontStyles.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isActionRow ? new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)) : Brushes.White,
                Margin = new Thickness(4, 0, 12, 0),
                TextWrapping = longText ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MaxWidth = longText ? 460 : double.PositiveInfinity,
            };
            Grid.SetColumn(word, 1);

            string aiBadge = item.IsAI && !isActionRow ? "✦ " : "";
            string key = isActive ? "⏎" : isDefaultTab ? "⇥" : "";
            string label = item.Label is { Length: > 0 } l && item.Kind != CandidateKind.Replace ? l + " " : "";
            string hintText = isActionRow ? key : $"{aiBadge}{label}{key}".Trim();
            if (hintText.Length == 0 && item.Kind == CandidateKind.Replace) hintText = "↺";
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

        if (!IsVisible) Show();
        UpdateLayout();
        PlaceNearCaret(caretLeft, caretBottom, caretHeight);
    }

    /// <summary>
    /// Position in physical pixels with SetWindowPos (works on mixed-DPI multi-monitor setups),
    /// keep the popup on the caret's monitor and flip it above the line when there is no room below.
    /// Falls back to the mouse position only when the app reported no caret at all.
    /// </summary>
    private void PlaceNearCaret(int caretLeft, int caretBottom, int caretHeight)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (caretLeft == 0 && caretBottom == 0 && GetCursorPos(out var pt))
        {
            caretLeft = pt.X;
            caretBottom = pt.Y + 20;
        }

        GetWindowRect(hwnd, out var wr);
        int width = Math.Max(1, wr.Right - wr.Left);
        int height = Math.Max(1, wr.Bottom - wr.Top);

        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(caretLeft, Math.Max(caretBottom - 1, 0)));
        var area = screen.WorkingArea; // physical pixels

        int x = caretLeft - 6;
        int y = caretBottom + 4;
        if (y + height > area.Bottom)
            y = caretBottom - Math.Max(caretHeight, 16) - height - 4;
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));

        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
}
