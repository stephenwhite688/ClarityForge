using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ClarityForge.UI.Panels;

/// <summary>
/// Right dock: tabbed forensic inspector — live report, audit ledger,
/// file/container info, and processor parameter overrides.
/// Implemented as a sidebar list + page host (not a TabControl) so all
/// tab names stay visible in the narrow dock — a TabControl clipped
/// most headers at this width.
/// </summary>
public sealed class InspectorPanel : Panel
{
    public readonly TextBox Report = MakeLog();
    public readonly TextBox Audit = MakeLog();
    public readonly TextBox FileInfo = MakeLog();
    public readonly TextBox Params = new()
    {
        Dock = DockStyle.Fill, Multiline = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 8.5f),
        BackColor = Color.FromArgb(30, 32, 40), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };

    // Voice tab — sliders for voiceiso / neuralden / spksep overrides
    public readonly VoicePanel Voice = new();

    // Presets tab
    public readonly ListBox PresetList = new()
    {
        Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 32, 40),
        ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None,
    };
    public readonly Button PresetSave = new() { Text = "Save current…", AutoSize = true };
    public readonly Button PresetLoad = new() { Text = "Load", AutoSize = true };
    public readonly Button PresetDelete = new() { Text = "Delete", AutoSize = true };
    public readonly Button PresetRefresh = new() { Text = "Refresh", AutoSize = true };

    // Vowel tab
    public readonly Controls.FormantWidget Vowel = new() { Dock = DockStyle.Fill };

    // Transcript tab — interactive word-timestamped view
    public readonly Controls.TranscriptView Transcript = new();

    // Copilot tab — tier-2 assistive LLM (output is NOT evidence)
    public readonly TextBox CopilotOutput = MakeLog();
    public readonly TextBox CopilotInput = new()
    {
        Dock = DockStyle.Bottom, Height = 56, Multiline = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f),
        BackColor = Color.FromArgb(30, 32, 40), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.FixedSingle,
    };
    public readonly Button CopilotSend = new() { Text = "Ask", AutoSize = true };
    public readonly Button CopilotSummarise = new() { Text = "Summarise transcript", AutoSize = true };
    public readonly Button CopilotSearch = new() { Text = "Find in transcript", AutoSize = true };
    public readonly Button CopilotClear = new() { Text = "Clear", AutoSize = true };

    private readonly ListBox _tabList = new()
    {
        Dock = DockStyle.Left, Width = 74, IntegralHeight = false,
        BackColor = Color.FromArgb(20, 21, 26), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 8.5f),
    };
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill };
    private readonly List<Panel> _pages = new();
    private bool _suppress;

    /// <summary>Index of the selected page (-1 if none).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _tabList.SelectedIndex;
        set { if (value >= 0 && value < _pages.Count) _tabList.SelectedIndex = value; }
    }

    /// <summary>All pages, in display order.</summary>
    public IEnumerable<Panel> TabPages => _pages;

    public InspectorPanel()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(24, 25, 30);
        ForeColor = Color.Gainsboro;

        _tabList.SelectedIndexChanged += OnTabSelected;
        _pageHost.BackColor = Color.FromArgb(24, 25, 30);
        // fill host first, sidebar second → sidebar takes the left edge
        Controls.Add(_pageHost);
        Controls.Add(_tabList);

        AddPage("Report", Report);
        AddPage("Audit", Audit);
        AddPage("File", FileInfo);
        AddPage("Params", Params);
        AddPage("Voice", Voice);
        AddPage("Vowel", Vowel);
        AddPage("Transcript", Transcript);

        var copilotBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true, Padding = new Padding(2),
        };
        copilotBar.Controls.AddRange(new Control[]
            { CopilotSend, CopilotSummarise, CopilotSearch, CopilotClear });
        var copilotPage = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(24, 25, 30) };
        CopilotOutput.Dock = DockStyle.Fill;
        CopilotInput.Dock = DockStyle.Bottom;
        copilotPage.Controls.Add(CopilotOutput);
        copilotPage.Controls.Add(CopilotInput);
        copilotPage.Controls.Add(copilotBar);
        AddPage("Copilot", copilotPage);

        var presetBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true, Padding = new Padding(2),
        };
        presetBar.Controls.AddRange(new Control[] { PresetSave, PresetLoad, PresetDelete, PresetRefresh });
        var presetPage = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(24, 25, 30) };
        PresetList.Dock = DockStyle.Fill;
        presetPage.Controls.Add(PresetList);
        presetPage.Controls.Add(presetBar);
        AddPage("Presets", presetPage);

        Params.Text =
            "Processor parameter overrides, one per line.\n" +
            "Format: <processor>.<Property> = <value>\n" +
            "e.g. dehum.FundamentalHz = 100\n" +
            "     dehiss.OverSubtraction = 3\n" +
            "     dethump.DuckFloor = 0.05\n" +
            "Processors: declip declick decrackle dethump spectralrepair\n" +
            "            tonenotch dehum dehiss dereverb comb whisper\n" +
            "            bwext eqmatch loudness";

        // default to Audit — the report box stays hidden until asked for
        _tabList.SelectedIndex = 1;
    }

    private void AddPage(string title, Control content)
    {
        var page = new Panel { BackColor = Color.FromArgb(24, 25, 30) };
        // store the title for title-based selection
        page.Tag = title;
        content.Dock = DockStyle.Fill;
        page.Controls.Add(content);
        _pages.Add(page);
        _tabList.Items.Add(title);
    }

    private void OnTabSelected(object? s, EventArgs e)
    {
        if (_suppress) return;
        _suppress = true;
        try
        {
            _pageHost.Controls.Clear();
            int i = _tabList.SelectedIndex;
            if (i >= 0 && i < _pages.Count)
            {
                var page = _pages[i];
                page.Dock = DockStyle.Fill;
                _pageHost.Controls.Add(page);
            }
        }
        finally { _suppress = false; }
    }

    /// <summary>Selects the page with the given title, if present.</summary>
    public void SelectTab(Panel? page)
    {
        int i = page is null ? -1 : _pages.IndexOf(page);
        if (i >= 0) SelectedIndex = i;
    }

    /// <summary>Selects the page with the given title.</summary>
    public void SelectTabByTitle(string title)
    {
        var page = _pages.FirstOrDefault(p => (string?)p.Tag == title);
        if (page != null) SelectedIndex = _pages.IndexOf(page);
    }

    private static TextBox MakeLog() => new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9f),
        BackColor = Color.FromArgb(30, 32, 40), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };

    public void SetFileInfo(string text) { FileInfo.Text = text; }
    public void AppendAudit(string line)
    {
        Audit.AppendText($"[{DateTime.Now:HH:mm:ss.fff}] {line}{Environment.NewLine}");
    }
    public void SetReport(string text) { Report.Text = text; }
}
