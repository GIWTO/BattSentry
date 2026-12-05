using System.Drawing;
using System.Drawing.Drawing2D;
using BattSentry.Core.Models;

namespace BattSentry.App.Tray;

public static class DynamicIconDrawer
{
    private static readonly PointF[] LightningBolt = [new(16.5f, 9f), new(13f, 16f), new(15.5f, 16f), new(14.5f, 23f), new(19f, 14.5f), new(16.5f, 14.5f)];

    public static nint CreateBatteryIcon(int? level, DeviceCategory category = DeviceCategory.Generic, bool isCharging = false, bool lowAlert = false, bool alertPhase = false)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        // 低电量闪烁亮相位：实心红底 + 白色感叹号
        if (lowAlert && alertPhase)
        {
            using var bg = new SolidBrush(Color.FromArgb(235, 231, 76, 60));
            using var font = new Font("Segoe UI", 19f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(Color.White);
            using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.FillEllipse(bg, 1f, 1f, size - 2f, size - 2f);
            g.DrawString("!", font, fg, new RectangleF(0f, -2f, size, size), fmt);
            return bmp.GetHicon();
        }

        Color arcColor = level switch
        {
            null => Color.FromArgb(128, 128, 128),
            >= 60 => Color.FromArgb(46, 204, 113),
            >= 30 => Color.FromArgb(241, 196, 15),
            _ => Color.FromArgb(231, 76, 60)
        };

        var rect = new RectangleF(3f, 3f, size - 6f, size - 6f);
        using (var trackPen = new Pen(Color.FromArgb(160, 50, 60, 75), 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawEllipse(trackPen, rect);

        if (level is > 0)
        {
            using var arcPen = new Pen(arcColor, 3.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arcPen, rect, -90f, 360f * (level.Value / 100f));
        }

        if (isCharging)
        {
            using var boltBrush = new SolidBrush(Color.White);
            g.FillPolygon(boltBrush, LightningBolt);
        }
        else
        {
            Color glyphColor = Color.FromArgb(215, 235, 240, 245);
            using var pen = new Pen(glyphColor, 1.2f);
            using var brush = new SolidBrush(glyphColor);
            switch (category)
            {
                case DeviceCategory.Mouse:
                    using (var p = RoundedRect(new(12f, 10f, 8f, 12f), 2.5f)) g.DrawPath(pen, p);
                    g.DrawLine(pen, 16f, 10f, 16f, 13f);
                    break;
                case DeviceCategory.Keyboard:
                    using (var p = RoundedRect(new(9.5f, 12f, 13f, 8f), 1.5f)) g.DrawPath(pen, p);
                    g.DrawLine(pen, 12f, 16f, 20f, 16f);
                    break;
                case DeviceCategory.Headset:
                    g.DrawArc(pen, 11f, 10.5f, 10f, 9f, 180f, 180f);
                    g.FillRectangle(brush, 10f, 15f, 2.2f, 4.5f);
                    g.FillRectangle(brush, 19.8f, 15f, 2.2f, 4.5f);
                    break;
                default:
                    if (level == null) g.FillEllipse(brush, 14.5f, 14.5f, 3f, 3f);
                    break;
            }
        }

        return bmp.GetHicon();
    }

    private static GraphicsPath RoundedRect(RectangleF r, float rad)
    {
        float d = rad * 2f;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
