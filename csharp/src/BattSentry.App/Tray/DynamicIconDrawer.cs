using System.Drawing;
using System.Drawing.Drawing2D;
using BattSentry.App.Tray.Interop;
using BattSentry.Core.Models;

namespace BattSentry.App.Tray;

public static class DynamicIconDrawer
{
    /// <param name="level">电量百分比，null 表示未知/休眠。</param>
    /// <param name="category">外设类别（鼠标、键盘、耳机、通用）。</param>
    /// <param name="isLight">浅色任务栏适配（保留参数）。</param>
    /// <param name="isCharging">是否正在充电。</param>
    /// <param name="lowAlert">是否处于低电量提醒状态。</param>
    /// <param name="alertPhase">闪烁的高亮相位：true 时绘制红色感叹号警示图标。</param>
    public static nint CreateBatteryIcon(
        int? level,
        DeviceCategory category,
        bool isLight = false,
        bool isCharging = false,
        bool lowAlert = false,
        bool alertPhase = false)
    {
        const int size = 32;
        using var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        // 低电量闪烁的「亮」相位：实心红底 + 白色感叹号，远距离一眼可见
        if (lowAlert && alertPhase)
        {
            using var alertBrush = new SolidBrush(Color.FromArgb(235, 231, 76, 60));
            g.FillEllipse(alertBrush, 1f, 1f, size - 2f, size - 2f);

            using var font = new Font("Segoe UI", 19f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.White);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString("!", font, textBrush, new RectangleF(0f, -2f, size, size), format);

            return bitmap.GetHicon();
        }

        Color trackColor = isLight ? Color.FromArgb(160, 210, 215, 225) : Color.FromArgb(160, 50, 60, 75);
        Color arcColor;

        if (level == null)
        {
            arcColor = Color.FromArgb(128, 128, 128); // 休眠灰色
        }
        else if (level >= 60)
        {
            arcColor = Color.FromArgb(46, 204, 113); // 绿色
        }
        else if (level >= 30)
        {
            arcColor = Color.FromArgb(241, 196, 15); // 黄色
        }
        else
        {
            arcColor = Color.FromArgb(231, 76, 60); // 红色
        }

        const float stroke = 3.5f;
        const float margin = 3.0f;
        var rect = new RectangleF(margin, margin, size - margin * 2, size - margin * 2);

        // 绘制背景底轨
        using var trackPen = new Pen(trackColor, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawEllipse(trackPen, rect);

        // 绘制电量弧度
        if (level.HasValue && level.Value > 0)
        {
            float sweepAngle = 360f * (level.Value / 100f);
            using var arcPen = new Pen(arcColor, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(arcPen, rect, -90f, sweepAngle);
        }

        // 中心视觉标识：充电闪电 > 设备类型微剪影 > 状态微点
        if (isCharging)
        {
            // 充电状态绘制白色闪电矢量
            using var boltBrush = new SolidBrush(Color.White);
            PointF[] bolt =
            [
                new(16.5f, 9f),
                new(13.0f, 16f),
                new(15.5f, 16f),
                new(14.5f, 23f),
                new(19.0f, 14.5f),
                new(16.5f, 14.5f)
            ];
            g.FillPolygon(boltBrush, bolt);
        }
        else
        {
            Color glyphColor = isLight ? Color.FromArgb(200, 70, 75, 85) : Color.FromArgb(215, 235, 240, 245);
            using var glyphPen = new Pen(glyphColor, 1.2f);
            using var glyphBrush = new SolidBrush(glyphColor);

            switch (category)
            {
                case DeviceCategory.Mouse:
                {
                    // 极简圆角线框鼠标 (12, 10, 8, 12)
                    using var path = CreateRoundedRectanglePath(new RectangleF(12f, 10f, 8f, 12f), 2.5f);
                    g.DrawPath(glyphPen, path);
                    // 滚轮中缝线
                    g.DrawLine(glyphPen, 16f, 10f, 16f, 13f);
                    break;
                }
                case DeviceCategory.Keyboard:
                {
                    // 扁平圆角键盘线框 (9.5, 12, 13, 8)
                    using var path = CreateRoundedRectanglePath(new RectangleF(9.5f, 12f, 13f, 8f), 1.5f);
                    g.DrawPath(glyphPen, path);
                    // 键位中隔线
                    g.DrawLine(glyphPen, 12f, 16f, 20f, 16f);
                    break;
                }
                case DeviceCategory.Headset:
                {
                    // 拱形头梁
                    g.DrawArc(glyphPen, 11f, 10.5f, 10f, 9f, 180f, 180f);
                    // 左右微型耳罩
                    g.FillRectangle(glyphBrush, 10f, 15f, 2.2f, 4.5f);
                    g.FillRectangle(glyphBrush, 19.8f, 15f, 2.2f, 4.5f);
                    break;
                }
                default:
                {
                    if (level == null)
                    {
                        // 休眠或未连接微点
                        g.FillEllipse(glyphBrush, 14.5f, 14.5f, 3f, 3f);
                    }
                    break;
                }
            }
        }

        return bitmap.GetHicon();
    }

    public static nint CreateBatteryIcon(
        int? level,
        bool isLight = false,
        bool isCharging = false,
        bool lowAlert = false,
        bool alertPhase = false)
    {
        return CreateBatteryIcon(level, DeviceCategory.Generic, isLight, isCharging, lowAlert, alertPhase);
    }

    private static GraphicsPath CreateRoundedRectanglePath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = radius * 2f;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
