using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace HappKillSwitch.Tray;

/// <summary>A shield in the state colour, drawn at the tray size of the current DPI.</summary>
internal sealed partial class TrayIcons : IDisposable
{
    private readonly Dictionary<TrayLevel, Icon> icons;

    public TrayIcons()
    {
        int size = SystemInformation.SmallIconSize.Width;
        icons = new()
        {
            [TrayLevel.Green] = Draw(size, Color.FromArgb(0x1E, 0xA4, 0x4A), Mark.Check),
            [TrayLevel.Yellow] = Draw(size, Color.FromArgb(0xF2, 0xB1, 0x00), Mark.Dash),
            [TrayLevel.Red] = Draw(size, Color.FromArgb(0xD9, 0x30, 0x25), Mark.Cross),
            [TrayLevel.Gray] = Draw(size, Color.FromArgb(0x8A, 0x8F, 0x98), Mark.Dash),
        };
    }

    private enum Mark { Check, Dash, Cross }

    public Icon this[TrayLevel level] => icons[level];

    public void Dispose()
    {
        foreach (var icon in icons.Values)
        {
            icon.Dispose();
        }
    }

    private static Icon Draw(int size, Color fill, Mark mark)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = size;
            using var shield = new GraphicsPath();
            shield.AddLines(new PointF[] { new(s * .5f, s * .03f), new(s * .92f, s * .18f), new(s * .92f, s * .45f) });
            shield.AddBezier(s * .92f, s * .45f, s * .92f, s * .72f, s * .72f, s * .88f, s * .5f, s * .97f);
            shield.AddBezier(s * .5f, s * .97f, s * .28f, s * .88f, s * .08f, s * .72f, s * .08f, s * .45f);
            shield.AddLines(new PointF[] { new(s * .08f, s * .45f), new(s * .08f, s * .18f) });
            shield.CloseFigure();
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, shield);
            }

            using var dark = new Pen(ControlPaint.Dark(fill, .2f), Math.Max(1f, s / 16f));
            g.DrawPath(dark, shield);

            using var pen = new Pen(Color.White, Math.Max(1.5f, s / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            switch (mark)
            {
                case Mark.Check:
                    g.DrawLines(pen, new PointF[] { new(s * .3f, s * .5f), new(s * .45f, s * .65f), new(s * .72f, s * .36f) });
                    break;
                case Mark.Cross:
                    g.DrawLine(pen, s * .33f, s * .33f, s * .67f, s * .67f);
                    g.DrawLine(pen, s * .67f, s * .33f, s * .33f, s * .67f);
                    break;
                default:
                    g.DrawLine(pen, s * .32f, s * .5f, s * .68f, s * .5f);
                    break;
            }
        }

        // FromHandle does not own the handle: clone (CopyIcon) and free the original.
        IntPtr handle = bmp.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr handle);
}
