using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JustSystemMonitor.Models;

namespace JustSystemMonitor.Controls;

/// <summary>
/// High-performance real-time line/area chart rendered with frozen StreamGeometry.
/// Supports smooth 60 FPS wall-clock scrolling tied to poll interval, hover readout, and PNG export.
/// </summary>
public sealed class SparklineChartControl : FrameworkElement
{
    private readonly List<TimeSample> _samples = new();
    private double _minOverride = double.NaN;
    private double _maxOverride = double.NaN;
    private double? _referenceLine;
    private string _unit = string.Empty;
    private Color _lineColor = Color.FromRgb(242, 122, 26);
    private Color _gridColor = Color.FromArgb(45, 255, 255, 255);
    private bool _showAxes = true;
    private double _smoothWindowSeconds;
    private double _smoothValue;
    private bool _hasSmoothValue;
    private Point? _hoverPoint;

    public SparklineChartControl()
    {
        ClipToBounds = true;
        MouseMove += (_, e) => { _hoverPoint = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _hoverPoint = null; InvalidateVisual(); };
    }

    public bool ShowAxes
    {
        get => _showAxes;
        set { _showAxes = value; InvalidateVisual(); }
    }

    public Color LineColor
    {
        get => _lineColor;
        set { _lineColor = value; InvalidateVisual(); }
    }

    /// <summary>
    /// Enables continuous time-based scrolling across <paramref name="windowSeconds"/>.
    /// Speed scales automatically with poll interval so points glide smoothly without jumping or running away.
    /// </summary>
    public void UpdateFromRingBuffer(
        RingBuffer<TimeSample> buffer,
        string unit,
        Color lineColor,
        double? fixedMin = null,
        double? fixedMax = null,
        double? referenceLine = null,
        double smoothWindowSeconds = 0)
    {
        buffer.CopyTo(_samples);
        _unit = unit;
        _lineColor = lineColor;
        _minOverride = fixedMin ?? double.NaN;
        _maxOverride = fixedMax ?? double.NaN;
        _referenceLine = referenceLine;
        _smoothWindowSeconds = smoothWindowSeconds;

        if (_samples.Count > 0)
        {
            double latest = _samples[^1].Value;
            if (!_hasSmoothValue)
            {
                _smoothValue = latest;
                _hasSmoothValue = true;
            }
            else
            {
                _smoothValue += (latest - _smoothValue) * 0.25;
            }
        }

        if (_smoothWindowSeconds <= 0 && _samples.Count > 120)
        {
            _samples.RemoveRange(0, _samples.Count - 120);
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Advances only the visual scroll frame (called at 60 FPS when window is active).
    /// </summary>
    public void RenderAnimationFrame(RingBuffer<TimeSample> buffer, double smoothWindowSeconds)
    {
        buffer.CopyTo(_samples);
        _smoothWindowSeconds = smoothWindowSeconds;
        if (_samples.Count > 0)
        {
            double latest = _samples[^1].Value;
            if (!_hasSmoothValue)
            {
                _smoothValue = latest;
                _hasSmoothValue = true;
            }
            else
            {
                _smoothValue += (latest - _smoothValue) * 0.22;
            }
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 12 || h < 12) return;

        double padLeft = _showAxes ? 34 : 2;
        double padRight = 4;
        double padTop = 4;
        double padBottom = _showAxes ? 14 : 2;
        double plotW = Math.Max(4, w - padLeft - padRight);
        double plotH = Math.Max(4, h - padTop - padBottom);

        var bgBrush = new SolidColorBrush(Color.FromArgb(65, 16, 17, 20));
        bgBrush.Freeze();
        dc.DrawRoundedRectangle(bgBrush, null, new Rect(padLeft, padTop, plotW, plotH), 4, 4);

        var gridPen = new Pen(new SolidColorBrush(_gridColor), 1);
        gridPen.Freeze();
        if (_showAxes)
        {
            dc.DrawLine(gridPen, new Point(padLeft, padTop + plotH * 0.5), new Point(padLeft + plotW, padTop + plotH * 0.5));
            dc.DrawLine(gridPen, new Point(padLeft, padTop + plotH), new Point(padLeft + plotW, padTop + plotH));
        }

        if (_samples.Count < 1) return;

        bool smooth = _smoothWindowSeconds > 1.0;
        DateTime nowUtc = DateTime.UtcNow;

        // Filter visible range for Y-scaling
        int firstVisibleIdx = 0;
        if (smooth)
        {
            DateTime cutoff = nowUtc.AddSeconds(-_smoothWindowSeconds - 5.0);
            while (firstVisibleIdx < _samples.Count - 1 && _samples[firstVisibleIdx].TimestampUtc < cutoff)
            {
                firstVisibleIdx++;
            }
        }

        double minVal = double.IsNaN(_minOverride) ? double.MaxValue : _minOverride;
        double maxVal = double.IsNaN(_maxOverride) ? double.MinValue : _maxOverride;
        if (double.IsNaN(_minOverride) || double.IsNaN(_maxOverride))
        {
            for (int i = firstVisibleIdx; i < _samples.Count; i++)
            {
                double v = _samples[i].Value;
                if (double.IsNaN(_minOverride) && v < minVal) minVal = v;
                if (double.IsNaN(_maxOverride) && v > maxVal) maxVal = v;
            }
            if (Math.Abs(maxVal - minVal) < 0.001)
            {
                maxVal = minVal + 10;
                minVal = Math.Max(0, minVal - 2);
            }
            else
            {
                double pad = (maxVal - minVal) * 0.12;
                if (double.IsNaN(_minOverride)) minVal = Math.Max(0, minVal - pad);
                if (double.IsNaN(_maxOverride)) maxVal += pad;
            }
        }

        if (_referenceLine.HasValue)
        {
            double ry = MapY(_referenceLine.Value, minVal, maxVal, padTop, plotH);
            var refPen = new Pen(new SolidColorBrush(Color.FromArgb(160, 80, 220, 140)), 1) { DashStyle = DashStyles.Dash };
            refPen.Freeze();
            dc.DrawLine(refPen, new Point(padLeft, ry), new Point(padLeft + plotW, ry));
        }

        var plottedPoints = new List<Point>(_samples.Count - firstVisibleIdx + 2);
        var plottedSamples = new List<TimeSample>(_samples.Count - firstVisibleIdx + 2);

        if (smooth)
        {
            for (int i = firstVisibleIdx; i < _samples.Count; i++)
            {
                double ageSec = (nowUtc - _samples[i].TimestampUtc).TotalSeconds;
                double normX = 1.0 - (ageSec / _smoothWindowSeconds);
                double x = padLeft + normX * plotW;
                double y = MapY(_samples[i].Value, minVal, maxVal, padTop, plotH);
                plottedPoints.Add(new Point(x, y));
                plottedSamples.Add(_samples[i]);
            }

            // Bridge smoothly to right edge at current time so the line flows continuously at 60 FPS
            double tipVal = _hasSmoothValue ? _smoothValue : _samples[^1].Value;
            double tipY = MapY(tipVal, minVal, maxVal, padTop, plotH);
            if (plottedPoints.Count == 0 || plottedPoints[^1].X < padLeft + plotW - 0.5)
            {
                plottedPoints.Add(new Point(padLeft + plotW, tipY));
                plottedSamples.Add(new TimeSample(nowUtc, tipVal));
            }
        }
        else
        {
            if (_samples.Count < 2) return;
            for (int i = 0; i < _samples.Count; i++)
            {
                double x = padLeft + (i / (double)(_samples.Count - 1)) * plotW;
                double y = MapY(_samples[i].Value, minVal, maxVal, padTop, plotH);
                plottedPoints.Add(new Point(x, y));
                plottedSamples.Add(_samples[i]);
            }
        }

        if (plottedPoints.Count < 2) return;

        dc.PushClip(new RectangleGeometry(new Rect(padLeft, padTop - 2, plotW, plotH + 4)));
        try
        {
            var lineGeo = new StreamGeometry();
            var fillGeo = new StreamGeometry();

            using (var lctx = lineGeo.Open())
            using (var fctx = fillGeo.Open())
            {
                for (int i = 0; i < plottedPoints.Count; i++)
                {
                    var pt = plottedPoints[i];
                    if (i == 0)
                    {
                        lctx.BeginFigure(pt, false, false);
                        fctx.BeginFigure(new Point(pt.X, padTop + plotH), true, true);
                        fctx.LineTo(pt, false, false);
                    }
                    else
                    {
                        lctx.LineTo(pt, true, true);
                        fctx.LineTo(pt, false, false);
                    }

                    if (i == plottedPoints.Count - 1)
                    {
                        fctx.LineTo(new Point(pt.X, padTop + plotH), false, false);
                    }
                }
            }
            lineGeo.Freeze();
            fillGeo.Freeze();

            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(95, _lineColor.R, _lineColor.G, _lineColor.B),
                Color.FromArgb(8, _lineColor.R, _lineColor.G, _lineColor.B),
                90);
            fillBrush.Freeze();
            dc.DrawGeometry(fillBrush, null, fillGeo);

            var linePen = new Pen(new SolidColorBrush(_lineColor), 1.6);
            linePen.Freeze();
            dc.DrawGeometry(null, linePen, lineGeo);
        }
        finally
        {
            dc.Pop();
        }

        if (_showAxes)
        {
            var labelBrush = new SolidColorBrush(Color.FromRgb(185, 190, 198));
            labelBrush.Freeze();
            DrawTinyText(dc, $"{maxVal:0.#}", new Point(2, padTop - 1), labelBrush);
            DrawTinyText(dc, $"{minVal:0.#}", new Point(2, padTop + plotH - 10), labelBrush);
            double spanSec = smooth
                ? _smoothWindowSeconds
                : Math.Max(1, (_samples[^1].TimestampUtc - _samples[0].TimestampUtc).TotalSeconds);
            DrawTinyText(dc, $"-{spanSec:0}s", new Point(padLeft, padTop + plotH + 1), labelBrush);
            DrawTinyText(dc, "now", new Point(padLeft + plotW - 22, padTop + plotH + 1), labelBrush);
        }

        if (_hoverPoint.HasValue && _hoverPoint.Value.X >= padLeft && _hoverPoint.Value.X <= padLeft + plotW && plottedPoints.Count >= 2)
        {
            double targetX = _hoverPoint.Value.X;
            int nearest = 0;
            double bestDist = double.MaxValue;
            for (int i = 0; i < plottedPoints.Count; i++)
            {
                double d = Math.Abs(plottedPoints[i].X - targetX);
                if (d < bestDist) { bestDist = d; nearest = i; }
            }

            var pt = plottedPoints[nearest];
            var sample = plottedSamples[nearest];

            var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1);
            crossPen.Freeze();
            dc.DrawLine(crossPen, new Point(pt.X, padTop), new Point(pt.X, padTop + plotH));
            dc.DrawEllipse(new SolidColorBrush(_lineColor), null, pt, 3, 3);

            string tip = $"{sample.Value:0.##} {_unit} ({sample.TimestampUtc.ToLocalTime():HH:mm:ss})";
            double tipX = Math.Min(pt.X + 6, Math.Max(padLeft, w - 130));
            DrawTinyText(dc, tip, new Point(tipX, padTop + 2), Brushes.White);
        }
    }

    private static double MapY(double val, double min, double max, double padTop, double plotH)
    {
        double norm = Math.Clamp((val - min) / Math.Max(0.0001, max - min), 0.0, 1.0);
        return padTop + plotH * (1.0 - norm);
    }

    private static void DrawTinyText(DrawingContext dc, string text, Point pos, Brush brush)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            9.5,
            brush,
            1.0);
        dc.DrawText(ft, pos);
    }

    public static void ExportElementToPng(FrameworkElement element, string filePath)
    {
        int width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }
}
