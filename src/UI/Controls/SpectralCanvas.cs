using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AudioForge.Analysis;
using ClarityForge.UI.Audio;

namespace ClarityForge.UI.Controls;

/// <summary>
/// The centre-stage spectral canvas: spectrogram bitmap + waveform overlay,
/// scroll-zoom time/frequency, drag-pan, rubber-band/lasso selection with
/// a floating action HUD, playhead sync, and anomaly markers.
/// </summary>
public sealed class SpectralCanvas : Control
{
    public sealed class SelectionInfo
    {
        public double StartSec, EndSec;      // time bounds
        public double FreqLowHz, FreqHighHz; // freq bounds
        public List<PointF> Lasso = new();   // display-space polygon
    }

    public enum CanvasAction { Attenuate, NoisePrint, Inspect, CombAtten, CombBoost,
        Reverse, Delete, Interpolate, CopyPatch, PastePatch, FindSimilar, Solo }

    public event Action<double>? SeekRequested;
    public event Action<SelectionInfo, CanvasAction>? ActionRequested;
    public event Action<SelectionInfo>? SelectionChanged;
    /// <summary>Raised by the context menu "ENF grid match…" item.</summary>
    public event Action? EnfMatchRequested;
    /// <summary>Raised whenever the visible time window changes
    /// (load, zoom, pan, selection zoom, playhead follow).</summary>
    public event Action? ViewChanged;

    private Exhibit? _exhibit;
    private SpectrogramData? _spec;
    private SpectrogramData? _specAfter;
    private bool _showAfter;

    // view state
    private double _viewStart;          // seconds
    private double _viewDuration = 10;  // seconds
    private double _freqLow = 20, _freqHigh = 16000;
    private double PlayheadSec { get; set; } = -1;
    private bool _followPlayhead = true;

    private readonly List<(double Sec, string Label, Color Color)> _markers = new();

    // interaction state
    private bool _panning, _selecting;
    private Point _panLast, _dragStart;
    private readonly List<Point> _lasso = new();
    private PointF _hoverPos;
    private bool _hasHover;
    private ContextMenuStrip? _ctxMenu;
    private Panel? _hud;
    private Button? _hudCombAtten, _hudCombBoost;
    private SelectionInfo? _currentSelection;

    // harmonic comb brush: f0 <= 0 = off; Alt+wheel adjusts (auto-detects)
    private double _combF0;

    // ENF (mains hum) lane along the bottom of the plot
    private EnfReport? _enf;
    private const int EnfLaneHeight = 46;
    private const int TagStripH = 20;   // top band reserved for the SPECTROGRAM tag

    private static readonly Color BgColor = Color.FromArgb(13, 14, 18);
    private static readonly Color WaveColor = Color.FromArgb(80, 200, 255);
    private static readonly Color PlayheadColor = Color.FromArgb(255, 80, 80);
    private static readonly Color SelColor = Color.FromArgb(120, 255, 220, 90);

    public SpectralCanvas()
    {
        DoubleBuffered = true;
        BackColor = BgColor;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
               | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BuildContextMenu();
    }

    public Exhibit? Exhibit => _exhibit;
    public double ViewStart => _viewStart;
    public double ViewDuration => _viewDuration;
    public double PlayheadSeconds => PlayheadSec;

    public void SetExhibit(Exhibit? ex, SpectrogramData? spec)
    {
        _exhibit = ex;
        _spec = spec;
        _markers.Clear();
        _currentSelection = null;
        _hud?.Hide();
        if (ex != null)
        {
            // default view: whole file if <= 30 s else first 30 s
            _viewDuration = Math.Min(ex.DurationSeconds, 30);
            _viewStart = 0;
            _freqLow = 20;
            _freqHigh = Math.Min(ex.SampleRate / 2.0, 16000);
        }
        Invalidate();
        ViewChanged?.Invoke();
    }

    /// <summary>Swaps the working spectrogram layer after an edit without
    /// resetting the view; clears any stale A/B "after" layer.</summary>
    public void SetSpectrogram(SpectrogramData spec)
    {
        _spec = spec;
        _specAfter = null;
        _showAfter = false;
        Invalidate();
    }

    public void SetPlayhead(double sec)
    {
        PlayheadSec = sec;
        if (_followPlayhead && _exhibit != null && sec >= _viewStart
            && sec < _viewStart + _viewDuration) { /* already visible */ }
        else if (_followPlayhead && _exhibit != null)
        {
            // keep playhead in view: centre it
            double ns = Math.Max(0, sec - _viewDuration / 2);
            if (Math.Abs(ns - _viewStart) > 1e-6) { _viewStart = ns; ViewChanged?.Invoke(); }
        }
        Invalidate();
    }

    public void PauseFollow() => _followPlayhead = false;
    public void ResumeFollow() => _followPlayhead = true;

    public void AddMarker(double sec, string label, Color? color = null)
    {
        _markers.Add((sec, label, color ?? Color.OrangeRed));
        Invalidate();
    }

    public void ClearMarkers() { _markers.Clear(); Invalidate(); }

    /// <summary>Installs the post-processing spectrogram and selects which
    /// layer is drawn (A/B comparison).</summary>
    public void SetAfterSpectrogram(SpectrogramData? spec, bool showAfter = true)
    {
        _specAfter = spec;
        _showAfter = showAfter && spec != null;
        Invalidate();
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowingAfter
    {
        get => _showAfter && _specAfter != null;
        set { _showAfter = value; Invalidate(); }
    }

    public bool HasAfter => _specAfter != null;

    /// <summary>Comb-brush fundamental (Hz); 0 when the brush is off.</summary>
    public double CombF0 => _combF0;
    public bool CombActive => _combF0 > 0;

    public void ZoomFull()
    {
        if (_exhibit == null) return;
        _viewStart = 0;
        _viewDuration = _exhibit.DurationSeconds;
        Invalidate();
        ViewChanged?.Invoke();
    }

    /// <summary>Installs the ENF (electric-network-frequency) report; the
    /// thin lane under the plot appears when the hum lock is usable.</summary>
    public void SetEnfReport(EnfReport? report)
    {
        // Show the lane whenever a phase lock exists; the label carries the
        // confidence so marginal locks are still inspectable.
        _enf = report is { Trace.Count: >= 10 } && report.LockConfidence >= 0.3
            ? report : null;
        Invalidate();
    }

    public EnfReport? EnfReport => _enf;

    // ---------- coordinate mapping ----------
    private Rectangle PlotRect()
    {
        // leave 46 px left for freq axis, 30 px bottom for time ruler,
        // plus the ENF lane strip when a usable hum lock exists.
        // Top starts below the tag band so no data renders under labels.
        return new Rectangle(46, 4 + TagStripH, Math.Max(10, Width - 50),
            Math.Max(10, Height - 30 - (_enf != null ? EnfLaneHeight : 0)));
    }

    private double XToSec(int x)
    {
        var r = PlotRect();
        double u = Math.Clamp((x - r.Left) / (double)r.Width, 0, 1);
        return _viewStart + u * _viewDuration;
    }

    private int SecToX(double sec)
    {
        var r = PlotRect();
        double u = (_viewDuration <= 0) ? 0 : (sec - _viewStart) / _viewDuration;
        return r.Left + (int)(u * r.Width);
    }

    private double YToFreq(int y)
    {
        var r = PlotRect();
        // linear freq axis, top = freqHigh
        double u = Math.Clamp((y - r.Top) / (double)r.Height, 0, 1);
        return _freqHigh - u * (_freqHigh - _freqLow);
    }

    private int FreqToY(double hz)
    {
        var r = PlotRect();
        double u = (_freqHigh <= _freqLow) ? 0 : (_freqHigh - hz) / (_freqHigh - _freqLow);
        return r.Top + (int)(u * r.Height);
    }

    // ---------- painting ----------
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BgColor);
        var r = PlotRect();
        if (_exhibit == null || r.Width < 8 || r.Height < 8)
        {
            TextRenderer.DrawText(g, "Load an exhibit to begin", Font,
                r, Color.Gray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // spectrogram layer (A/B: after-processing view when toggled)
        var activeSpec = (_showAfter && _specAfter != null) ? _specAfter : _spec;
        if (activeSpec != null)
        {
            var bmp = activeSpec.GetBitmap();
            // source rect in bitmap pixels
            int colL = activeSpec.SecondsToColumn(_viewStart);
            int colR = Math.Min(bmp.Width - 1, activeSpec.SecondsToColumn(_viewStart + _viewDuration));
            int rowTop = activeSpec.FrequencyToRow(_freqHigh);
            int rowBot = activeSpec.FrequencyToRow(_freqLow);
            if (colR <= colL) colR = colL + 1;
            if (rowBot <= rowTop) rowBot = rowTop + 1;
            var src = new Rectangle(colL, rowTop, colR - colL, rowBot - rowTop);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(bmp, r, src, GraphicsUnit.Pixel);
        }
        else
        {
            using var br = new SolidBrush(Color.FromArgb(30, 30, 40));
            g.FillRectangle(br, r);
        }

        // waveform overlay strip (bottom 18% of plot)
        DrawWaveform(g, r);

        // selection
        if (_currentSelection != null && _lasso.Count > 2)
        {
            var pts = _lasso.ToArray();
            using var path = new GraphicsPath();
            path.AddLines(pts);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(36, SelColor));
            g.FillPath(fill, path);
            using var pen = new Pen(SelColor, 1.4f) { DashStyle = DashStyle.Dash };
            g.DrawPath(pen, path);
        }

        // anomaly markers — symbol only (✂ splice / ≈ suspect), no text;
        // other markers get a small diamond so nothing covers the spectrogram
        using var flagFont = new Font(Font, FontStyle.Bold);
        foreach (var (sec, label, color) in _markers)
        {
            if (sec < _viewStart || sec > _viewStart + _viewDuration) continue;
            int x = SecToX(sec);
            if (label.Length > 0 && (label[0] == '✂' || label[0] == '≈'))
            {
                TextRenderer.DrawText(g, label[..1], flagFont,
                    new Point(x - 5, r.Top + 1), color);
            }
            else
            {
                using var pen = new Pen(color, 1.6f);
                g.DrawLine(pen, x, r.Top + 2, x + 4, r.Top + 7);
                g.DrawLine(pen, x + 4, r.Top + 7, x, r.Top + 12);
                g.DrawLine(pen, x, r.Top + 12, x - 4, r.Top + 7);
                g.DrawLine(pen, x - 4, r.Top + 7, x, r.Top + 2);
            }
        }

        // playhead
        if (PlayheadSec >= _viewStart && PlayheadSec <= _viewStart + _viewDuration)
        {
            int x = SecToX(PlayheadSec);
            using var pen = new Pen(PlayheadColor, 1.6f);
            g.DrawLine(pen, x, r.Top, x, r.Bottom);
            using var phb = new SolidBrush(PlayheadColor);
            g.FillRectangle(phb, x - 3, r.Top, 7, 10);
        }

        // harmonic comb guide lines
        if (_combF0 > 0)
        {
            using var combPen = new Pen(Color.FromArgb(190, 255, 160, 60), 1f)
            { DashStyle = DashStyle.Dash };
            for (int k = 1; k * _combF0 <= _freqHigh; k++)
            {
                double f = k * _combF0;
                if (f < _freqLow) continue;
                int y = FreqToY(f);
                g.DrawLine(combPen, r.Left, y, r.Right, y);
            }
            TextRenderer.DrawText(g, $"comb {_combF0:F1} Hz",
                new Font(Font.FontFamily, 7.5f, FontStyle.Bold),
                new Point(r.Right - 80, r.Top + 16), Color.FromArgb(255, 170, 80));
        }

        // ENF lane (thin strip under the plot, shares the time axis)
        if (_enf != null) DrawEnfLane(g, r);

        // axes + ruler
        DrawAxes(g, r);
        DrawBandTags(g, r);

        // hover tooltip (freq/dB under cursor)
        if (_hasHover && _exhibit != null
            && _hoverPos.X >= r.Left && _hoverPos.X < r.Right
            && _hoverPos.Y >= r.Top && _hoverPos.Y < r.Bottom)
        {
            double hz = YToFreq((int)_hoverPos.Y);
            double sec = XToSec((int)_hoverPos.X);
            string txt = $"{sec:F2}s  {hz:F0} Hz";
            if (_spec != null)
            {
                int col = _spec.SecondsToColumn(sec);
                int bin = _spec.FrequencyToRow(hz);
                txt += $"  {_spec.DbAt(col, bin):F1} dB";
            }
            var size = TextRenderer.MeasureText(txt, Font);
            var tipRect = new Rectangle((int)_hoverPos.X + 12, (int)_hoverPos.Y + 12,
                size.Width + 8, size.Height + 4);
            using var tb = new SolidBrush(Color.FromArgb(220, 10, 12, 16));
            using var tp = new Pen(Color.FromArgb(80, 120, 140));
            g.FillRectangle(tb, tipRect);
            g.DrawRectangle(tp, tipRect);
            TextRenderer.DrawText(g, txt, Font, tipRect, Color.Gainsboro,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
    }

    private void DrawWaveform(Graphics g, Rectangle r)
    {
        if (_exhibit == null || _exhibit.Samples.Length == 0) return;
        int waveH = Math.Max(18, (int)(r.Height * 0.18));
        var wr = new Rectangle(r.Left, r.Bottom - waveH, r.Width, waveH);
        using var dim = new SolidBrush(Color.FromArgb(120, 8, 10, 14));
        g.FillRectangle(dim, wr);

        // label band across the top of the strip — waveform draws below it
        // so the tag never covers peaks
        int tagH = Math.Min(16, wr.Height / 2);
        var dataWr = new Rectangle(wr.Left, wr.Top + tagH, wr.Width, wr.Height - tagH);
        using (var sep = new Pen(Color.FromArgb(50, WaveColor)))
            g.DrawLine(sep, wr.Left, dataWr.Top, wr.Right, dataWr.Top);
        TextRenderer.DrawText(g, "WAVEFORM", new Font(Font, FontStyle.Bold),
            new Point(wr.Left + 4, wr.Top + 2), WaveColor, Color.FromArgb(13, 14, 18));

        int midY = dataWr.Top + dataWr.Height / 2;
        using var pen = new Pen(WaveColor, 1f);
        pen.StartCap = LineCap.Round;
        int amp = dataWr.Height / 2 - 2;
        int ch = _exhibit.Channels;
        for (int x = 0; x < wr.Width; x++)
        {
            double sec = XToSec(wr.Left + x);
            long f0 = (long)(sec * _exhibit.SampleRate);
            long f1 = (long)((_viewStart + (x + 1.0) / wr.Width * _viewDuration) * _exhibit.SampleRate);
            f0 = Math.Clamp(f0, 0, _exhibit.TotalFrames - 1);
            f1 = Math.Clamp(Math.Max(f1, f0 + 1), 0, _exhibit.TotalFrames);
            float min = 1, max = -1;
            int step = Math.Max(1, (int)((f1 - f0) / 64));
            for (long f = f0; f < f1; f += step)
            {
                // peak across channels
                for (int c = 0; c < ch; c++)
                {
                    float v = _exhibit.Samples[f * ch + c];
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }
            if (min > max) { min = max = 0; }
            int y0 = midY - (int)(max * amp);
            int y1 = midY - (int)(min * amp);
            g.DrawLine(pen, wr.Left + x, y0, wr.Left + x, Math.Max(y1, y0 + 1));
        }
        using var edge = new Pen(Color.FromArgb(60, WaveColor));
        g.DrawRectangle(edge, wr);
    }

    private void DrawAxes(Graphics g, Rectangle r)
    {
        using var axisPen = new Pen(Color.FromArgb(70, 90, 110));
        g.DrawRectangle(axisPen, r);

        // freq ticks (left)
        var ticks = new List<double>();
        double span = _freqHigh - _freqLow;
        double step = span > 12000 ? 4000 : span > 6000 ? 2000 : span > 3000 ? 1000 : 500;
        for (double f = Math.Ceiling(_freqLow / step) * step; f <= _freqHigh; f += step)
            ticks.Add(f);
        foreach (var f in ticks)
        {
            int y = FreqToY(f);
            g.DrawLine(axisPen, r.Left - 4, y, r.Left, y);
            string lbl = f >= 1000 ? $"{f / 1000:F0}k" : $"{f:F0}";
            TextRenderer.DrawText(g, lbl, Font, new Point(2, y - 7), Color.Gray);
        }

        // time ticks (bottom, below the ENF lane when present)
        int tickY = _enf != null ? Height - 24 : r.Bottom;
        double tStep = NiceStep(_viewDuration / 8);
        double t0 = Math.Ceiling(_viewStart / tStep) * tStep;
        for (double t = t0; t <= _viewStart + _viewDuration; t += tStep)
        {
            int x = SecToX(t);
            g.DrawLine(axisPen, x, tickY, x, tickY + 4);
            double rel = t - _viewStart;
            string lbl = _viewDuration < 2 ? $"{rel * 1000:F0}ms"
                : _viewDuration < 120 ? $"{rel:F1}s" : $"{(int)rel / 60}:{(int)rel % 60:D2}";
            var sz = TextRenderer.MeasureText(lbl, Font);
            TextRenderer.DrawText(g, lbl, Font,
                new Point(x - sz.Width / 2, tickY + 6), Color.Gray);
        }
    }

    /// <summary>Thin ENF lane: hum amplitude (filled) + instantaneous
    /// frequency deviation around the mean (line) + splice-suspect ticks.</summary>
    private void DrawEnfLane(Graphics g, Rectangle plot)
    {
        var lr = new Rectangle(plot.Left, plot.Bottom + 4, plot.Width, EnfLaneHeight - 12);
        using var bg = new SolidBrush(Color.FromArgb(16, 18, 24));
        g.FillRectangle(bg, lr);
        using var edge = new Pen(Color.FromArgb(60, 90, 110));
        g.DrawRectangle(edge, lr);

        // top band holds the tag + stats — the hum trace renders below it
        // so labels never cover the trace
        const int tagH = 16;
        var traceR = new Rectangle(lr.Left, lr.Top + tagH, lr.Width, lr.Height - tagH);

        var trace = _enf!.Trace;
        if (trace.Count < 2) return;

        double t0 = trace[0].TimeSeconds, t1 = trace[^1].TimeSeconds;
        double span = Math.Max(1e-6, t1 - t0);
        double meanF = _enf.MeanFrequencyHz;

        // amplitude → filled curve (normalised to trace peak)
        double peakA = 0;
        foreach (var p in trace) if (p.Amplitude > peakA) peakA = p.Amplitude;
        if (peakA <= 0) peakA = 1;
        var ampPts = new List<Point>(trace.Count);
        var freqPts = new List<Point>(trace.Count);
        foreach (var p in trace)
        {
            if (p.TimeSeconds < _viewStart || p.TimeSeconds > _viewStart + _viewDuration) continue;
            int x = SecToX(p.TimeSeconds);
            int yAmp = traceR.Bottom - 2 - (int)Math.Clamp(p.Amplitude / peakA, 0, 1) * (traceR.Height / 2);
            ampPts.Add(new Point(x, yAmp));
            // freq deviation ±0.5 Hz around mean → mid-band
            double dev = Math.Clamp((p.FrequencyHz - meanF) / 0.5, -1, 1);
            int yF = traceR.Top + traceR.Height / 2 - (int)(dev * (traceR.Height / 2 - 3));
            freqPts.Add(new Point(x, yF));
        }
        if (ampPts.Count > 1)
        {
            using var ampPen = new Pen(Color.FromArgb(90, 220, 130), 1f);
            g.DrawLines(ampPen, ampPts.ToArray());
            using var fill = new SolidBrush(Color.FromArgb(30, 220, 130));
            var fillPts = new List<Point>(ampPts) { new Point(ampPts[^1].X, traceR.Bottom), new Point(ampPts[0].X, traceR.Bottom) };
            g.FillPolygon(fill, fillPts.ToArray());
        }
        if (freqPts.Count > 1)
        {
            using var fPen = new Pen(Color.FromArgb(90, 200, 230), 1f);
            g.DrawLines(fPen, freqPts.ToArray());
        }

        // splice suspects → red ticks
        using var spPen = new Pen(Color.FromArgb(230, 80, 80), 1.6f);
        foreach (int idx in _enf.SpliceSuspects)
        {
            if (idx < 0 || idx >= trace.Count) continue;
            double sec = trace[idx].TimeSeconds;
            if (sec < _viewStart || sec > _viewStart + _viewDuration) continue;
            int x = SecToX(sec);
            g.DrawLine(spPen, x, traceR.Top, x, traceR.Bottom);
        }

        // strip label — bold "ENF" tag like the other strips, stats alongside
        var tagFont = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(g, "ENF", tagFont, new Point(lr.Left + 4, lr.Top + 2),
            Color.FromArgb(140, 230, 170), Color.FromArgb(13, 14, 18));
        string lbl = $"{_enf.GridHz:F0} Hz grid · {meanF:F3} Hz · σ {_enf.FrequencyStdHz * 1000:F0} mHz"
            + $" · lock {_enf.LockConfidence:P0} · conf {_enf.Confidence:F2}"
            + (_enf.SpliceSuspects.Count > 0 ? $" · {_enf.SpliceSuspects.Count} splice suspect(s)" : "");
        TextRenderer.DrawText(g, lbl, Font, new Point(lr.Left + 48, lr.Top + 2), Color.FromArgb(140, 190, 160));
    }

    /// <summary>Small name tags identifying the spectrogram plot and the time
    /// ruler so every strip in the canvas reads as a labelled region.</summary>
    private void DrawBandTags(Graphics g, Rectangle r)
    {
        var f = new Font(Font, FontStyle.Bold);
        var back = Color.FromArgb(13, 14, 18);
        // tag band above the plot — no spectrogram data renders under it
        TextRenderer.DrawText(g, "SPECTROGRAM", f,
            new Point(r.Left, 4), Color.FromArgb(170, 190, 235), back);
        int tickY = _enf != null ? Height - 24 : r.Bottom;
        TextRenderer.DrawText(g, "TIME", f,
            new Point(4, tickY + 3), Color.FromArgb(165, 172, 185), back);
    }

    private static double NiceStep(double raw)
    {
        double[] steps = { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300 };
        foreach (var s in steps) if (s >= raw) return s;
        return 600;
    }

    // ---------- interaction ----------
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_exhibit == null) return;

        // Alt(+Ctrl) = comb brush: auto-detect f0 on first use, then
        // adjust ±0.5 semitone per notch (±0.1 with Ctrl for fine trim)
        if (Control.ModifierKeys.HasFlag(Keys.Alt))
        {
            if (_combF0 <= 0) _combF0 = EstimateF0(XToSec(e.X));
            if (_combF0 <= 0) _combF0 = 120;
            double semis = (e.Delta > 0 ? 1 : -1)
                * (Control.ModifierKeys.HasFlag(Keys.Control) ? 0.2 : 0.5);
            _combF0 = Math.Clamp(_combF0 * Math.Pow(2, semis / 12), 55, 800);
            Invalidate();
            return;
        }

        double factor = e.Delta > 0 ? 0.75 : 1.33;
        if (Control.ModifierKeys.HasFlag(Keys.Shift))
        {
            // freq zoom about cursor Y
            double hz = YToFreq(e.Y);
            double lo = _freqLow + (_freqHigh - _freqLow) * 0; // recompute below
            double span = (_freqHigh - _freqLow) * factor;
            double u = (_freqHigh - hz) / (_freqHigh - _freqLow);
            _freqHigh = hz + u * span;
            _freqLow = hz - (1 - u) * span;
            _freqLow = Math.Max(10, _freqLow);
            _freqHigh = Math.Min(_exhibit.SampleRate / 2.0, _freqHigh);
            if (_freqHigh - _freqLow < 50) { _freqHigh = _freqLow + 50; }
        }
        else
        {
            // time zoom about cursor X
            double sec = XToSec(e.X);
            double span = _viewDuration * factor;
            double u = (sec - _viewStart) / _viewDuration;
            _viewDuration = Math.Clamp(span, 0.005, _exhibit.DurationSeconds);
            _viewStart = sec - u * _viewDuration;
            _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, _exhibit.DurationSeconds - _viewDuration));
            _followPlayhead = false;
        }
        Invalidate();
        ViewChanged?.Invoke();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_exhibit == null) return;
        _dragStart = e.Location;
        if (e.Button == MouseButtons.Middle)
        {
            _panning = true;
            _panLast = e.Location;
            Cursor = Cursors.SizeAll;
        }
        else if (e.Button == MouseButtons.Left)
        {
            _selecting = true;
            _lasso.Clear();
            _lasso.Add(e.Location);
            _hud?.Hide();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hoverPos = e.Location;
        _hasHover = PlotRect().Contains(e.Location);
        if (_panning)
        {
            int dx = e.X - _panLast.X;
            _viewStart -= dx * _viewDuration / PlotRect().Width;
            _viewStart = Math.Clamp(_viewStart, 0,
                Math.Max(0, _exhibit!.DurationSeconds - _viewDuration));
            _panLast = e.Location;
            _followPlayhead = false;
            Invalidate();
            ViewChanged?.Invoke();
        }
        else if (_selecting)
        {
            if (_lasso.Count == 0 ||
                Math.Abs(e.X - _lasso[^1].X) + Math.Abs(e.Y - _lasso[^1].Y) > 2)
                _lasso.Add(e.Location);
            Invalidate();
        }
        else Invalidate(); // hover tooltip refresh
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_panning) { _panning = false; Cursor = Cursors.Default; }
        if (_selecting)
        {
            _selecting = false;
            FinishSelection();
        }
    }

    private void FinishSelection()
    {
        if (_lasso.Count < 3 || _exhibit == null) { Invalidate(); return; }
        // bounding box in time/freq
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var p in _lasso)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }
        var info = new SelectionInfo
        {
            StartSec = XToSec((int)minX),
            EndSec = XToSec((int)maxX),
            FreqLowHz = Math.Min(YToFreq((int)maxY), YToFreq((int)minY)),
            FreqHighHz = Math.Max(YToFreq((int)maxY), YToFreq((int)minY)),
            Lasso = _lasso.Select(p => new PointF(p.X, p.Y)).ToList(),
        };
        if (info.EndSec - info.StartSec < 0.001) { Invalidate(); return; }
        _currentSelection = info;
        SelectionChanged?.Invoke(info);
        ShowHud(info);
        Invalidate();
    }

    private void ShowHud(SelectionInfo info)
    {
        if (_hud == null)
        {
            _hud = new Panel { BackColor = Color.FromArgb(24, 26, 32), Padding = new Padding(4), AutoSize = true };
            var flow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            foreach (var (label, action) in new (string, CanvasAction)[]
            {
                ("Attenuate", CanvasAction.Attenuate),
                ("Noise Print", CanvasAction.NoisePrint),
                ("Inspect", CanvasAction.Inspect),
                ("Interp", CanvasAction.Interpolate),
                ("Rev", CanvasAction.Reverse),
                ("Del", CanvasAction.Delete),
                ("Copy", CanvasAction.CopyPatch),
                ("Patch", CanvasAction.PastePatch),
                ("FindSim", CanvasAction.FindSimilar),
                ("Solo", CanvasAction.Solo),
            })
            {
                var b = new Button { Text = label, AutoSize = true, Margin = new Padding(2), FlatStyle = FlatStyle.Flat, ForeColor = Color.Gainsboro };
                var a = action;
                // use _currentSelection at click time — the HUD is created once
                // but selections change; captured `info` would go stale and
                // edits would hit the FIRST region ever selected
                b.Click += (_, _) =>
                {
                    if (_currentSelection is { } sel) ActionRequested?.Invoke(sel, a);
                    _hud?.Hide();
                };
                flow.Controls.Add(b);
            }
            Button MkHudButton(string text, CanvasAction act)
            {
                var bb = new Button { Text = text, AutoSize = true, Margin = new Padding(2), FlatStyle = FlatStyle.Flat, ForeColor = Color.FromArgb(255, 190, 120) };
                bb.Click += (_, _) =>
                {
                    if (_currentSelection is { } sel) ActionRequested?.Invoke(sel, act);
                    _hud?.Hide();
                };
                return bb;
            }
            _hud.Controls.Add(flow);

            // comb-brush actions — visible only while a comb f0 is set
            _hudCombAtten = MkHudButton("Comb −12 dB", CanvasAction.CombAtten);
            _hudCombBoost = MkHudButton("Comb +6 dB", CanvasAction.CombBoost);
            flow.Controls.Add(_hudCombAtten);
            flow.Controls.Add(_hudCombBoost);
            _hudCombAtten.Visible = _hudCombBoost.Visible = _combF0 > 0;

            Controls.Add(_hud);
        }
        else
        {
            _hudCombAtten!.Visible = _hudCombBoost!.Visible = _combF0 > 0;
        }
        // position near selection centre
        int cx = SecToX((info.StartSec + info.EndSec) / 2);
        int cy = FreqToY((info.FreqLowHz + info.FreqHighHz) / 2);
        // PreferredSize — Width/Height aren't reliable until after first layout
        var psz = _hud.PreferredSize;
        _hud.Location = new Point(Math.Clamp(cx - psz.Width / 2, 4, Math.Max(4, Width - psz.Width - 4)),
            Math.Clamp(cy + 10, 4, Math.Max(4, Height - psz.Height - 4)));
        _hud.Visible = true;
        _hud.BringToFront();
    }

    /// <summary>Median voiced pitch around <paramref name="centerSec"/>
    /// via autocorrelation pitch tracking (±2.5 s window).</summary>
    private double EstimateF0(double centerSec)
    {
        if (_exhibit == null) return 0;
        int sr = _exhibit.SampleRate, ch = _exhibit.Channels;
        long half = (long)(2.5 * sr);
        long c = (long)(centerSec * sr);
        long s = Math.Max(0, c - half);
        long e = Math.Min(_exhibit.TotalFrames, c + half);
        if (e - s < sr) return 0;
        var slice = new float[(int)((e - s) * ch)];
        Array.Copy(_exhibit.Samples, s * ch, slice, 0, slice.Length);
        var rep = PitchTracker.Analyze(slice, ch, sr,
            frameMs: 40, hopMs: 20, minFreq: 60, maxFreq: 600);
        var voiced = rep.Frames
            .Where(f => f.Confidence > 0.4 && f.FrequencyHz > 0)
            .Select(f => f.FrequencyHz).OrderBy(x => x).ToList();
        return voiced.Count == 0 ? 0 : voiced[voiced.Count / 2];
    }

    private void BuildContextMenu()
    {
        _ctxMenu = new ContextMenuStrip();
        _ctxMenu.Items.Add("Playhead here", null, (_, _) =>
        {
            if (_hasHover) SeekRequested?.Invoke(XToSec((int)_hoverPos.X));
        });
        _ctxMenu.Items.Add("Zoom to selection", null, (_, _) =>
        {
            if (_currentSelection == null) return;
            _viewStart = Math.Max(0, _currentSelection.StartSec - 0.05);
            _viewDuration = Math.Min(_exhibit!.DurationSeconds,
                _currentSelection.EndSec - _currentSelection.StartSec + 0.1);
            Invalidate();
            ViewChanged?.Invoke();
        });
        _ctxMenu.Items.Add("Zoom full", null, (_, _) => ZoomFull());
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _ctxMenu.Items.Add("Re-detect comb f0 here", null, (_, _) =>
        {
            _combF0 = EstimateF0(XToSec((int)_hoverPos.X));
            if (_combF0 <= 0) _combF0 = 120;
            Invalidate();
        });
        _ctxMenu.Items.Add("Clear comb brush", null, (_, _) => { _combF0 = 0; Invalidate(); });
        _ctxMenu.Items.Add(new ToolStripSeparator());
        _ctxMenu.Items.Add("ENF grid match…", null, (_, _) => EnfMatchRequested?.Invoke());
        MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && _hasHover) _ctxMenu?.Show(this, e.Location);
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _ctxMenu?.Dispose(); _hud?.Dispose(); }
        base.Dispose(disposing);
    }
}
