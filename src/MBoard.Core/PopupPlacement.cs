namespace MBoard.Core;

/// <summary>
/// Pure geometry for the suggestion bar in Windows physical screen pixels (Y grows downward).
/// Port of mboard-mac <c>PopupPlacement.swift</c> with the Mac Y-up math flipped.
/// </summary>
public static class PopupPlacement
{
    public const int Gap = 12;

    /// <summary>Axis-aligned rectangle in physical screen pixels.</summary>
    public readonly record struct Rect(int Left, int Top, int Width, int Height)
    {
        public int Right => Left + Math.Max(0, Width);
        public int Bottom => Top + Math.Max(0, Height);
        public int MidX => Left + Width / 2;
        public int MidY => Top + Height / 2;

        public static Rect FromCaretBottom(int left, int bottom, int height, int width = 2)
        {
            int h = Math.Max(0, height);
            return new Rect(left, bottom - h, Math.Max(0, width), h);
        }
    }

    public readonly record struct Size(int Width, int Height);
    public readonly record struct Point(int X, int Y);

    /// <summary>
    /// Combines the caret rectangle with the composition rectangle so a stale Chromium/Excel
    /// caret one line above the text being typed never covers the current line.
    /// </summary>
    public static Rect Anchor(Rect caret, Rect? composition)
    {
        if (composition is not Rect c || c.Height < 4 || c.Height > 120) return caret;
        int lines = Math.Max(caret.Height, c.Height);
        int apart = Math.Max(c.Top - caret.Bottom, caret.Top - c.Bottom);
        if (apart > 3 * lines) return c; // caret answer is about another place
        int top = Math.Min(caret.Top, c.Top);
        int bottom = Math.Max(caret.Bottom, c.Bottom);
        return new Rect(caret.Left, top, caret.Width, bottom - top);
    }

    /// <summary>
    /// Some hosts report the caret with the line's top edge as the bottom of the rect
    /// (one line too high). When the host's line-height rect sits directly below that answer
    /// with the same height, snap onto the real line.
    /// </summary>
    public static Rect CorrectTopOrigin(Rect caret, Rect? line)
    {
        if (line is not Rect l || l.Height < 4 || caret.Height < 4) return caret;
        if (Math.Abs(caret.Bottom - l.Top) > 1.5) return caret;
        if (Math.Abs(caret.Height - l.Height) > Math.Max(2, 0.1 * l.Height)) return caret;
        return new Rect(caret.Left, l.Top, caret.Width, l.Height);
    }

    /// <summary>
    /// Grow a short composition caret to the full line height when <paramref name="line"/>
    /// overlaps vertically (large fonts in Notepad / Word). Far-away or huge answers are ignored.
    /// </summary>
    public static Rect ExpandToLine(Rect caret, Rect? line)
    {
        if (line is not Rect l || l.Height < 4 || l.Height > 400) return caret;
        if (l.Top >= caret.Bottom || l.Bottom <= caret.Top) return caret;
        if (l.Height <= caret.Height) return caret;
        int top = Math.Min(caret.Top, l.Top);
        int bottom = Math.Max(caret.Bottom, l.Bottom);
        return new Rect(caret.Left, top, caret.Width, bottom - top);
    }

    /// <summary>
    /// Prefer below the caret line; flip above when there is no room. Never clamp onto the line
    /// when either side fits. When neither fits (large rewrite on a short screen), park on the
    /// side with more room and shift horizontally away from the caret.
    /// </summary>
    public static Point Origin(Size size, Rect caret, Rect visible,
        bool preferAbove = false, int? anchorX = null)
    {
        int x = Math.Max(visible.Left, Math.Min(anchorX ?? caret.Left, visible.Right - size.Width));
        int below = caret.Bottom + Gap;
        int above = caret.Top - Gap - size.Height;
        bool fitsBelow = below + size.Height <= visible.Bottom;
        bool fitsAbove = above >= visible.Top;
        if (preferAbove && fitsAbove) return new Point(x, above);
        if (fitsBelow) return new Point(x, below);
        if (fitsAbove) return new Point(x, above);

        int right = visible.Right - caret.Right;
        int left = caret.Left - visible.Left;
        int side = right > left ? visible.Right - size.Width : visible.Left;
        int roomBelow = caret.Top - visible.Top;
        int roomAbove = visible.Bottom - caret.Bottom;
        int y = roomBelow >= roomAbove ? visible.Top : visible.Bottom - size.Height;
        return new Point(side, Math.Max(visible.Top, Math.Min(y, visible.Bottom - size.Height)));
    }

    /// <summary>Off-screen carets still produce an on-screen bar.</summary>
    public static Point ClampedOrigin(Size size, Rect caret, Rect visible,
        bool preferAbove = false, int? anchorX = null)
    {
        var p = Origin(size, caret, visible, preferAbove, anchorX);
        return new Point(
            Math.Max(visible.Left, Math.Min(p.X, visible.Right - size.Width)),
            Math.Max(visible.Top, Math.Min(p.Y, visible.Bottom - size.Height)));
    }

    public static bool OverlapsLine(Rect frame, Rect caret) =>
        frame.Top < caret.Bottom && frame.Bottom > caret.Top
        && frame.Left < caret.Right + 1 && frame.Right > caret.Left - 1;

    /// <summary>True when the rect's center lies on any provided screen (inset by 1 px).</summary>
    public static bool IsOnScreen(Rect rect, IEnumerable<Rect> screens)
    {
        int mx = rect.MidX, my = rect.MidY;
        foreach (var s in screens)
        {
            if (mx >= s.Left - 1 && mx <= s.Right + 1 && my >= s.Top - 1 && my <= s.Bottom + 1)
                return true;
        }
        return false;
    }
}

/// <summary>
/// Caret usability + last-good / mouse fallbacks (Excel empty/off-screen, Electron stale).
/// </summary>
public static class CaretResolver
{
    /// <summary>Plausible line height; Mac requires 4…120 pt.</summary>
    public static bool IsPlausible(PopupPlacement.Rect r) =>
        r.Height >= 4 && r.Height <= 120;

    public static bool IsUsable(PopupPlacement.Rect r, IReadOnlyList<PopupPlacement.Rect> screens) =>
        IsPlausible(r) && PopupPlacement.IsOnScreen(r, screens);

    /// <summary>
    /// Prefer the reported caret when usable; otherwise last-good; otherwise mouse (height 20).
    /// </summary>
    public static PopupPlacement.Rect Resolve(
        PopupPlacement.Rect reported,
        PopupPlacement.Rect? lastGood,
        PopupPlacement.Point mouse,
        IReadOnlyList<PopupPlacement.Rect> screens)
    {
        if (IsUsable(reported, screens)) return reported;
        if (lastGood is PopupPlacement.Rect good && IsUsable(good, screens)) return good;
        return new PopupPlacement.Rect(mouse.X, mouse.Y, 0, 20);
    }
}
