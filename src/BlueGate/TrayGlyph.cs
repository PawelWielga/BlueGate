using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BlueGate;

// Original 24-unit vector glyph. No external icon/font dependencies.
// Outline headphones with a compact Bluetooth rune in the center.
internal static class TrayGlyph
{
    internal static bool UsesLightTaskbar()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme", 0) is int value && value != 0;
        }
        catch { return false; }
    }

    internal static Icon Create(bool lightTaskbar, int size)
    {
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(size / 24f, size / 24f);
            var ink = lightTaskbar ? Color.FromArgb(25, 25, 25) : Color.White;
            using var pen = new Pen(ink, 1.8f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            using var arch = new GraphicsPath();
            arch.AddBezier(3.2f, 15, 3.2f, 7.6f, 5.6f, 3, 12, 3);
            arch.AddBezier(12, 3, 18.4f, 3, 20.8f, 7.6f, 20.8f, 15);
            g.DrawPath(pen, arch);
            using var fill = new SolidBrush(ink);
            g.FillRectangle(fill, 2.2f, 13, 3.7f, 7);
            g.FillRectangle(fill, 18.1f, 13, 3.7f, 7);
            using var rune = new Pen(ink, 1.55f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            g.DrawLines(rune, new PointF[] {
                new(12, 7.6f), new(15.1f, 10.4f), new(9.1f, 16.3f)
            });
            g.DrawLines(rune, new PointF[] {
                new(9.1f, 10.5f), new(15.1f, 16.3f), new(12, 19.1f), new(12, 7.6f)
            });
        }
        IntPtr handle = bitmap.GetHicon();
        if (handle == IntPtr.Zero) throw new InvalidOperationException("Unable to create BlueGate tray icon.");
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
