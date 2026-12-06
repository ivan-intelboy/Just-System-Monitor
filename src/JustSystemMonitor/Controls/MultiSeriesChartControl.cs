using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Controls;

/// <summary>
/// Interactive multi-metric session timeline chart for Session Preview.
/// Normalized 0..100% per series or raw value scale with cursor inspection.
/// </summary>
public sealed class MultiSeriesChartControl : FrameworkElement
{
    public sealed record SeriesData(string Label, string Unit, Color Color, IReadOnlyList<TimeSample> Samples);

    private List<SeriesData> _series = new();
    private Point? _hoverPoint;

    public MultiSeriesChartControl()
    {
        ClipToBounds = true;
        MouseMove += (_, e) => { _hoverPoint = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hoverPoint = null; InvalidateVisual(); };
    }

    public void SetSeries(List<SeriesData> series)
    {
        _series = series;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40) return;

        const double padL = 42;
        const double padR = 14;
        const double padT = 14;
        const double padB = 26;
        double plotW = w - padL - padR;
        double plotH = h - padT - padB;

        var bg = new SolidColorBrush(Color.FromArgb(90, 16, 18, 22));
        bg.Freeze();
        dc.DrawRoundedRectangle(bg, null, new Rect(padL, padT, plotW, plotH), 6, 6);

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
        gridPen.Freeze();
        for (int i = 0; i <= 4; i++)
        {
            double gy = padT + plotH * i / 4.0;
            dc.DrawLine(gridPen, new Point(padL, gy), new Point(padL + plotW, gy));
        }

        if (_series.Count == 0 || _series.All(s => s.Samples.Count < 2))
        {
            var hint = new FormattedText("No session samples yet", CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Gray, 1.0);
            dc.DrawText(hint, new Point(padL + 16, padT + 16));
            return;
        }

        bool singleSeries = _series.Count == 1;
        DateTime tStart = _series.Where(s => s.Samples.Count > 0).Min(s => s.Samples[0].TimestampUtc);
        DateTime tEnd = _series.Where(s => s.Samples.Count > 0).Max(s => s.Samples[^1].TimestampUtc);
        double totalSec = Math.Max(1.0, (tEnd - tStart).TotalSeconds);

        var labelBrush = new SolidColorBrush(Color.FromRgb(185, 190, 198));
        labelBrush.Freeze();

        if (singleSeries)
        {
            var s = _series[0];
            double minV = s.Samples.Min(x => x.Value);
            double maxV = s.Samples.Max(x => x.Value);
            if (Math.Abs(maxV - minV) < 0.01) maxV = minV + 10;
            DrawText(dc, $"{maxV:0.#} {s.Unit}", new Point(2, padT), labelBrush);
            DrawText(dc, $"{minV:0.#} {s.Unit}", new Point(2, padT + plotH - 12), labelBrush);
        }
        else
        {
            DrawText(dc, "100%", new Point(4, padT), labelBrush);
            DrawText(dc, "0%", new Point(12, padT + plotH - 12), labelBrush);
        }

        DrawText(dc, tStart.ToLocalTime().ToString("HH:mm:ss"), new Point(padL, padT + plotH + 6), labelBrush);
        DrawText(dc, tEnd.ToLocalTime().ToString("HH:mm:ss"), new Point(padL + plotW - 52, padT + plotH + 6), labelBrush);

        foreach (var s in _series)
        {
            if (s.Samples.Count < 2) continue;
            double minV = s.Samples.Min(x => x.Value);
            double maxV = s.Samples.Max(x => x.Value);
            if (Math.Abs(maxV - minV) < 0.001) { minV = Math.Max(0, minV - 5); maxV = minV + 10; }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int i = 0; i < s.Samples.Count; i++)
                {
                    double nx = (s.Samples[i].TimestampUtc - tStart).TotalSeconds / totalSec;
                    double ny = (s.Samples[i].Value - minV) / (maxV - minV);
                    var pt = new Point(padL + Math.Clamp(nx, 0, 1) * plotW, padT + (1.0 - Math.Clamp(ny, 0, 1)) * plotH);
                    if (i == 0) ctx.BeginFigure(pt, false, false);
                    else ctx.LineTo(pt, true, true);
                }
            }
            geo.Freeze();
            var pen = new Pen(new SolidColorBrush(s.Color), 1.8);
            pen.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        if (_hoverPoint.HasValue && _hoverPoint.Value.X >= padL && _hoverPoint.Value.X <= padL + plotW)
        {
            double frac = (_hoverPoint.Value.X - padL) / plotW;
            var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1);
            crossPen.Freeze();
            dc.DrawLine(crossPen, new Point(_hoverPoint.Value.X, padT), new Point(_hoverPoint.Value.X, padT + plotH));

            double tipY = padT + 6;
            foreach (var s in _series.Take(6))
            {
                if (s.Samples.Count == 0) continue;
                int idx = Math.Clamp((int)Math.Round(frac * (s.Samples.Count - 1)), 0, s.Samples.Count - 1);
                var sample = s.Samples[idx];
                var b = new SolidColorBrush(s.Color);
                b.Freeze();
                DrawText(dc, $"{s.Label}: {sample.Value:0.##} {s.Unit}", new Point(padL + 10, tipY), b);
                tipY += 14;
            }
        }
    }

    private static void DrawText(DrawingContext dc, string text, Point pos, Brush brush)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 10, brush, 1.0);
        dc.DrawText(ft, pos);
    }
}
