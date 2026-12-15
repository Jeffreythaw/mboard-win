using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MBoard.Core;
// Explicit aliases: the project enables both WPF and WinForms, so these names must never resolve to System.Drawing.
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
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
    private bool _horizontal;
    private bool _popupSmart = true;
    private int? _stableX;
    private PopupPlacement.Rect _anchor;
    private PopupPlacement.Rect? _lastGoodCaret;
    private DispatcherTimer? _recheckTimer;
    private int _recheckPass;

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

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    /// <param name="caretLeft">Composition / caret left edge in physical screen pixels (from TSF GetTextExt).</param>
    /// <param name="caretBottom">Bottom of the caret line in physical screen pixels.</param>
    /// <param name="caretHeight">Line height in physical pixels.</param>
    /// <param name="popupLayout">Horizontal (default) or Vertical; rewrite/grammar/action force vertical.</param>
    /// <param name="popupSmart">Stable X + maintain-above hysteresis.</param>
    public void ShowCandidates(
        IReadOnlyList<SuggestionItem> items,
        int caretLeft,
        int caretBottom,
        int caretHeight,
        int? selectedIndex,
        string popupLayout = "Horizontal",
        bool popupSmart = true)
    {
        _items = items;
        _selectedIndex = selectedIndex;
        _popupSmart = popupSmart;

        if (items.Count == 0)
        {
            CancelRecheck();
            Hide();
            return;
        }

        bool wantsWrap = items.Any(i =>
            i.Kind is CandidateKind.RewriteVariant or CandidateKind.Grammar or CandidateKind.Action);
        bool wasHorizontal = _horizontal;
        _horizontal = !wantsWrap && !string.Equals(popupLayout, "Vertical", StringComparison.OrdinalIgnoreCase);

        RowsPanel.Orientation = _horizontal ? Orientation.Horizontal : Orientation.Vertical;
        RowsPanel.Children.Clear();

        // Compact horizontal bar shows up to 3 slots (Mac CandidatesPanel).
        int showCount = wantsWrap ? items.Count : Math.Min(_horizontal ? 3 : items.Count, items.Count);
        for (int i = 0; i < showCount; i++)
        {
            var item = items[i];
            bool isActive = _selectedIndex.HasValue && _selectedIndex.Value == i;
            bool isDefaultTab = !_selectedIndex.HasValue && i == 0;

            var rowBg = isActive
                ? new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xE5))
                : isDefaultTab
                    ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF))
                    : Brushes.Transparent;

            bool isActionRow = item.Kind == CandidateKind.Action;
            bool longText = item.Kind is CandidateKind.RewriteVariant or CandidateKind.Grammar or CandidateKind.Action;

            if (_horizontal)
            {
                string aiBadge = item.IsAI ? "✦ " : "";
                string key = isActive ? "⏎" : isDefaultTab ? "⇥" : "";
                string label = item.Label is { Length: > 0 } l && item.Kind != CandidateKind.Replace ? l + " " : "";
                string hintText = $"{aiBadge}{label}{key}".Trim();

                var stack = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(8, 4, 8, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                stack.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontFamily = _burmeseFont,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 160
                });
                if (hintText.Length > 0)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = hintText,
                        FontSize = 11,
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = item.IsAI
                            ? new SolidColorBrush(Color.FromRgb(0xC0, 0x84, 0xFC))
                            : new SolidColorBrush(Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF))
                    });
                }

                var border = new Border
                {
                    Background = rowBg,
                    CornerRadius = new CornerRadius(7),
                    Child = stack,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0)
                };
                border.MouseLeftButtonDown += (_, _) => CandidateClicked?.Invoke(item);
                RowsPanel.Children.Add(border);
            }
            else
            {
                var grid = new Grid { Margin = new Thickness(6, 4, 6, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
        }

        if (!IsVisible || wasHorizontal != _horizontal) _stableX = null;
        if (!IsVisible) Show();
        UpdateLayout();

        var caret = ResolveCaret(caretLeft, caretBottom, caretHeight);
        _anchor = caret;
        PlaceNearCaret(caret, preferAbove: false);
        ScheduleAnchorRecheck();
    }

    private PopupPlacement.Rect ResolveCaret(int caretLeft, int caretBottom, int caretHeight)
    {
        var screens = ScreenRects();
        var reported = PopupPlacement.Rect.FromCaretBottom(caretLeft, caretBottom, Math.Max(caretHeight, 0));
        GetCursorPos(out var pt);
        var resolved = CaretResolver.Resolve(
            reported,
            _lastGoodCaret,
            new PopupPlacement.Point(pt.X, pt.Y),
            screens);
        if (CaretResolver.IsUsable(resolved, screens))
            _lastGoodCaret = resolved;
        return resolved;
    }

    private static List<PopupPlacement.Rect> ScreenRects()
    {
        var list = new List<PopupPlacement.Rect>();
        foreach (var s in System.Windows.Forms.Screen.AllScreens)
        {
            var b = s.Bounds;
            list.Add(new PopupPlacement.Rect(b.Left, b.Top, b.Width, b.Height));
        }
        return list;
    }

    private PopupPlacement.Rect WorkingAreaNear(PopupPlacement.Rect caret)
    {
        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point(caret.Left, Math.Max(caret.Bottom - 1, caret.Top)));
        var a = screen.WorkingArea;
        // Inset like Mac CandidatesPanel (visibleFrame.insetBy 4).
        return new PopupPlacement.Rect(a.Left + 4, a.Top + 4, Math.Max(1, a.Width - 8), Math.Max(1, a.Height - 8));
    }

    /// <summary>
    /// Position in physical pixels with SetWindowPos; never cover the caret line
    /// (port of Mac PopupPlacement / CandidatesPanel.placedOrigin).
    /// </summary>
    private void PlaceNearCaret(PopupPlacement.Rect caret, bool preferAbove)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        GetWindowRect(hwnd, out var wr);
        int width = Math.Max(1, wr.Right - wr.Left);
        int height = Math.Max(1, wr.Bottom - wr.Top);
        var size = new PopupPlacement.Size(width, height);
        var visible = WorkingAreaNear(caret);

        bool smart = _popupSmart && _horizontal;
        if (!smart || _stableX is null || Math.Abs(_stableX.Value - caret.Left) > 96)
            _stableX = caret.Left;

        // Maintain above when already parked just above the line (Mac hysteresis).
        bool maintainAbove = preferAbove;
        if (!preferAbove && smart && IsVisible)
        {
            GetWindowRect(hwnd, out var cur);
            var frame = new PopupPlacement.Rect(cur.Left, cur.Top, cur.Right - cur.Left, cur.Bottom - cur.Top);
            if (frame.Bottom <= caret.Top
                && caret.Top - frame.Bottom <= 18
                && !PopupPlacement.OverlapsLine(frame, caret))
                maintainAbove = true;
        }

        var origin = PopupPlacement.ClampedOrigin(size, caret, visible, maintainAbove, _stableX);
        SetWindowPos(hwnd, HWND_TOPMOST, origin.X, origin.Y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Chromium / Excel / Electron often answer GetTextExt one keystroke late; re-read the
    /// system caret shortly after show and move if the line changed or we cover it.
    /// </summary>
    private void ScheduleAnchorRecheck()
    {
        CancelRecheck();
        _recheckPass = 0;
        _recheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _recheckTimer.Tick += (_, _) => RecheckAnchor();
        _recheckTimer.Start();
    }

    private void CancelRecheck()
    {
        if (_recheckTimer is null) return;
        _recheckTimer.Stop();
        _recheckTimer = null;
    }

    private void RecheckAnchor()
    {
        if (!IsShowing)
        {
            CancelRecheck();
            return;
        }

        if (TryReadGuiCaret(out var fresh) && CaretResolver.IsPlausible(fresh))
        {
            var screens = ScreenRects();
            if (CaretResolver.IsUsable(fresh, screens))
                _lastGoodCaret = fresh;

            var hwnd = new WindowInteropHelper(this).Handle;
            GetWindowRect(hwnd, out var cur);
            var frame = new PopupPlacement.Rect(cur.Left, cur.Top, cur.Right - cur.Left, cur.Bottom - cur.Top);
            if (Math.Abs(fresh.Top - _anchor.Top) > 3
                || Math.Abs(fresh.Bottom - _anchor.Bottom) > 3
                || PopupPlacement.OverlapsLine(frame, fresh))
            {
                _anchor = fresh;
                PlaceNearCaret(fresh, preferAbove: false);
            }
        }

        _recheckPass++;
        if (_recheckPass >= 2)
        {
            CancelRecheck();
            return;
        }
        // Second pass at +0.3s (Mac scheduleAnchorRecheck again:true).
        if (_recheckTimer is not null)
            _recheckTimer.Interval = TimeSpan.FromMilliseconds(300);
    }

    private static bool TryReadGuiCaret(out PopupPlacement.Rect caret)
    {
        caret = default;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        uint tid = GetWindowThreadProcessId(fg, out _);
        var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(tid, ref gti) || gti.hwndCaret == IntPtr.Zero) return false;
        var pt = new POINT { X = gti.rcCaret.Left, Y = gti.rcCaret.Top };
        if (!ClientToScreen(gti.hwndCaret, ref pt)) return false;
        int h = gti.rcCaret.Bottom - gti.rcCaret.Top;
        int w = Math.Max(0, gti.rcCaret.Right - gti.rcCaret.Left);
        caret = new PopupPlacement.Rect(pt.X, pt.Y, w, h > 0 ? h : 20);
        return true;
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelRecheck();
        base.OnClosed(e);
    }
}
