using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ClarityForge.UI.Panels;

/// <summary>
/// Voice-isolation parameter sliders — friendly front-end for the
/// voiceiso / neuralden / spksep processor overrides. Changes are
/// reported as <c>&lt;processor&gt;.&lt;Property&gt; = &lt;value&gt;</c>
/// pairs through <see cref="ParamChanged"/>; the host writes them into
/// the Params override text so BuildOptions picks them up unchanged.
/// </summary>
public sealed class VoicePanel : Panel
{
    /// <summary>(overrideKey, valueString) e.g. ("neuralden.WetMix", "0.85").</summary>
    public event Action<string, string>? ParamChanged;

    private readonly FlowLayoutPanel _body = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, AutoScroll = true,
        BackColor = Color.FromArgb(24, 25, 30), Padding = new Padding(6, 4, 6, 4),
    };

    private bool _syncing;
    private readonly List<(string Key, Action<string> Apply)> _controls = new();

    public VoicePanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(24, 25, 30);
        _body.Controls.Add(Header("enable the node in Processor Chain for these to apply"));

        // ---- classical voice isolation (voiceiso) ----
        _body.Controls.Add(Header("Voice isolation (spectral)"));
        AddSlider("voiceiso", "NoiseReductionDb", "Noise reduction", 0, 48, 24,
            v => $"{v} dB");
        AddSlider("voiceiso", "OverSubtraction", "Over-subtraction", 10, 40, 20,
            v => (v / 10.0).ToString("0.0", CultureInfo.InvariantCulture), v => v / 10.0);
        AddSlider("voiceiso", "OutOfBandDb", "Out-of-band cut", -24, 0, -8,
            v => $"{v} dB");
        AddSlider("voiceiso", "SideSuppressionDb", "Side suppress", -24, 0, -6,
            v => $"{v} dB");
        AddCheck("voiceiso", "CenterFocus", "Centre focus (mid/side)", true);

        // ---- neural denoise (neuralden) ----
        _body.Controls.Add(Header("Neural denoise (DPDFNet)"));
        AddSlider("neuralden", "WetMix", "Wet mix", 0, 100, 100,
            v => $"{v}%", v => v / 100.0);
        AddSlider("neuralden", "SideSuppressionDb", "Side suppress", -24, 0, -6,
            v => $"{v} dB");
        AddCheck("neuralden", "CenterFocus", "Centre focus (mid/side)", true);
        AddCombo("neuralden", "Model", "Model", new[] { "dpdfnet8", "dpdfnet2" }, "dpdfnet8");

        // ---- speaker separation (spksep) ----
        _body.Controls.Add(Header("Speaker separation (MossFormer2)"));
        AddSlider("spksep", "SpeakerIndex", "Stem", 0, 1, 0,
            v => v == 0 ? "A" : "B");

        Controls.Add(_body);
    }

    // ================= builders =================
    private void AddSlider(string proc, string prop, string label,
        int min, int max, int defBar, Func<int, string> fmt,
        Func<int, double>? toReal = null, Func<double, int>? toBar = null)
    {
        toReal ??= v => v;
        toBar ??= v => (int)Math.Round(v);
        string key = $"{proc}.{prop}";
        var row = Row();
        row.Controls.Add(Lbl(label, 118));
        var bar = new TrackBar
        {
            Minimum = min, Maximum = max, Value = defBar,
            TickStyle = TickStyle.None, Width = 130,
        };
        var val = Lbl("", 52);
        void Show() => val.Text = fmt(bar.Value);
        Show();
        bar.ValueChanged += (_, _) =>
        {
            Show();
            if (!_syncing)
                ParamChanged?.Invoke(key,
                    toReal(bar.Value).ToString("0.###", CultureInfo.InvariantCulture));
        };
        row.Controls.Add(bar);
        row.Controls.Add(val);
        _body.Controls.Add(row);
        _controls.Add((key, v =>
        {
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var d) && toBar(d) is var b && b >= min && b <= max)
            {
                bar.Value = b; Show();
            }
        }));
    }

    private void AddCheck(string proc, string prop, string label, bool def)
    {
        string key = $"{proc}.{prop}";
        var row = Row();
        row.Controls.Add(Lbl(label, 118));
        var cb = new CheckBox { Checked = def, AutoSize = true, ForeColor = Color.Gainsboro };
        cb.CheckedChanged += (_, _) =>
        {
            if (!_syncing) ParamChanged?.Invoke(key, cb.Checked ? "True" : "False");
        };
        row.Controls.Add(cb);
        row.Controls.Add(Lbl("", 52));
        _body.Controls.Add(row);
        _controls.Add((key, v => cb.Checked =
            string.Equals(v, "true", StringComparison.OrdinalIgnoreCase)));
    }

    private void AddCombo(string proc, string prop, string label,
        string[] items, string def)
    {
        string key = $"{proc}.{prop}";
        var row = Row();
        row.Controls.Add(Lbl(label, 118));
        var cb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 130,
            BackColor = Color.FromArgb(30, 32, 40), ForeColor = Color.Gainsboro,
        };
        cb.Items.AddRange(items);
        cb.SelectedItem = def;
        cb.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing && cb.SelectedItem is string s)
                ParamChanged?.Invoke(key, s);
        };
        row.Controls.Add(cb);
        row.Controls.Add(Lbl("", 52));
        _body.Controls.Add(row);
        _controls.Add((key, v => cb.SelectedItem = items.FirstOrDefault(i =>
            string.Equals(i, v, StringComparison.OrdinalIgnoreCase)) ?? def));
    }

    /// <summary>Applies existing <c>proc.prop = value</c> lines from the
    /// Params override text to the matching controls (no events fired).</summary>
    public void SyncFromParams(string paramsText)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paramsText.Split('\n'))
        {
            var l = raw.Trim();
            int eq = l.IndexOf('=');
            if (eq <= 0) continue;
            string lhs = l[..eq].Trim().Replace(" ", "");
            if (lhs.Contains('.'))
                values[lhs] = l[(eq + 1)..].Trim();
        }
        _syncing = true;
        try
        {
            foreach (var (key, apply) in _controls)
                if (values.TryGetValue(key, out var v)) apply(v);
        }
        finally { _syncing = false; }
    }

    private static Panel Row() => new()
    {
        Width = 300, Height = 30, Margin = new Padding(0, 1, 0, 1),
        BackColor = Color.FromArgb(24, 25, 30),
    };

    private static Label Lbl(string text, int w) => new()
    {
        Text = text, Width = w, AutoSize = false, Height = 24,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Color.Gainsboro, BackColor = Color.FromArgb(24, 25, 30),
        Font = new Font("Segoe UI", 8f),
    };

    private static Label Header(string text) => new()
    {
        Text = text, AutoSize = true, Height = 22,
        ForeColor = Color.FromArgb(130, 200, 255),
        BackColor = Color.FromArgb(24, 25, 30),
        Font = new Font("Segoe UI Semibold", 8f),
        Margin = new Padding(0, 8, 0, 2),
    };
}
