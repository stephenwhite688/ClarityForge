using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using ClarityForge.UI.Audio;

namespace ClarityForge.UI.Controls;

/// <summary>
/// Multi-track forensic timeline lanes (UI spec part 3 §2): each loaded
/// recording gets a lane sharing the exhibit's time axis. Click a lane
/// to select it and mark a candidate position; Pin A / Pin B store
/// file-domain markers used for clock-drift measurement; drag-compensated
/// lanes redraw on the corrected buffer. Double-click seeks the exhibit.
/// </summary>
public sealed class TimelineLanes : Control
{
    public sealed class Lane
    {
        public string Name = "";
        public Exhibit? Source;
        public bool IsExhibit;
        public double OffsetSec;          // lane origin on the exhibit axis
        public double? PinA, PinB;         // file-domain seconds
        public double CompK = 1.0;         // applied varispeed factor: display = file × K
        public double? DriftPpm;
        public string? CompPath;
        public float[]? CompSamples;       // drift-compensated buffer
        public int CompSampleRate;
        public float[] Peaks = Array.Empty<float>();  // 2 floats per bin: min, max
        public int PeakBins;
        public double DisplayDurationSec;
        public bool Selected;

        /// <summary>Samples the lane should draw (compensated if present).</summary>
        public (float[] Data, int Rate, int Channels, double Duration) Display()
        {
            if (CompSamples is { } c && c.Length > 0)
            {
                int cch = Source?.Channels ?? 2;
                return (c, CompSampleRate, cch,
                    (double)c.Length / Math.Max(1, CompSampleRate * cch));
            }
            var s = Source;
            return s is null ? (Array.Empty<float>(), 0, 2, 0)
                : (s.Samples, s.SampleRate, s.Channels, s.DurationSeconds);
        }
    }

    public readonly List<Lane> Lanes = new();

    // ---- events ----
    public event Action? LoadRefRequested;
    public event Action? MeasureRequested;
    public event Action? CompensateRequested;
    public event Action? RemoveRequested;
    public event Action? ClearPinsRequested;
    /// <summary>(startSec, endSec) exhibit-axis seconds from EXHIBIT lane pins.</summary>
    public event Action<double, double>? ExtractRegionRequested;
    /// <summary>(startSec, endSec) exhibit-axis seconds from EXHIBIT lane pins.</summary>
    public event Action<double, double>? EnhanceRegionRequested;
    /// <summary>(laneIndex, exhibit-axis seconds)</summary>
    public event Action<int, double>? LaneClicked;
    public event Action<double>? SeekRequested;
    public event Action<string>? Notify;
    /// <summary>Fired when the lane count changes so the host can resize the row.</summary>
    public event Action? LanesChanged;

    /// <summary>Row height needed for the pane title inset (~36px), header,
    /// and every lane.</summary>
    public int DesiredHeight => Math.Max(80, 36 + HeaderH + Lanes.Count * LaneH + 8);

    // ---- state ----
    private const int HeaderH = 30;
    private const int LaneH = 26;
    // shared time axis: same x-extent as SpectralCanvas.PlotRect (46px axis, 4px right)
    private const int AxisW = 46;
    private const int AxisR = 4;
    private const int PeakBins = 2048;
    private double _exhDuration;
    private double _viewStartSec, _viewEndSec = -1;   // exhibit-axis seconds; unset → full duration
    private double _playheadSec = -1;
    private double _lastClickExh = -1;
    private int _selected = -1;

    private readonly Button _loadBtn, _pinABtn, _pinBBtn, _measureBtn, _compBtn, _remBtn, _clearBtn, _extractBtn, _enhanceBtn;
    private readonly Label _info;
    private static readonly Pen GridPen = new(Color.FromArgb(55, 65, 82));

    public TimelineLanes()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(16, 18, 24);
        ForeColor = Color.Gainsboro;

        var head = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = HeaderH, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Padding = new Padding(4, 3, 4, 0),
        };
        _loadBtn = MkBtn("+ Ref track");
        _pinABtn = MkBtn("Pin A");
        _pinBBtn = MkBtn("Pin B");
        _measureBtn = MkBtn("Measure drift");
        _compBtn = MkBtn("Compensate");
        _remBtn = MkBtn("Remove");
        _clearBtn = MkBtn("Clear pins");
        _extractBtn = MkBtn("Extract");
        _enhanceBtn = MkBtn("Enhance");
        _info = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(140, 150, 165),
            Padding = new Padding(8, 6, 0, 0), Text = "timeline lanes",
        };
        head.Controls.AddRange(new Control[] { _loadBtn, _pinABtn, _pinBBtn, _measureBtn, _compBtn, _remBtn, _clearBtn, _extractBtn, _enhanceBtn, _info });
        Controls.Add(head);

        _loadBtn.Click += (_, _) => LoadRefRequested?.Invoke();
        _pinABtn.Click += (_, _) => SetPin(true);
        _pinBBtn.Click += (_, _) => SetPin(false);
        _measureBtn.Click += (_, _) => MeasureRequested?.Invoke();
        _compBtn.Click += (_, _) => CompensateRequested?.Invoke();
        _remBtn.Click += (_, _) => RemoveRequested?.Invoke();
        _clearBtn.Click += (_, _) => ClearPinsRequested?.Invoke();
        _extractBtn.Click += (_, _) => { if (TryGetPinRegion(out var s, out var e)) ExtractRegionRequested?.Invoke(s, e); };
        _enhanceBtn.Click += (_, _) => { if (TryGetPinRegion(out var s, out var e)) EnhanceRegionRequested?.Invoke(s, e); };
    }

    private static Button MkBtn(string text) => new()
    {
        Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
        ForeColor = Color.Gainsboro, BackColor = Color.FromArgb(38, 42, 52),
        Margin = new Padding(2, 1, 2, 1), Font = new Font("Segoe UI", 8f),
    };

    // ================= public API =================
    public void SetExhibitDuration(double sec) { _exhDuration = Math.Max(0.001, sec); Invalidate(); }
    public void SetPlayhead(double sec) { _playheadSec = sec; Invalidate(); }

    /// <summary>Syncs the lane time axis to the spectral canvas view window
    /// (exhibit-axis seconds). Until set, lanes show the full exhibit.</summary>
    public void SetView(double startSec, double endSec)
    {
        double s = Math.Max(0, startSec), e = Math.Max(s + 0.001, endSec);
        if (Math.Abs(s - _viewStartSec) < 1e-9 && Math.Abs(e - _viewEndSec) < 1e-9) return;
        _viewStartSec = s; _viewEndSec = e; Invalidate();
    }

    private (double S, double E) ViewSpan()
        => _viewEndSec > _viewStartSec ? (_viewStartSec, _viewEndSec) : (0, _exhDuration);
    public int SelectedIndex => _selected;
    public Lane? Selected => _selected >= 0 && _selected < Lanes.Count ? Lanes[_selected] : null;

    public void NotifyStatus(string s) { _info.Text = s; }

    public void AddExhibitLane(Exhibit ex)
    {
        Lanes.Clear();
        _selected = 0;
        Lanes.Add(new Lane
        {
            Name = "EXHIBIT", Source = ex, IsExhibit = true,
            OffsetSec = 0, Selected = true,
        });
        RecomputePeaks(0);
        Invalidate();
        LanesChanged?.Invoke();
    }

    public Lane AddTrackLane(Exhibit ex, string name)
    {
        var lane = new Lane { Name = name, Source = ex };
        Lanes.Add(lane);
        RecomputePeaks(Lanes.Count - 1);
        Select(Lanes.Count - 1);
        Invalidate();
        LanesChanged?.Invoke();
        return lane;
    }

    public void RemoveLane(int i)
    {
        if (i <= 0 || i >= Lanes.Count) return;   // never remove exhibit
        Lanes.RemoveAt(i);
        if (_selected >= Lanes.Count) _selected = Lanes.Count - 1;
        for (int k = 0; k < Lanes.Count; k++) Lanes[k].Selected = k == _selected;
        Invalidate();
        LanesChanged?.Invoke();
    }

    public void ClearAllLanes()
    {
        if (Lanes.Count > 1) Lanes.RemoveRange(1, Lanes.Count - 1);
        _selected = 0;
        if (Lanes.Count > 0) { Lanes[0].PinA = Lanes[0].PinB = null; Lanes[0].Selected = true; }
        Invalidate();
        LanesChanged?.Invoke();
    }

    public void ClearPins(int i)
    {
        if (i < 0 || i >= Lanes.Count) return;
        Lanes[i].PinA = Lanes[i].PinB = null;
        Invalidate();
    }

    public void SetDrift(int i, double? ppm)
    {
        if (i >= 0 && i < Lanes.Count) { Lanes[i].DriftPpm = ppm; Invalidate(); }
    }

    /// <summary>File-domain seconds for an exhibit-axis position.</summary>
    public double ExhToFile(Lane lane, double exhSec)
        => (exhSec - lane.OffsetSec) / Math.Max(1e-6, lane.CompK);

    public void ApplyCompensation(int i, float[] compSamples, int sampleRate,
        string path, double k, double driftPpm)
    {
        if (i <= 0 || i >= Lanes.Count) return;
        var lane = Lanes[i];
        lane.CompSamples = compSamples;
        lane.CompSampleRate = sampleRate;
        lane.CompK = k;
        lane.CompPath = path;
        lane.DriftPpm = driftPpm;
        // snap offset so pin A (if set) lands on the exhibit's pin A
        if (lane.PinA is { } pa && Lanes.Count > 0 && Lanes[0].PinA is { } ea)
            lane.OffsetSec = ea - pa * k;
        RecomputePeaks(i);
        Invalidate();
    }

    public void ResetCompensation(int i)
    {
        if (i <= 0 || i >= Lanes.Count) return;
        var lane = Lanes[i];
        lane.CompSamples = null; lane.CompK = 1.0; lane.CompPath = null;
        lane.DriftPpm = null;
        RecomputePeaks(i);
        Invalidate();
    }

    private void Select(int i)
    {
        _selected = i;
        for (int k = 0; k < Lanes.Count; k++) Lanes[k].Selected = k == i;
        Invalidate();
    }

    private void SetPin(bool isA)
    {
        var lane = Selected;
        if (lane is null) { Notify?.Invoke("select a lane first"); return; }
        double exh = _lastClickExh >= 0 ? _lastClickExh : _playheadSec;
        if (exh < 0) { Notify?.Invoke("click a lane position or start playback first"); return; }
        double fileT = ExhToFile(lane, exh);
        var (data, rate, ch, dur) = lane.Display();
        fileT = Math.Clamp(fileT, 0, Math.Max(0, dur - 0.001));
        if (isA) lane.PinA = fileT; else lane.PinB = fileT;
        Invalidate();
        Notify?.Invoke($"{lane.Name} pin {(isA ? "A" : "B")} @ {fileT:F3}s (file time)");
    }

    /// <summary>Resolves the EXHIBIT lane's Pin A/B into an ordered
    /// exhibit-axis second range; reports problems via <see cref="Notify"/>.</summary>
    public bool TryGetPinRegion(out double startSec, out double endSec)
    {
        startSec = endSec = 0;
        if (Lanes.Count == 0) { Notify?.Invoke("no exhibit loaded"); return false; }
        var lane = Lanes[0];
        if (lane.PinA is not { } a || lane.PinB is not { } b)
        { Notify?.Invoke("set Pin A and Pin B on the EXHIBIT lane first"); return false; }
        double sa = lane.OffsetSec + a * lane.CompK, sb = lane.OffsetSec + b * lane.CompK;
        startSec = Math.Min(sa, sb); endSec = Math.Max(sa, sb);
        if (endSec - startSec < 0.01) { Notify?.Invoke("pins too close — need at least 10 ms"); return false; }
        return true;
    }

    // ================= peaks =================
    private void RecomputePeaks(int laneIndex)
    {
        if (laneIndex < 0 || laneIndex >= Lanes.Count) return;
        var lane = Lanes[laneIndex];
        var (data, rate, ch, dur) = lane.Display();
        if (data.Length == 0 || ch <= 0) { lane.Peaks = Array.Empty<float>(); lane.PeakBins = 0; return; }
        lane.DisplayDurationSec = dur;
        int frames = data.Length / ch;
        var peaks = new float[PeakBins * 2];
        for (int b = 0; b < PeakBins; b++)
        {
            long s = (long)((double)b / PeakBins * frames);
            long e = Math.Max(s + 1, (long)((double)(b + 1) / PeakBins * frames));
            float mn = float.MaxValue, mx = float.MinValue;
            for (long i = s; i < e; i += Math.Max(1, (int)((e - s) / 512)))
            {
                float m = 0;
                for (int c = 0; c < ch && c < 2; c++) m += data[(int)i * ch + c];
                m /= Math.Min(ch, 2);
                if (m < mn) mn = m;
                if (m > mx) mx = m;
            }
            peaks[b * 2] = mn == float.MaxValue ? 0 : mn;
            peaks[b * 2 + 1] = mx == float.MinValue ? 0 : mx;
        }
        lane.Peaks = peaks;
        lane.PeakBins = PeakBins;
    }

    // ================= painting =================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        int top = HeaderH;
        int plotL = AxisW, plotR = Width - AxisR, plotW = Math.Max(10, plotR - plotL);
        if (_exhDuration <= 0 || Lanes.Count == 0) return;

        var (vS, vE) = ViewSpan();
        double vSpan = Math.Max(0.001, vE - vS);
        int lanesBottom = Math.Min(Height - 2, top + Lanes.Count * LaneH);
        int SecX(double s) => plotL + (int)((s - vS) / vSpan * plotW);

        using (var f = new Font(Font.FontFamily, 7f))
        {
            double step = NiceStep(vSpan / 8);
            for (double t = Math.Ceiling(vS / step) * step; t <= vE; t += step)
            {
                int x = SecX(t);
                g.DrawLine(GridPen, x, top, x, lanesBottom);
                double rel = t - vS;
                string lbl = vSpan < 2 ? $"{rel * 1000:F0}ms"
                    : vSpan < 120 ? $"{rel:F1}s" : $"{(int)rel / 60}:{(int)rel % 60:D2}";
                TextRenderer.DrawText(g, lbl, f,
                    new Point(x + 2, top + 1), Color.FromArgb(90, 100, 115));
            }
        }

        for (int li = 0; li < Lanes.Count; li++)
        {
            var lane = Lanes[li];
            int y0 = top + li * LaneH;
            if (y0 + LaneH > Height) break;
            var row = new Rectangle(0, y0, Width, LaneH);
            using (var bg = new SolidBrush(lane.Selected
                ? Color.FromArgb(30, 38, 52) : Color.FromArgb(20, 22, 28)))
                g.FillRectangle(bg, row);
            g.DrawLine(GridPen, 0, y0 + LaneH - 1, Width, y0 + LaneH - 1);

            // waveform across the shared plot extent
            DrawLaneWave(g, lane, plotL, y0 + 2, plotW, LaneH - 5, vS, vSpan);

            // pins: A green, B orange — positioned at file-time × CompK + offset
            DrawPin(g, lane, lane.PinA, plotL, plotW, y0, LaneH, Color.FromArgb(90, 220, 120), "A", vS, vSpan);
            DrawPin(g, lane, lane.PinB, plotL, plotW, y0, LaneH, Color.FromArgb(255, 170, 80), "B", vS, vSpan);

            // lane label last — dark chip keeps it readable over the waveform
            string drift = lane.DriftPpm is { } p ? $"  {p:+0.000;-0.000} ppm" : "";
            string comp = lane.CompK != 1.0 ? $"  ×{lane.CompK:F6}" : "";
            string lbl = $"{lane.Name}{drift}{comp}";
            var lsz = TextRenderer.MeasureText(lbl, Font);
            using (var lb = new SolidBrush(Color.FromArgb(13, 14, 18)))
                g.FillRectangle(lb, new Rectangle(6, y0 + 4, lsz.Width + 8, lsz.Height + 2));
            TextRenderer.DrawText(g, lbl, Font, new Point(10, y0 + 5),
                lane.IsExhibit ? Color.FromArgb(120, 220, 255) : Color.Gainsboro);
        }

        // playhead — same x as the canvas playhead on the shared axis
        if (_playheadSec >= vS && _playheadSec <= vE)
        {
            int x = SecX(_playheadSec);
            using var pen = new Pen(Color.FromArgb(255, 90, 90), 1.5f);
            g.DrawLine(pen, x, top, x, lanesBottom);
        }
    }

    private static double NiceStep(double raw)
    {
        double[] steps = { 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300 };
        foreach (var s in steps) if (s >= raw) return s;
        return 600;
    }

    private void DrawLaneWave(Graphics g, Lane lane, int x0, int y0, int w, int h,
        double vS, double vSpan)
    {
        if (lane.Peaks.Length < 2 || lane.PeakBins <= 0) return;
        double dur = Math.Max(0.001, lane.DisplayDurationSec);
        int mid = y0 + h / 2;
        float amp = h * 0.45f;
        using var pen = new Pen(lane.IsExhibit
            ? Color.FromArgb(90, 160, 220) : Color.FromArgb(140, 190, 140));
        for (int px = 0; px < w; px++)
        {
            double exhT = vS + (double)px / w * vSpan;
            double dispT = exhT - lane.OffsetSec;          // display-domain time
            if (dispT < 0 || dispT >= dur) continue;
            int bin = Math.Min(lane.PeakBins - 1, (int)(dispT / dur * lane.PeakBins));
            float mn = lane.Peaks[bin * 2], mx = lane.Peaks[bin * 2 + 1];
            int yTop = mid - (int)(mx * amp);
            int yBot = mid - (int)(mn * amp);
            g.DrawLine(pen, x0 + px, yTop, x0 + px, Math.Max(yTop + 1, yBot));
        }
    }

    private void DrawPin(Graphics g, Lane lane, double? pinFile, int x0, int w,
        int y0, int h, Color color, string tag, double vS, double vSpan)
    {
        if (pinFile is not { } pf) return;
        double exhT = lane.OffsetSec + pf * lane.CompK;
        if (_exhDuration <= 0) return;
        int x = x0 + (int)((exhT - vS) / vSpan * w);
        if (x < x0 - 2 || x > x0 + w + 2) return;
        using var pen = new Pen(color, 1.5f);
        g.DrawLine(pen, x, y0, x, y0 + h);
        TextRenderer.DrawText(g, tag, new Font(Font.FontFamily, 7f, FontStyle.Bold),
            new Point(x + 2, y0 + 1), color);
    }

    // ================= input =================
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            int li = LaneAt(e.Y);
            if (li >= 0)
            {
                Select(li);
                _lastClickExh = ExhTimeAt(e.X);
                LaneClicked?.Invoke(li, _lastClickExh);
            }
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        double t = ExhTimeAt(e.X);
        if (t >= 0) SeekRequested?.Invoke(t);
    }

    private int LaneAt(int y)
    {
        if (y < HeaderH) return -1;
        int li = (y - HeaderH) / LaneH;
        return li >= 0 && li < Lanes.Count ? li : -1;
    }

    private double ExhTimeAt(int x)
    {
        int plotL = AxisW, plotW = Math.Max(10, Width - AxisR - plotL);
        if (x < plotL) return -1;
        var (vS, vE) = ViewSpan();
        double span = Math.Max(0.001, vE - vS);
        return vS + Math.Clamp((double)(x - plotL) / plotW, 0, 1) * span;
    }
}
