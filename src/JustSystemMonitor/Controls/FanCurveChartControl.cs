using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Controls;

/// <summary>
/// Plots Temperature (C, X-axis) vs Fan Speed (RPM, Y-axis) curve alongside live operating point.
/// </summary>
public sealed class FanCurveChartControl : FrameworkElement
{
    private List<FanCurvePoint> _points = new();
    private FanCurvePoint? _livePoint;
    private Color _accent = Color.FromRgb(242, 122, 26);

    public void UpdateCurve(List<FanCurvePoint> points, FanCurvePoint? livePoint, Color accent)
    {
        _points = points;
        _livePoint = livePoint;
        _accent = accent;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40) return;

        const double padL = 44;
        const double padR = 14;
        const double padT = 12;
        const double padB = 24;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;

        var bg = new SolidColorBrush(Color.FromArgb(80, 18, 20, 24));
        bg.Freeze();
        dc.DrawRoundedRectangle(bg, null, new Rect(padL, padT, plotW, plotH), 5, 5);

        const double minT = 20, maxT = 100;
        double maxRpm = Math.Max(2200, _points.Count > 0 ? _points.Max(p => p.Rpm) * 1.15 : 2200);
        if (_livePoint.HasValue && _livePoint.Value.Rpm * 1.15 > maxRpm) maxRpm = _livePoint.Value.Rpm * 1.15;

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
        gridPen.Freeze();
        var textBrush = new SolidColorBrush(Color.FromRgb(185, 190, 198));
        textBrush.Freeze();

        for (int t = 30; t <= 90; t += 15)
        {
            double gx = padL + ((t - minT) / (maxT - minT)) * plotW;
            dc.DrawLine(gridPen, new Point(gx, padT), new Point(gx, padT + plotH));
            DrawLabel(dc, $"{t}°C", new Point(gx - 10, padT + plotH + 4), textBrush);
        }

        for (int step = 0; step <= 4; step++)
        {
            double rpm = maxRpm * step / 4.0;
            double gy = padT + plotH * (1.0 - step / 4.0);
            dc.DrawLine(gridPen, new Point(padL, gy), new Point(padL + plotW, gy));
            DrawLabel(dc, $"{rpm:0}", new Point(2, gy - 6), textBrush);
        }

        if (_points.Count > 0)
        {
            // Bin points by 1C to keep curve clean and monotonic across temperatures
            var sorted = _points
                .GroupBy(p => (int)Math.Round(p.TemperatureC))
                .OrderBy(g => g.Key)
                .Select(g => new FanCurvePoint(g.Key, g.Average(x => x.Rpm)))
                .ToList();

            var lineGeo = new StreamGeometry();
            using (var ctx = lineGeo.Open())
            {
                for (int i = 0; i < sorted.Count; i++)
                {
                    var pt = Map(sorted[i], minT, maxT, maxRpm, padL, padT, plotW, plotH);
                    if (i == 0) ctx.BeginFigure(pt, false, false);
                    else ctx.LineTo(pt, true, true);
                }
            }
            lineGeo.Freeze();
            var linePen = new Pen(new SolidColorBrush(_accent), 2.2);
            linePen.Freeze();
            dc.DrawGeometry(null, linePen, lineGeo);

            var ptBrush = new SolidColorBrush(Color.FromArgb(180, _accent.R, _accent.G, _accent.B));
            ptBrush.Freeze();
            foreach (var p in sorted)
            {
                dc.DrawEllipse(ptBrush, null, Map(p, minT, maxT, maxRpm, padL, padT, plotW, plotH), 2.8, 2.8);
            }
        }

        if (_livePoint.HasValue)
        {
            var lp = Map(_livePoint.Value, minT, maxT, maxRpm, padL, padT, plotW, plotH);
            dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(_accent), 2.2), lp, 5, 5);
            DrawLabel(dc, $"{_livePoint.Value.TemperatureC:0.#}°C → {_livePoint.Value.Rpm:0} RPM",
                new Point(padL + 8, padT + 6), Brushes.White);
        }
    }

    private static Point Map(FanCurvePoint p, double minT, double maxT, double maxRpm, double padL, double padT, double plotW, double plotH)
    {
        double nx = Math.Clamp((p.TemperatureC - minT) / (maxT - minT), 0, 1);
        double ny = Math.Clamp(p.Rpm / Math.Max(1, maxRpm), 0, 1);
        return new Point(padL + nx * plotW, padT + plotH * (1.0 - ny));
    }

    private static void DrawLabel(DrawingContext dc, string text, Point pos, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 10, brush, 1.0);
        dc.DrawText(ft, pos);
    }
}
