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
    /// <summary>(laneIndex, exhibit-axis seconds)</summary>
    public event Action<int, double>? LaneClicked;
    public event Action<double>? SeekRequested;
    public event Action<string>? Notify;
    /// <summary>Fired when the lane count changes so the host can resize the row.</summary>
    public event Action? LanesChanged;

    /// <summary>Row height needed for the pane title inset (~36px), header,
    /// every lane, and one labelled spare slot for additional tracks.</summary>
    public int DesiredHeight => Math.Max(80, 36 + HeaderH + (Lanes.Count + 1) * LaneH + 8);

    // ---- state ----
    private const int HeaderH = 30;
    private const int LaneH = 26;
    private const int LabelW = 150;
    private const int PeakBins = 2048;
    private double _exhDuration;
    private double _playheadSec = -1;
    private double _lastClickExh = -1;
    private int _selected = -1;

    private readonly Button _loadBtn, _pinABtn, _pinBBtn, _measureBtn, _compBtn, _remBtn, _clearBtn;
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
        _info = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(140, 150, 165),
            Padding = new Padding(8, 6, 0, 0), Text = "timeline lanes",
        };
        head.Controls.AddRange(new Control[] { _loadBtn, _pinABtn, _pinBBtn, _measureBtn, _compBtn, _remBtn, _clearBtn, _info });
        Controls.Add(head);

        _loadBtn.Click += (_, _) => LoadRefRequested?.Invoke();
        _pinABtn.Click += (_, _) => SetPin(true);
        _pinBBtn.Click += (_, _) => SetPin(false);
        _measureBtn.Click += (_, _) => MeasureRequested?.Invoke();
        _compBtn.Click += (_, _) => CompensateRequested?.Invoke();
        _remBtn.Click += (_, _) => RemoveRequested?.Invoke();
        _clearBtn.Click += (_, _) => ClearPinsRequested?.Invoke();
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
        int plotL = LabelW, plotR = Width - 6, plotW = Math.Max(10, plotR - plotL);
        if (_exhDuration <= 0 || Lanes.Count == 0) return;

        // one labelled spare slot under the real lanes — makes clear the
        // space is an empty lane for additional tracks, not missing content
        bool showSpare = top + (Lanes.Count + 1) * LaneH <= Height;
        int lanesBottom = Math.Min(Height - 2, top + (Lanes.Count + (showSpare ? 1 : 0)) * LaneH);
        using (var f = new Font(Font.FontFamily, 7f))
        {
            for (int sec = 0; sec <= (int)Math.Ceiling(_exhDuration); sec += Math.Max(1, (int)(_exhDuration / 8)))
            {
                int x = plotL + (int)(sec / _exhDuration * plotW);
                g.DrawLine(GridPen, x, top, x, lanesBottom);
                TextRenderer.DrawText(g, $"{sec / 60:00}:{sec % 60:00}", f,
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

            // label
            string drift = lane.DriftPpm is { } p ? $"  {p:+0.000;-0.000} ppm" : "";
            string comp = lane.CompK != 1.0 ? $"  ×{lane.CompK:F6}" : "";
            TextRenderer.DrawText(g, $"{lane.Name}{drift}{comp}", Font,
                new Point(4, y0 + 5), lane.IsExhibit ? Color.FromArgb(120, 220, 255) : Color.Gainsboro);

            // waveform
            DrawLaneWave(g, lane, plotL, y0 + 2, plotW, LaneH - 5);

            // pins: A green, B orange — positioned at file-time × CompK + offset
            DrawPin(g, lane, lane.PinA, plotL, plotW, y0, LaneH, Color.FromArgb(90, 220, 120), "A");
            DrawPin(g, lane, lane.PinB, plotL, plotW, y0, LaneH, Color.FromArgb(255, 170, 80), "B");
        }

        if (showSpare)
        {
            int y0 = top + Lanes.Count * LaneH;
            using (var bg = new SolidBrush(Color.FromArgb(14, 15, 19)))
                g.FillRectangle(bg, new Rectangle(0, y0, Width, LaneH));
            g.DrawLine(GridPen, 0, y0 + LaneH - 1, Width, y0 + LaneH - 1);
            TextRenderer.DrawText(g, "SPARE", Font, new Point(4, y0 + 5), Color.FromArgb(120, 220, 255));
            TextRenderer.DrawText(g, "empty lane — load a reference track to compare",
                new Font(Font.FontFamily, 8f), new Point(plotL + 6, y0 + 8), Color.FromArgb(130, 140, 155));
        }

        // playhead
        if (_playheadSec >= 0 && _exhDuration > 0)
        {
            int x = plotL + (int)(_playheadSec / _exhDuration * plotW);
            using var pen = new Pen(Color.FromArgb(255, 90, 90), 1.5f);
            g.DrawLine(pen, x, top, x, lanesBottom);
        }
    }

    private void DrawLaneWave(Graphics g, Lane lane, int x0, int y0, int w, int h)
    {
        if (lane.Peaks.Length < 2 || lane.PeakBins <= 0) return;
        double dur = Math.Max(0.001, lane.DisplayDurationSec);
        int mid = y0 + h / 2;
        float amp = h * 0.45f;
        using var pen = new Pen(lane.IsExhibit
            ? Color.FromArgb(90, 160, 220) : Color.FromArgb(140, 190, 140));
        for (int px = 0; px < w; px++)
        {
            double exhT = (double)px / w * _exhDuration;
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
        int y0, int h, Color color, string tag)
    {
        if (pinFile is not { } pf) return;
        double exhT = lane.OffsetSec + pf * lane.CompK;
        if (_exhDuration <= 0) return;
        int x = x0 + (int)(exhT / _exhDuration * w);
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
        int plotL = LabelW, plotW = Math.Max(10, Width - 6 - plotL);
        if (x < plotL) return -1;
        return Math.Clamp((double)(x - plotL) / plotW, 0, 1) * _exhDuration;
    }
}
