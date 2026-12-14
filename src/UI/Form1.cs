using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ClarityForge.Processing;
using ClarityForge.Processing.LLM;
using ClarityForge.Processing.Processors;
using ClarityForge.UI.Audio;
using ClarityForge.UI.Controls;
using ClarityForge.UI.Panels;
using AudioForge.Analysis;
using AudioForge.Core;
using AudioForge.Engine;

namespace ClarityForge.UI;

/// <summary>
/// ClarityForge forensic workstation — spec layout: chain-of-custody top
/// bar, evidence dock, multi-layer spectral canvas, node-graph chain,
/// and tabbed forensic inspector. Dark high-contrast theme throughout.
/// </summary>
public partial class Form1 : Form
{
    // ---------- top bar ----------
    private readonly Label _exhibitName = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 9f) };
    private readonly Label _hashBadge = new() { AutoSize = true, ForeColor = Color.FromArgb(120, 230, 160) };
    private readonly TextBox _caseId = new() { Width = 110 };
    private readonly TextBox _examiner = new() { Width = 110 };
    private readonly CheckBox _masterToggle = new() { Text = "MASTER (read-only)", AutoSize = true };
    private readonly Button _playButton = new() { Text = "Play", Width = 60, Height = 26, Margin = new Padding(1) };
    private readonly Button _stopButton = new() { Text = "Stop", Width = 52, Height = 26, Margin = new Padding(1) };
    private readonly Button _deltaButton = new() { Text = "Δ Residual", Width = 86, FlatStyle = FlatStyle.Flat };
    // fixed width — reserves space even when empty so the transport row
    // doesn't change width (and re-gap RUN) when playback starts/stops
    private readonly Label _positionLabel = new() { AutoSize = false, Width = 115, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Consolas", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(120, 220, 255) };
    private readonly Button _runButton = new() { Text = "RUN", Width = 84, Margin = new Padding(1), Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(30, 90, 160), ForeColor = Color.White };
    private readonly Button _batchButton = new() { Text = "Batch…", Width = 70, Height = 26 };
    private readonly Button _abButton = new() { Text = "A/B: Before", Width = 96, Margin = new Padding(1), Height = 26, FlatStyle = FlatStyle.Flat };
    private readonly Button _blindButton = new() { Text = "BLIND", Width = 70, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(120, 40, 40), ForeColor = Color.White };

    // ---------- blind mode (bias elimination) ----------
    private bool _blindMode;
    private char _blindAfterStream = 'Y';   // randomized STREAM X/Y ↔ before/after map
    private readonly Panel _blindPanel = new() { Dock = DockStyle.Fill, Visible = false, BackColor = Color.FromArgb(18, 19, 24) };
    private readonly TextBox _blindNotes = new()
    {
        Dock = DockStyle.Fill, Multiline = true,
        Font = new Font("Segoe UI", 11f), BackColor = Color.FromArgb(24, 25, 30),
        ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None,
    };
    private TableLayoutPanel? _bottomPanel;
    private FlowLayoutPanel? _topOptions;
    private string? _savedCaseId, _savedExaminer, _savedExhibitName, _savedHashBadge, _savedEvidenceInfo;

    // ---------- docks ----------
    private readonly SpectralCanvas _canvas = new();
    private readonly NodeGraphControl _nodes = new();
    private readonly InspectorPanel _inspector = new();
    private readonly ToolTip _tip = new() { AutoPopDelay = 10000, InitialDelay = 400, ReshowDelay = 150 };
    private readonly TimelineLanes _lanes = new();
    private readonly TextBox _evidenceInfo = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 8.5f),
        BackColor = Color.FromArgb(20, 21, 26), ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };
    private readonly Button _loadButton = new() { Text = "LOAD EXHIBIT…", Dock = DockStyle.Top, Height = 34 };
    private readonly CheckBox _stretchCheck = new() { Text = "WSOLA stretch", AutoSize = true };
    private readonly TextBox _stretchRate = new() { Width = 50, Text = "0.8" };
    private readonly TextBox _eqRefPath = new() { Width = 130 };
    private readonly Button _eqRefBrowse = new() { Text = "EQ ref…", AutoSize = true };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Bottom, Height = 4, Style = ProgressBarStyle.Continuous };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 22, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };

    // ---------- state ----------
    private Exhibit? _exhibit;
    private SpectrogramData? _specBefore;
    private SpectrogramData? _specAfter;
    private string? _lastOutputPath;
    private string? _lastResidualPath;
    private string? _monitorOverride;   // explicit file to monitor (output/residual)
    private bool _masterMode;
    private CancellationTokenSource? _cts;
    private ForensicReport? _lastReport;
    private RealtimePlayer? _player;
    private readonly System.Windows.Forms.Timer _transportTimer = new() { Interval = 120 };
    private readonly HashSet<string> _enabled = new(StringComparer.OrdinalIgnoreCase);
    private bool _spectrogramsBusy;

    // ---------- dosimeter / shuttle / translator ----------
    private readonly ProgressBar _doseBar = new() { Width = 64, Height = 14, Style = ProgressBarStyle.Continuous };
    private readonly Label _doseLabel = new() { Text = "dose —", AutoSize = true, ForeColor = Color.FromArgb(150, 160, 175), Padding = new Padding(4, 4, 0, 0) };
    private readonly Button _subButton = new() { Text = "Sub ÷1", AutoSize = true };
    private readonly Button _transcribeButton = new() { Text = "TRANSCRIBE", AutoSize = true };
    private readonly Button _reportButton = new() { Text = "REPORT", AutoSize = true };
    private readonly Button _inspectButton = new() { Text = "INSPECT", AutoSize = true };
    private CopilotService? _copilot;
    private TranscriptResult? _lastTranscript;
    private readonly object _doseGate = new();
    private double _doseEnergy;
    private long _doseCount;
    private double _dosePeak = -120;
    private long _doseUiTick;
    private long _lastLevelTick;
    private double _dosePct;          // NIOSH-style % dose (100 = 8h @ 85 dB)
    private double _hpOffset = 100.0; // dBFS -> est. dB SPL calibration
    private bool _fatigueWarned;
    private readonly ComboBox _hpProfile = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private bool _shuttleActive;
    private bool _subBusy;
    private int _subDivision = 1;
    private EnfReport? _enfReport;
    private SpectralPatch? _specPatch;
    private (double S, double E)? _soloSel;
    private readonly StereoFieldNode _fieldNode = new();
    private readonly FieldPad _fieldPad = new();
    private DualBinauralNode _dualNode = new(48000, 2) { SourceAEnabled = false, SourceBEnabled = false };
    private readonly SpatialPad _padA = new() { Title = "SRC A (L)" };
    private readonly SpatialPad _padB = new() { Title = "SRC B (R)" };
    private float _dAzA = 30f, _dElA, _dDistA = 1f, _dAzB = -30f, _dElB, _dDistB = 1f;
    private bool _dEngA, _dEngB;
    private TableLayoutPanel? _root, _centre;
    private Control? _evGroup, _fieldBox;
    private bool _taskCourt;
    private readonly Dictionary<Control, PopOutState> _popouts = new();
    private readonly ComboBox _taskPreset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly CheckBox _lockCheck = new() { Text = "LOCK", AutoSize = true };
    private readonly Button _helpButton = new() { Text = "HELP", AutoSize = true };
    private HelpForm? _helpForm;

    private static readonly (string Key, string Title)[] ChainDefs =
    {
        ("declip", "De-clip"), ("declick", "De-click"),
        ("decrackle", "De-crackle"), ("dethump", "De-thump"),
        ("spectralrepair", "Spectral repair"), ("tonenotch", "Tone notch"),
        ("dehum", "De-hum"), ("dehiss", "De-hiss"), ("dereverb", "De-reverb"),
        ("voiceiso", "Voice isolation"), ("neuralden", "Neural denoise"),
        ("comb", "Comb filter"), ("whisper", "Whisper boost"),
        ("bwext", "Bandwidth ext"), ("eqmatch", "EQ match"),
        ("loudness", "Loudness -23 LUFS"), ("ambi", "Ambisonics"),
        ("spksep", "Speaker separation"),
    };

    private static readonly HashSet<string> DefaultChain = new(StringComparer.OrdinalIgnoreCase)
        { "declip", "declick", "dehum", "loudness" };

    public Form1()
    {
        Text = "ClarityForge — Audio Forensic Workstation";
        // never open wider than the work area — on a 1366px display a
        // fixed 1560 window pushes the right-hand controls off-screen
        Width = Math.Min(1560, SystemInformation.WorkingArea.Width - 16);
        Height = Math.Min(900, SystemInformation.WorkingArea.Height - 16);
        // floor so the fixed top-bar columns + transport always fit — the
        // bar can't shrink below ~1240px of controls, so don't let the
        // window get narrower than that (still clamped to the work area)
        MinimumSize = new Size(
            Math.Min(1280, SystemInformation.WorkingArea.Width - 16),
            Math.Min(700, SystemInformation.WorkingArea.Height - 16));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 25, 30);
        ForeColor = Color.Gainsboro;
        AppIcon.Apply(this);

        BuildLayout();
        ApplyDarkTheme();
        LoadChainDefaults();
        WireEvents();

        _transportTimer.Tick += (_, _) => UpdateTransport();
        _transportTimer.Start();
    }

    // ================= layout =================
    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6) };
        _root = root;
        // explicit 100% column — without it the single column defaults to
        // AutoSize and grows to the widest child's preferred width (the node
        // graph's scrollable content ~1645px), pushing every row off-screen right
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));   // top bar (2 rows)
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));   // evidence strip (wraps to 2 rows)
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // centre row
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));  // node graph
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));   // status

        root.Controls.Add(BuildTopBar(), 0, 0);
        root.Controls.Add(BuildEvidenceStrip(), 0, 1);

        // centre: left evidence info is inside strip row? spec wants left dock —
        // put evidence panel as left column of centre row instead.
        var centre = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        _centre = centre;
        centre.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        centre.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        centre.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));    // timeline lanes (grows with lane count)
        centre.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // canvas
        var evGroup = new TitledGroupBox { Text = "Evidence Vault", Dock = DockStyle.Fill };
        _evGroup = evGroup;
        evGroup.Controls.Add(_evidenceInfo);
        evGroup.Controls.Add(_loadButton);
        var fieldBox = new TitledGroupBox { Text = "Monitor Field", Dock = DockStyle.Bottom, Height = 240 };
        _fieldBox = fieldBox;
        var pads = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Padding = new Padding(4, 2, 4, 2) };
        _fieldPad.Dock = DockStyle.None;
        pads.Controls.Add(_fieldPad);
        pads.Controls.Add(_padA);
        pads.Controls.Add(_padB);
        fieldBox.Controls.Add(pads);
        evGroup.Controls.Add(fieldBox);
        centre.Controls.Add(evGroup, 0, 0);
        centre.SetRowSpan(evGroup, 2);
        var lanesBox = new TitledGroupBox { Text = "Timeline", Dock = DockStyle.Fill };
        _lanes.Dock = DockStyle.Fill;
        lanesBox.Controls.Add(_lanes);
        centre.Controls.Add(lanesBox, 1, 0);

        // lane commands live on the "Timeline" caption band, right of the
        // title text — the lanes control itself is chrome-free
        var laneStrip = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = lanesBox.BackColor,
            Margin = Padding.Empty, Padding = Padding.Empty,
            Location = new Point(92, 3),
        };
        Button LBtn(string t) => new()
        {
            Text = t, AutoSize = true, FlatStyle = FlatStyle.Flat,
            ForeColor = Color.Gainsboro, BackColor = Color.FromArgb(38, 42, 52),
            Margin = new Padding(2, 0, 2, 0), Font = new Font("Segoe UI", 8f),
        };
        var laneInfo = new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(140, 150, 165),
            Font = new Font("Segoe UI", 8f), Margin = new Padding(10, 4, 0, 0),
        };
        var bLoad = LBtn("+ Ref track"); bLoad.Click += (_, _) => _lanes.RequestLoadRef();
        var bA = LBtn("Pin A"); bA.Click += (_, _) => _lanes.PinA();
        var bB = LBtn("Pin B"); bB.Click += (_, _) => _lanes.PinB();
        var bM = LBtn("Measure drift"); bM.Click += (_, _) => _lanes.RequestMeasure();
        var bC = LBtn("Compensate"); bC.Click += (_, _) => _lanes.RequestCompensate();
        var bR = LBtn("Remove"); bR.Click += (_, _) => _lanes.RequestRemove();
        var bX = LBtn("Clear pins"); bX.Click += (_, _) => _lanes.RequestClearPins();
        var bE = LBtn("Extract"); bE.Click += (_, _) => _lanes.RequestExtract();
        var bH = LBtn("Enhance"); bH.Click += (_, _) => _lanes.RequestEnhance();
        laneStrip.Controls.AddRange(new Control[]
            { bLoad, bA, bB, bM, bC, bR, bX, bE, bH, laneInfo });
        lanesBox.Controls.Add(laneStrip);
        laneStrip.BringToFront();
        _lanes.StatusSink = s => laneInfo.Text = s;
        var canvasBox = new TitledGroupBox { Text = "Spectral Canvas", Dock = DockStyle.Fill };
        _canvas.Dock = DockStyle.Fill;
        canvasBox.Controls.Add(_canvas);
        centre.Controls.Add(canvasBox, 1, 1);
        AddPopOutButton(canvasBox, "⧉ CANVAS");
        root.Controls.Add(centre, 0, 2);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));  // inspector hidden until toggled
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var chainBox = new TitledGroupBox { Text = "Processor Chain", Dock = DockStyle.Fill };
        _nodes.Dock = DockStyle.Fill;
        chainBox.Controls.Add(_nodes);
        bottom.Controls.Add(chainBox, 0, 0);
        _inspector.Dock = DockStyle.Fill;
        _inspector.Visible = false;   // hidden until INSPECT / a report is requested
        bottom.Controls.Add(_inspector, 1, 0);
        _bottomPanel = bottom;
        root.Controls.Add(bottom, 0, 3);

        _status.Dock = DockStyle.Fill;
        _status.ForeColor = Color.FromArgb(160, 170, 185);
        root.Controls.Add(_status, 0, 4);

        KeyPreview = true;

        var blindHead = new Label
        {
            Text = "BLIND LOG — type only what you hear. Case data is sealed until UNBLIND.",
            Dock = DockStyle.Top, Height = 30, ForeColor = Color.FromArgb(255, 200, 120),
            Font = new Font("Segoe UI", 9f, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
        };
        _blindPanel.Controls.Add(_blindNotes);
        _blindPanel.Controls.Add(blindHead);

        Controls.Add(root);
        Controls.Add(_progress);
    }

    private Control BuildTopBar()
    {
        // two rows: main controls on top, options row below spanning full
        // width — the old single row needed ~2000px and pushed buttons off-screen
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 8, RowCount = 2, Padding = new Padding(0, 0, 14, 0) };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 335));  // badge + Case ID + Examiner
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));  // track name — takes what's left
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));    // Case/Examiner moved next to badge
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));  // MASTER toggle
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 355));  // transport — Play/Stop/Δ/position only; dose readout lives on the strip
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290));  // RUN / Batch / A-B
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));   // opts moved to row 2

        var badge = new Label { Text = "■", ForeColor = Color.FromArgb(80, 200, 120), AutoSize = true, Font = new Font("Segoe UI", 12f) };
        badge.Text = "●";
        // badge + Case ID share the left column.
        // POSITION: column 0 of the top bar (Absolute 345px), vertically
        // centred via the row panels' padding.
        // HEIGHT: default TextBox height (~23px); WIDTH forced to 95px.
        // To move/resize: change idPanel.Padding (vertical), _caseId.Width,
        // or the column-0 ColumnStyle width above.
        var idPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Padding = new Padding(4, 6, 4, 0),
        };
        idPanel.Controls.Add(badge);
        idPanel.Controls.Add(new Label
        {
            Text = "Case", AutoSize = true, ForeColor = Color.Gray,
            Font = new Font("Segoe UI", 7.5f), Padding = new Padding(6, 5, 2, 0),
        });
        _caseId.Width = 95;
        idPanel.Controls.Add(_caseId);
        idPanel.Controls.Add(new Label
        {
            Text = "Examiner", AutoSize = true, ForeColor = Color.Gray,
            Font = new Font("Segoe UI", 7.5f), Padding = new Padding(8, 5, 2, 0),
        });
        _examiner.Width = 95;
        idPanel.Controls.Add(_examiner);
        bar.Controls.Add(idPanel, 0, 0);

        var namePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(4, 3, 4, 0),
        };
        namePanel.Controls.Add(_exhibitName);
        namePanel.Controls.Add(_hashBadge);
        bar.Controls.Add(namePanel, 1, 0);

        // Examiner lives in the badge column too — no separate column

        var togglePanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(4, 8, 4, 0) };
        _masterToggle.Text = "MASTER (read-only)";
        togglePanel.Controls.Add(_masterToggle);
        bar.Controls.Add(togglePanel, 4, 0);

        var transport = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(4, 6, 4, 0) };
        transport.Controls.Add(_playButton);
        transport.Controls.Add(_stopButton);
        transport.Controls.Add(_deltaButton);
        transport.Controls.Add(_positionLabel);
        bar.Controls.Add(transport, 5, 0);

        var runPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(4, 6, 4, 0) };
        _runButton.Click += RunClicked;
        _batchButton.Click += BatchClicked;
        _abButton.Click += AbClicked;
        runPanel.Controls.Add(_runButton);
        runPanel.Controls.Add(_batchButton);
        runPanel.Controls.Add(_abButton);
        bar.Controls.Add(runPanel, 6, 0);

        var opts = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Padding = new Padding(4, 3, 4, 0) };
        _stretchCheck.Text = "WSOLA";
        opts.Controls.Add(_stretchCheck);
        opts.Controls.Add(_stretchRate);
        opts.Controls.Add(new Label { Text = "×", AutoSize = true, Padding = new Padding(0, 4, 0, 0) });
        opts.Controls.Add(new Label { Text = "EQ ref", AutoSize = true, Padding = new Padding(4, 4, 0, 0) });
        opts.Controls.Add(_eqRefPath);
        opts.Controls.Add(_eqRefBrowse);
        var auditPin = new Button { Text = "Audit log", AutoSize = true };
        auditPin.Click += (_, _) => SelectInspectorTab("Audit");
        _tip.SetToolTip(auditPin, "Open the hash-chained audit ledger in the inspector");
        opts.Controls.Add(auditPin);
        var ierButton = new Button { Text = "IER score", AutoSize = true };
        ierButton.Click += (_, _) => CompareBlindLogs(true);
        _tip.SetToolTip(ierButton, "Score blind-log entries against the case answer key (IER)");
        opts.Controls.Add(ierButton);
        _blindButton.Click += (_, _) => ToggleBlind();
        opts.Controls.Add(_blindButton);
        _topOptions = opts;
        bar.Controls.Add(opts, 0, 1);
        bar.SetColumnSpan(opts, 8);
        return bar;
    }

    private Control BuildEvidenceStrip()
    {
        // thin strip under top bar: working-copy status + quick stats
        var strip = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        strip.Controls.Add(new Label
        {
            Name = "workingStatus", Text = "No working copy — pristine evidence",
            AutoSize = true, ForeColor = Color.FromArgb(140, 150, 165), Padding = new Padding(4, 6, 0, 0),
        });
        _subButton.Click += SubClicked;
        strip.Controls.Add(_subButton);
        _transcribeButton.Click += TranscribeClicked;
        strip.Controls.Add(_transcribeButton);
        _reportButton.Click += (_, _) => SelectInspectorTab("Report");
        strip.Controls.Add(_reportButton);
        _inspectButton.Click += (_, _) => ToggleInspector();
        strip.Controls.Add(_inspectButton);
        // dose meter lives here, not in the transport row — the readout text
        // is ~225px when metering and would overflow the transport column
        strip.Controls.Add(_doseBar);
        strip.Controls.Add(_doseLabel);
        _fieldPad.FieldChanged += (b, w) =>
        {
            _fieldNode.Balance = b;
            _fieldNode.Width = w;
            _status.Text = $"Field: balance {b:+0.00;-0.00}  width {w:0.00}×";
        };
        _fieldPad.FieldReset += () => _status.Text = "Field reset — centre";
        _padA.SpatialChanged += (az, el, dist, engaged) =>
        {
            _dAzA = az; _dElA = el; _dDistA = dist; _dEngA = engaged;
            ApplyBinauralParams();
        };
        _padB.SpatialChanged += (az, el, dist, engaged) =>
        {
            _dAzB = az; _dElB = el; _dDistB = dist; _dEngB = engaged;
            ApplyBinauralParams();
        };
        _taskPreset.Items.AddRange(new object[]
        {
            "Task: Default layout",
            "01 Authentication",
            "02 Speech Clarification",
            "03 Acoustic Ballistics",
            "04 Court Presentation",
        });
        _taskPreset.SelectedIndex = 0;
        _taskPreset.SelectedIndexChanged += (_, _) => ApplyTaskPreset(_taskPreset.SelectedIndex);
        _hpProfile.Items.AddRange(new object[]
        {
            "HP: Reference (100)",
            "HP: Sensitive IEM (106)",
            "HP: Planar (96)",
            "HP: Unknown (104)",
        });
        _hpProfile.SelectedIndex = 0;
        _hpProfile.SelectedIndexChanged += (_, _) =>
        {
            var s = _hpProfile.SelectedItem?.ToString() ?? "";
            int open = s.IndexOf('(');
            if (open > 0 && int.TryParse(s[(open + 1)..].TrimEnd(')'), out int off))
                _hpOffset = off;
            UpdateDoseUi();
        };
        strip.Controls.Add(new Label { Text = "Task", AutoSize = true, ForeColor = Color.Gray, Padding = new Padding(10, 6, 0, 0) });
        strip.Controls.Add(_taskPreset);
        strip.Controls.Add(_hpProfile);
        _lockCheck.CheckedChanged += (_, _) =>
        {
            bool locked = _lockCheck.Checked;
            _nodes.Enabled = !locked;
            _inspector.Enabled = !locked;
            _status.Text = locked
                ? "Forensic lock — chain & inspector controls disabled"
                : "Controls unlocked";
            _inspector.AppendAudit($"controls {(locked ? "locked" : "unlocked")}");
        };
        strip.Controls.Add(_lockCheck);
        _helpButton.Click += (_, _) =>
        {
            if (_helpForm is { IsDisposed: false }) { _helpForm.Activate(); return; }
            _helpForm = new HelpForm();
            _helpForm.Show(this);
        };
        strip.Controls.Add(_helpButton);
        strip.Controls.Add(new Label
        {
            Text = "shuttle: J/L (Shift=¼×/4×, Ctrl=0.05×/8× varispeed), K pause",
            AutoSize = true, ForeColor = Color.FromArgb(110, 120, 135), Padding = new Padding(10, 6, 0, 0),
        });
        return strip;
    }

    private static void AddLabeled(TableLayoutPanel parent, string label, Control ctl, int col)
    {
        // single-line label + control, vertically centred in the row
        var p = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, Padding = new Padding(0, 7, 4, 0),
        };
        p.Controls.Add(new Label
        {
            Text = label, AutoSize = true, ForeColor = Color.Gray,
            Font = new Font("Segoe UI", 7.5f), Padding = new Padding(0, 5, 0, 0),
        });
        ctl.Dock = DockStyle.None;
        p.Controls.Add(ctl);
        parent.Controls.Add(p, col, 0);
    }

    private void ApplyDarkTheme()
    {
        BackColor = Color.FromArgb(24, 25, 30);
        foreach (var tb in new[] { _caseId, _examiner })
        {
            tb.BackColor = Color.FromArgb(30, 32, 40);
            tb.ForeColor = Color.Gainsboro;
            tb.BorderStyle = BorderStyle.FixedSingle;
        }
        _stretchRate.BackColor = Color.FromArgb(30, 32, 40);
        _stretchRate.ForeColor = Color.Gainsboro;
        _eqRefPath.BackColor = Color.FromArgb(30, 32, 40);
        _eqRefPath.ForeColor = Color.Gainsboro;
        _eqRefPath.BorderStyle = BorderStyle.FixedSingle;
        _masterToggle.ForeColor = Color.FromArgb(255, 200, 120);
        _deltaButton.FlatAppearance.BorderColor = Color.FromArgb(90, 140, 200);
        _abButton.FlatAppearance.BorderColor = Color.FromArgb(90, 140, 200);
        _runButton.FlatAppearance.BorderSize = 0;
        _status.BackColor = Color.FromArgb(18, 19, 24);
    }

    // ================= wiring =================
    private void WireTips()
    {
        _tip.SetToolTip(_loadButton, "Load an exhibit for analysis — original is never modified");
        _tip.SetToolTip(_playButton, "Play / pause the working copy");
        _tip.SetToolTip(_stopButton, "Stop playback and clear residual monitor");
        _tip.SetToolTip(_deltaButton, "Solo the residual bus — hear only what the chain removed");
        _tip.SetToolTip(_runButton, "Run the restoration chain on the working copy");
        _tip.SetToolTip(_batchButton, "Run the chain over a folder of files");
        _tip.SetToolTip(_abButton, "A/B between source and processed output");
        _tip.SetToolTip(_blindButton, "Blind mode — seal case data, log only what you hear");
        _tip.SetToolTip(_masterToggle, "MASTER = read-only evidence · WORKING = editable copy");
        _tip.SetToolTip(_subButton, "Subharmonic generator — synthesize an octave below");
        _tip.SetToolTip(_transcribeButton, "Offline speech-to-text with word timestamps + speaker ID");
        _tip.SetToolTip(_reportButton, "Show the forensic report in the inspector");
        _tip.SetToolTip(_inspectButton, "Show / hide the inspector panel (audit, params, transcript, presets)");
        _tip.SetToolTip(_lockCheck, "Forensic lock — disable chain & inspector edits");
        _tip.SetToolTip(_helpButton, "User manual — chapters, full-text search, about");
        _tip.SetToolTip(_taskPreset, "Task presets — rearrange panels for common workflows");
        _tip.SetToolTip(_hpProfile, "Headphone compensation profile — adjusts calibration offset");
        _tip.SetToolTip(_stretchCheck, "WSOLA time-stretch — preserve pitch while changing duration");
        _tip.SetToolTip(_stretchRate, "Stretch rate multiplier (e.g. 0.8 = 20% shorter)");
        _tip.SetToolTip(_eqRefPath, "Reference recording for EQ matching — chain will match its tonal balance");
        _tip.SetToolTip(_eqRefBrowse, "Browse for the EQ reference file");
        _tip.SetToolTip(_doseBar, "Playback dose — how much processing is audible in monitor");
        _tip.SetToolTip(_positionLabel, "Playback position — drag on the timeline to seek");
    }

    private void WireEvents()
    {
        WireTips();
        _loadButton.Click += LoadClicked;
        _eqRefBrowse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select EQ reference recording",
                Filter = "Audio files|*.wav;*.flac;*.mp3;*.ogg;*.m4a;*.aac;*.wma;*.opus|All files|*.*",
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                _eqRefPath.Text = dlg.FileName;
        };
        _playButton.Click += PlayClicked;
        _stopButton.Click += (_, _) =>
        {
            _player?.Stop(); _monitorOverride = null;
            _playButton.Text = "Play";
            _subDivision = 1; _subButton.Text = "Sub ÷1";
        };
        _deltaButton.Click += DeltaClicked;
        _masterToggle.CheckedChanged += (_, _) =>
        {
            _masterMode = _masterToggle.Checked;
            _status.Text = _masterMode
                ? "MASTER mode — read-only monitoring of pristine evidence"
                : "WORKING mode — edits enabled";
            // only swap the monitor source if something is actually playing —
            // toggling MASTER must never START playback on its own
            if (_exhibit != null && _player is { IsPlaying: true })
                PlayMonitor(_player.Position.TotalSeconds);
        };
        _canvas.SeekRequested += sec => _player?.TrySeek(TimeSpan.FromSeconds(sec));
        _inspector.Transcript.SeekRequested += sec =>
            _player?.TrySeek(TimeSpan.FromSeconds(sec));
        _inspector.Transcript.MarkerRequested += (sec, label) =>
            _canvas.AddMarker(sec, $"\"{label}\"", Color.FromArgb(120, 200, 255));
        _inspector.Voice.ParamChanged += SetParamOverride;
        _inspector.Voice.SyncFromParams(_inspector.Params.Text);
        _canvas.ActionRequested += OnCanvasAction;
        _canvas.EnfMatchRequested += EnfMatchClicked;
        _canvas.ViewChanged += () =>
            _lanes.SetView(_canvas.ViewStart, _canvas.ViewStart + _canvas.ViewDuration);
        WireLanes();
        _canvas.SelectionChanged += info =>
            _inspector.AppendAudit($"selection {info.StartSec:F2}-{info.EndSec:F2}s " +
                $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz");
        _nodes.NodeToggled += (key, on) =>
        {
            if (on) _enabled.Add(key); else _enabled.Remove(key);
            _inspector.AppendAudit($"chain {(on ? "enable" : "bypass")} {key}");
        };
        _nodes.ChainReordered += () =>
        {
            _inspector.AppendAudit("chain reordered: " +
                string.Join(" → ", _nodes.Nodes.Select(n => n.Key)));
            _status.Text = "Chain order updated — applies to next RUN";
        };
        _inspector.PresetSave.Click += PresetSaveClicked;
        _inspector.PresetLoad.Click += PresetLoadClicked;
        _inspector.PresetDelete.Click += PresetDeleteClicked;
        _inspector.PresetRefresh.Click += (_, _) => RefreshPresetList();
        _inspector.CopilotSend.Click += CopilotSendClicked;
        _inspector.CopilotSummarise.Click += CopilotSummariseClicked;
        _inspector.CopilotSearch.Click += CopilotSearchClicked;
        _inspector.CopilotClear.Click += (_, _) => _inspector.CopilotOutput.Clear();
        RefreshPresetList();
    }

    // ================= presets =================
    private void RefreshPresetList()
    {
        _inspector.PresetList.Items.Clear();
        foreach (var n in PresetStore.List()) _inspector.PresetList.Items.Add(n);
    }

    private ChainPreset CapturePreset(string name) => new()
    {
        Name = name,
        Enabled = _nodes.Nodes.Where(n => n.Enabled).Select(n => n.Key).ToArray(),
        Params = _inspector.Params.Text,
        StretchEnabled = _stretchCheck.Checked,
        StretchRate = _stretchRate.Text,
        EqRefPath = _eqRefPath.Text,
        ChainOrder = _nodes.Nodes.Select(n => n.Key).ToArray(),
    };

    private void PresetSaveClicked(object? s, EventArgs e)
    {
        string? name = Microsoft.VisualBasic.Interaction.InputBox(
            "Preset name:", "Save chain preset", "");
        if (string.IsNullOrWhiteSpace(name)) return;
        PresetStore.Save(CapturePreset(name.Trim()));
        RefreshPresetList();
        _inspector.PresetList.SelectedItem = name.Trim();
        _inspector.AppendAudit($"preset saved: {name.Trim()}");
    }

    private void PresetLoadClicked(object? s, EventArgs e)
    {
        if (_inspector.PresetList.SelectedItem is not string name) return;
        var p = PresetStore.Load(name);
        if (p is null) { _status.Text = $"Preset '{name}' unreadable"; return; }

        var known = ChainDefs.Select(c => c.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var order = p.ChainOrder.Where(known.Contains).ToList();
        foreach (var k in _nodes.Nodes.Select(n => n.Key))
            if (!order.Contains(k)) order.Add(k);

        var enabled = new HashSet<string>(p.Enabled, StringComparer.OrdinalIgnoreCase);
        _enabled.Clear();
        foreach (var en in enabled) _enabled.Add(en);
        string TitleOf(string k) =>
            ChainDefs.FirstOrDefault(c => c.Key == k).Title ?? k;
        _nodes.SetChain(order.Select(k => (k, TitleOf(k), enabled.Contains(k))));

        _stretchCheck.Checked = p.StretchEnabled;
        _stretchRate.Text = string.IsNullOrWhiteSpace(p.StretchRate) ? "0.8" : p.StretchRate;
        _eqRefPath.Text = p.EqRefPath;
        _inspector.Params.Text = p.Params;
        _inspector.AppendAudit($"preset loaded: {p.Name}");
        _status.Text = $"Preset '{p.Name}' applied";
    }

    private void PresetDeleteClicked(object? s, EventArgs e)
    {
        if (_inspector.PresetList.SelectedItem is not string name) return;
        if (MessageBox.Show(this, $"Delete preset '{name}'?", "Presets",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        PresetStore.Delete(name);
        RefreshPresetList();
        _inspector.AppendAudit($"preset deleted: {name}");
    }

    // ================= blind mode =================
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Shift | Keys.B))
        {
            ToggleBlind();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void ToggleBlind()
    {
        if (_blindMode) ExitBlind(); else EnterBlind();
    }

    private void EnterBlind()
    {
        _blindMode = true;
        _blindAfterStream = Random.Shared.Next(2) == 0 ? 'X' : 'Y';

        // seal case metadata
        _savedCaseId = _caseId.Text; _savedExaminer = _examiner.Text;
        _savedExhibitName = _exhibitName.Text; _savedHashBadge = _hashBadge.Text;
        _savedEvidenceInfo = _evidenceInfo.Text;
        _caseId.Text = "———"; _caseId.ReadOnly = true;
        _examiner.Text = "———"; _examiner.ReadOnly = true;
        _exhibitName.Text = "EXHIBIT ■";
        _hashBadge.Text = "SHA-256 ▮▮▮▮…";
        _evidenceInfo.Text = "BLIND MODE — evidence details sealed until curtain lifts";

        // swap inspector for the blind log
        if (_bottomPanel is not null)
        {
            _bottomPanel.Controls.Remove(_inspector);
            _inspector.Visible = false;
            _blindNotes.Clear();
            _bottomPanel.Controls.Add(_blindPanel, 1, 0);
            _blindPanel.Visible = true;
            _blindPanel.BringToFront();
        }

        _blindButton.Text = "UNBLIND";
        UpdateAbLabel();
        _status.Text = "BLIND MODE — curtain down (Ctrl+Shift+B to lift)";
        _inspector.AppendAudit($"blind session opened — stream map randomised " +
            $"(after = STREAM {_blindAfterStream})");
        _blindNotes.Focus();
    }

    private void ExitBlind()
    {
        _blindMode = false;
        char after = _blindAfterStream;
        char before = after == 'X' ? 'Y' : 'X';

        // restore case metadata
        if (_savedCaseId is not null) { _caseId.Text = _savedCaseId; _caseId.ReadOnly = false; }
        if (_savedExaminer is not null) { _examiner.Text = _savedExaminer; _examiner.ReadOnly = false; }
        if (_savedExhibitName is not null) _exhibitName.Text = _savedExhibitName;
        if (_savedHashBadge is not null) _hashBadge.Text = _savedHashBadge;
        if (_savedEvidenceInfo is not null) _evidenceInfo.Text = _savedEvidenceInfo;

        // restore inspector, retire blind panel
        if (_bottomPanel is not null)
        {
            _bottomPanel.Controls.Remove(_blindPanel);
            _blindPanel.Visible = false;
            _inspector.Visible = true;
            _bottomPanel.Controls.Add(_inspector, 1, 0);
            _inspector.BringToFront();
        }

        // persist the blind log next to the exhibit
        string notes = _blindNotes.Text.Trim();
        if (notes.Length > 0 && _exhibit is not null)
        {
            try
            {
                string dir = Path.Combine(Path.GetDirectoryName(_exhibit.SourcePath)!, ".clarityforge");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir,
                    $"blind-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                File.WriteAllText(f,
                    $"ClarityForge blind listening log\n" +
                    $"opened/closed {DateTime.Now:yyyy-MM-dd HH:mm:ss} local\n" +
                    $"stream map: STREAM {after} = after-chain, STREAM {before} = before/pristine\n\n" +
                    notes + Environment.NewLine);
                _inspector.AppendAudit($"blind log written: {f} ({notes.Length} chars)");
            }
            catch (Exception ex) { _inspector.AppendAudit($"blind log write failed: {ex.Message}"); }
        }

        _blindButton.Text = "BLIND";
        UpdateAbLabel();
        _inspector.AppendAudit($"blind session closed — stream map revealed: " +
            $"STREAM {after} = after-chain, STREAM {before} = before/pristine");
        _status.Text = "Curtain lifted — blind log sealed to audit trail";
        CompareBlindLogs(false);   // auto-score when a second examiner's log exists
    }

    // ================= inter-examiner reliability =================
    // Compares the two most recent blind logs for the loaded exhibit:
    // lexical overlap (Jaccard) of the terms each examiner wrote they
    // heard. Crude but objective and court-explicable.
    private void CompareBlindLogs(bool showDialog)
    {
        if (_exhibit is null) return;
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(_exhibit.SourcePath)!, ".clarityforge");
            if (!Directory.Exists(dir)) return;
            var files = Directory.GetFiles(dir, "blind-*.txt").OrderBy(f => f).ToArray();
            if (files.Length < 2)
            {
                if (showDialog)
                    _status.Text = "IER: need at least two blind logs for this exhibit";
                return;
            }
            var a = ExtractTerms(File.ReadAllText(files[^2]));
            var b = ExtractTerms(File.ReadAllText(files[^1]));
            if (a.Count == 0 || b.Count == 0)
            {
                if (showDialog) _status.Text = "IER: blind logs contain no comparable terms";
                return;
            }
            int shared = a.Intersect(b).Count();
            int union = a.Union(b).Count();
            double jaccard = union > 0 ? (double)shared / union : 0;
            string score = $"IER {jaccard * 100:F0}% ({shared} shared terms)";
            _inspector.AppendAudit($"inter-examiner reliability: {score} — " +
                $"{Path.GetFileName(files[^2])} vs {Path.GetFileName(files[^1])}");
            _status.Text = $"Inter-examiner reliability {score}";
            if (showDialog)
                MessageBox.Show(this,
                    $"Inter-examiner agreement (lexical overlap of blind logs):\n\n" +
                    $"  {score}\n\n" +
                    $"Log A: {Path.GetFileName(files[^2])} ({a.Count} terms)\n" +
                    $"Log B: {Path.GetFileName(files[^1])} ({b.Count} terms)\n\n" +
                    $"Shared terms: {string.Join(", ", a.Intersect(b).OrderBy(t => t).Take(20))}",
                    "Inter-Examiner Reliability", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { _inspector.AppendAudit($"IER comparison failed: {ex.Message}"); }
    }

    private static HashSet<string> ExtractTerms(string text)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, "[A-Za-z]{3,}"))
            terms.Add(m.Value.ToLowerInvariant());
        // drop boilerplate words common to every log header
        terms.ExceptWith(new[] { "clarityforge", "blind", "listening", "log", "opened", "closed", "local", "stream", "map", "after", "chain", "before", "pristine", "the", "and", "for", "with", "that", "this", "heard", "hear" });
        return terms;
    }

    private void LoadChainDefaults()
    {
        _enabled.Clear();
        foreach (var d in DefaultChain) _enabled.Add(d);
        _nodes.SetChain(ChainDefs.Select(c => (c.Key, c.Title, _enabled.Contains(c.Key))));
    }

    // ================= exhibit =================
    private async void LoadClicked(object? s, EventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Audio files|*.wav;*.flac;*.mp3;*.ogg;*.m4a;*.aac;*.wma;*.opus|All files|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        await LoadExhibitAsync(dlg.FileName);
    }

    /// <summary>Public entry for command-line / automation exhibit loading.</summary>
    public void LoadPath(string path) => _ = LoadExhibitAsync(path);

    private async Task LoadExhibitAsync(string path)
    {
        _status.Text = "Decoding exhibit…";
        _runButton.Enabled = false;
        try
        {
            _exhibit?.Dispose();
            _exhibit = await Exhibit.LoadAsync(path);
            _specBefore = null;
            _specAfter = null;
            _lastOutputPath = null;
            _lastResidualPath = null;
            _monitorOverride = null;
            _lastReport = null;
            _canvas.ClearMarkers();
            _canvas.SetAfterSpectrogram(null);
            UpdateAbLabel();

            // long filenames would overflow the name column — truncate the
            // display; the full name is always in the tooltip, evidence info
            // and audit log
            var fn = _exhibit.FileName;
            _exhibitName.Text = fn.Length > 56 ? fn[..53] + "…" : fn;
            _tip.SetToolTip(_exhibitName, fn);
            _hashBadge.Text = $"SHA-256 {_exhibit.Sha256[..12]}…  {(_exhibit.Sha256.Length == 64 ? "verified" : "")}";
            _evidenceInfo.Text =
                $"SOURCE      {_exhibit.SourcePath}\n" +
                $"FILE        {_exhibit.FileSizeBytes / 1048576.0:F1} MB\n" +
                $"FORMAT      {_exhibit.DecoderName}  {_exhibit.SampleRate} Hz  {_exhibit.Channels}ch  {_exhibit.DurationSeconds:F1}s\n" +
                $"SHA-256     {_exhibit.Sha256}\n" +
                $"LOADED      {_exhibit.LoadedUtc:yyyy-MM-dd HH:mm:ss} UTC\n" +
                $"CASE        {(_caseId.Text.Length > 0 ? _caseId.Text : "—")}   EXAMINER {_examiner.Text}\n" +
                $"WORKING     pristine (no edits)";
            if (_blindMode)
            {
                _exhibitName.Text = "EXHIBIT ■";
                _hashBadge.Text = "SHA-256 ▮▮▮▮…";
                _evidenceInfo.Text = "BLIND MODE — evidence details sealed until curtain lifts";
            }
            var strip = Controls.Find("workingStatus", true).OfType<Label>().FirstOrDefault();
            if (strip != null) strip.Text = "No working copy — pristine evidence";
            _inspector.SetFileInfo(_evidenceInfo.Text);
            _inspector.AppendAudit($"exhibit loaded: {Path.GetFileName(path)} sha256={_exhibit.Sha256[..16]}");

            // decode → spectrogram on a worker
            _status.Text = "Analysing spectrum…";
            var ex = _exhibit;
            _specBefore = await Task.Run(() => SpectrogramData.Compute(ex));
            _canvas.SetExhibit(ex, _specBefore);
            _canvas.ZoomFull();
            _canvas.SetEnfReport(null);
            _enfReport = null;
            _ = AnalyzeEnfAsync(ex);
            _ = AnalyzeSplicesAsync(ex);
            _inspector.Vowel.SetTrack(new List<FormantPoint>());
            _ = AnalyzeFormantsAsync(ex);

            PlayMonitor();
            _lanes.AddExhibitLane(_exhibit);
            _lanes.SetExhibitDuration(_exhibit.DurationSeconds);
            _status.Text = $"Loaded {_exhibit.FileName} — {_exhibit.DurationSeconds:F1}s {_exhibit.SampleRate}Hz {_exhibit.Channels}ch";
        }
        catch (Exception ex)
        {
            _status.Text = $"Load failed: {ex.Message}";
            _inspector.AppendAudit($"LOAD FAILED {ex.Message}");
        }
        finally { _runButton.Enabled = true; }
    }

    // ================= ENF (mains hum) =================
    private async Task AnalyzeEnfAsync(Exhibit ex)
    {
        try
        {
            // cap at ~10 minutes — ENF lock needs continuous hum, and the
            // per-sample heterodyne is O(n); longer files get the head analysed
            var report = await Task.Run(() =>
            {
                long maxFrames = ex.SampleRate * 600;
                int frames = (int)Math.Min(ex.TotalFrames, maxFrames);
                var span = ex.Samples.AsSpan(0, frames * ex.Channels);
                return EnfAnalyzer.Analyze(span, ex.Channels, ex.SampleRate);
            });
            if (!ReferenceEquals(ex, _exhibit)) return; // stale load
            _enfReport = report;
            _canvas.SetEnfReport(report);
            if (report.InsufficientSignal)
                _inspector.AppendAudit($"ENF: no usable hum lock (conf {report.Confidence:F2}, grid {report.GridHz} Hz)");
            else
            {
                _inspector.AppendAudit(
                    $"ENF: {report.GridHz} Hz grid · mean {report.MeanFrequencyHz:F3} Hz · " +
                    $"σ {report.FrequencyStdHz * 1000:F1} mHz · lock {report.LockConfidence:P0} · " +
                    $"conf {report.Confidence:F2} · {report.SpliceSuspects.Count} splice suspect(s)");
                _status.Text += $"  |  ENF {report.GridHz:F0} Hz lock conf {report.Confidence:F2}";
            }
        }
        catch (Exception ex2)
        {
            _inspector.AppendAudit($"ENF analysis failed: {ex2.Message}");
        }
    }

    // ================= splice / edit suspects =================
    /// <summary>Runs the spectral-discontinuity edit scan in the
    /// background and flags suspects on the canvas — the "look here"
    /// markers that tell the examiner where to examine closely.</summary>
    private async Task AnalyzeSplicesAsync(Exhibit ex)
    {
        try
        {
            // cap at ~10 minutes like ENF — the sliding-window FFT scan is
            // O(n); longer files get the head analysed
            var report = await Task.Run(() =>
            {
                long maxFrames = ex.SampleRate * 600;
                int frames = (int)Math.Min(ex.TotalFrames, maxFrames);
                return new SpliceDetector().Analyze(
                    ex.Samples.AsSpan(0, frames * ex.Channels), ex.Channels, ex.SampleRate);
            });
            if (!ReferenceEquals(ex, _exhibit)) return; // stale load

            // paint the strongest suspects; cap so the canvas stays readable
            var shown = report.Candidates.OrderByDescending(c => c.Score).Take(40)
                .OrderBy(c => c.FrameIndex).ToList();
            foreach (var c in shown)
                _canvas.AddMarker(c.TimeSeconds, $"✂{c.Score:F0}",
                    Color.FromArgb(255, 110, 90));

            _inspector.AppendAudit(
                $"splice scan: {report.Candidates.Count} edit suspect(s) in " +
                $"{report.WindowsAnalyzed} windows" +
                (report.Candidates.Count > shown.Count ? $" ({shown.Count} flagged)" : ""));
            if (report.Candidates.Count > 0)
                _status.Text += $"  |  {report.Candidates.Count} edit suspect(s) flagged";
        }
        catch (Exception ex2)
        {
            _inspector.AppendAudit($"splice scan failed: {ex2.Message}");
        }
    }

    // ================= formant / vowel track =================
    private async Task AnalyzeFormantsAsync(Exhibit ex)
    {
        try
        {
            var track = await FormantTracker.TrackAsync(ex);
            if (!ReferenceEquals(ex, _exhibit)) return;
            _inspector.Vowel.SetTrack(track);
            _inspector.AppendAudit($"formants: {track.Count} voiced frames tracked");
        }
        catch (Exception ex2)
        {
            _inspector.AppendAudit($"formant tracking failed: {ex2.Message}");
        }
    }

    private void EnfMatchClicked()
    {
        if (_enfReport == null || _enfReport.InsufficientSignal || _exhibit == null)
        {
            _status.Text = "No usable ENF lock — hum too weak or unstable in this exhibit";
            return;
        }
        var dlg = new OpenFileDialog
        {
            Title = "Select grid frequency reference CSV (unix_time,freq_hz)",
            Filter = "CSV files|*.csv;*.txt|All files|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var grid = GridReferenceCsv.Load(dlg.FileName);
            var fi = new FileInfo(_exhibit.SourcePath);
            var earliest = new DateTimeOffset(fi.CreationTimeUtc, TimeSpan.Zero).AddDays(-370);
            var latest = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero).AddDays(1);
            if (grid.TryMatch(_enfReport, earliest, latest, out var match) && match != null)
            {
                _inspector.AppendAudit(
                    $"ENF grid match: {match.UtcTime:yyyy-MM-dd HH:mm:ss} UTC " +
                    $"(corr {match.Correlation:F3}) vs {Path.GetFileName(dlg.FileName)}");
                _status.Text = $"ENF match → {match.UtcTime:yyyy-MM-dd HH:mm:ss} UTC (corr {match.Correlation:F2})";
            }
            else
            {
                _inspector.AppendAudit("ENF grid match: no significant correlation in window");
                _status.Text = "ENF grid match: no significant correlation found";
            }
        }
        catch (Exception ex)
        {
            _status.Text = $"ENF match failed: {ex.Message}";
        }
    }

    // ================= transport =================
    private string MonitorPath()
    {
        if (_monitorOverride != null && File.Exists(_monitorOverride)) return _monitorOverride;
        return _exhibit?.MonitorPath ?? "";
    }

    private RealtimePlayer EnsurePlayer()
    {
        if (_player is null)
        {
            _player = new RealtimePlayer();
            _player.OutputLevelDb += OnOutputLevel;
        }
        return _player;
    }

    private async void PlayMonitor(double startSec = 0)
    {
        var path = MonitorPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        ResetDose();
        try
        {
            var p = EnsurePlayer();
            await p.PlayAsync(path, MonitorNodes());
            if (startSec > 0.05) p.TrySeek(TimeSpan.FromSeconds(startSec));
            p.PlaybackCompleted += (_, _) => BeginInvoke(() => { _playButton.Text = "Play"; });
        }
        catch (Exception ex)
        {
            _status.Text = $"Playback failed: {ex.Message}";
            _playButton.Text = "Play";
        }
    }

    private void PlayClicked(object? s, EventArgs e)
    {
        if (_player is { IsPlaying: true })
        {
            if (_player.IsPaused) _player.Resume(); else _player.Pause();
            _playButton.Text = _player.IsPaused ? "Resume" : "Pause";
            return;
        }
        PlayMonitor();
        _playButton.Text = "Pause";
    }

    private async void DeltaClicked(object? s, EventArgs e)
    {
        // A/B delta: play the residual bus (what the chain removed)
        if (_lastResidualPath != null && File.Exists(_lastResidualPath))
        {
            _monitorOverride = _lastResidualPath;
            _status.Text = "Monitoring RESIDUAL (removed signal) — A/B delta";
            await PlayMonitorSafe();
            return;
        }
        _status.Text = "No residual bus — enable forensic outputs and run first";
    }

    private async Task PlayMonitorSafe()
    {
        var path = MonitorPath();
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var p = EnsurePlayer();
            await p.PlayAsync(path, MonitorNodes());
        }
        catch (Exception ex) { _status.Text = $"Playback failed: {ex.Message}"; }
    }

    // ================= monitor field =================
    private void ApplyBinauralParams()
    {
        _dualNode.SetSourceA(_dAzA, _dElA, _dDistA);
        _dualNode.SetSourceB(_dAzB, _dElB, _dDistB);
        _dualNode.SourceAEnabled = _dEngA;
        _dualNode.SourceBEnabled = _dEngB;
        _status.Text = _dEngA || _dEngB
            ? $"Binaural dual-source: A {(_dEngA ? $"az {_dAzA:+0;-0;0}°" : "off")} · " +
              $"B {(_dEngB ? $"az {_dAzB:+0;-0;0}°" : "off")} — L/R channels spatialised"
            : "Binaural off — stereo monitor";
    }

    private IAudioNode[] MonitorNodes()
    {
        int rate = _exhibit?.SampleRate ?? 48000;
        if (_dualNode.SampleRate != rate)
        {
            _dualNode = new DualBinauralNode(rate, 2);
            ApplyBinauralParams();
        }
        return new IAudioNode[] { _fieldNode, _dualNode };
    }

    // ================= tear-off docks =================
    private sealed class PopOutState
    {
        public required TableLayoutPanel Host;
        public required int Row, Col;
        public Form? Form;
        public float RowHeight = -1f;   // >=0 when the host row should collapse while popped
    }

    /// <summary>Adds a pop-out button to the top options row — keeps the
    /// corner buttons from covering canvas/node content.</summary>
    private void AddPopOutButton(Control panel, string label)
    {
        if (_topOptions is null) return;
        var btn = new Button
        {
            Text = label, AutoSize = true, FlatStyle = FlatStyle.Flat,
            ForeColor = Color.FromArgb(150, 160, 175),
            BackColor = Color.FromArgb(28, 30, 38), Cursor = Cursors.Hand,
            Margin = new Padding(3, 4, 3, 4), Font = new Font(Font.FontFamily, 8f),
        };
        btn.FlatAppearance.BorderSize = 0;
        _tip.SetToolTip(btn, $"Pop {label.TrimStart('⧉', ' ')} out into its own window");
        btn.Click += (_, _) => TogglePopOut(panel, label);
        _topOptions.Controls.Add(btn);
    }

    private void AddPopOut(Control host, Control? target, string label)
    {
        var panel = target ?? host;
        var btn = new Button
        {
            Text = label, AutoSize = true, FlatStyle = FlatStyle.Flat,
            ForeColor = Color.FromArgb(150, 160, 175),
            BackColor = Color.FromArgb(28, 30, 38), Cursor = Cursors.Hand,
            Margin = new Padding(2), Font = new Font(Font.FontFamily, 7.5f),
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        void Place()
        {
            if (host.ClientSize.Width > btn.Width + 8)
                btn.Location = new Point(host.ClientSize.Width - btn.Width - 6, 4);
        }
        host.Resize += (_, _) => Place();
        btn.Click += (_, _) => TogglePopOut(panel, label);
        host.Controls.Add(btn);
        btn.BringToFront();
        Place();
        if (IsHandleCreated) BeginInvoke(Place);   // ctor runs before handle exists
    }

    private void TogglePopOut(Control panel, string label)
    {
        if (_popouts.TryGetValue(panel, out var st) && st.Form is { } f)
        {
            f.Close();   // FormClosed docks it back
            return;
        }
        if (panel.Parent is not TableLayoutPanel host) return;

        var state = new PopOutState
        {
            Host = host,
            Row = host.GetRow(panel),
            Col = host.GetColumn(panel),
        };
        if (ReferenceEquals(panel, _bottomPanel) && _root is not null)
        {
            state.RowHeight = _root.RowStyles[3].Height;
            _root.RowStyles[3].Height = 0;   // collapse empty dock row
        }

        var form = new Form
        {
            Text = $"ClarityForge — {label.TrimStart('⧉', ' ')}",
            Width = 1100, Height = 700,
            BackColor = Color.FromArgb(18, 19, 24),
            ShowInTaskbar = true,
        };
        form.FormClosed += (_, _) => DockBack(panel, state);
        host.Controls.Remove(panel);
        panel.Dock = DockStyle.Fill;
        form.Controls.Add(panel);
        state.Form = form;
        _popouts[panel] = state;
        form.Show(this);
        _status.Text = $"{label} popped out — close its window to dock back";
    }

    private void DockBack(Control panel, PopOutState state)
    {
        state.Form?.Controls.Remove(panel);
        state.Host.Controls.Add(panel, state.Col, state.Row);
        panel.Dock = DockStyle.Fill;
        if (state.RowHeight >= 0f && _root is not null)
            _root.RowStyles[3].Height = state.RowHeight;
        _popouts.Remove(panel);
        _status.Text = $"{panel.GetType().Name} docked back";
    }

    // ================= task presets =================
    // Maps the spec's four task layouts onto the panels that exist today.
    // Components the spec names but we haven't built (hex view, phase
    // scope, anomaly heatmap, transcript, faders, video PiP) are noted in
    // the status line rather than faked.
    private void ApplyTaskPreset(int idx)
    {
        if (_root is null || _centre is null) return;
        bool court = idx == 4;

        // court mode: collapse bottom dock + monitor pads, widen canvas
        _taskCourt = court;
        _root.RowStyles[3].Height = court ? 0 : 180;
        _centre.RowStyles[0].Height = court ? 0 : Math.Min(_lanes.DesiredHeight, 260);   // timeline lanes
        if (_bottomPanel is not null) _bottomPanel.Visible = !court;
        if (_fieldBox != null) _fieldBox.Visible = !court;
        _centre.ColumnStyles[0].Width = court ? 40 : 250;   // slim evidence rail keeps LOAD reachable
        _evidenceInfo.Visible = !court;
        if (_evGroup != null) _evGroup.Text = court ? "Exhibit" : "Evidence Vault";

        switch (idx)
        {
            case 1: // Authentication — audit-first
                SelectInspectorTab("Audit");
                _status.Text = "AUTH preset — audit/report focus. Hex view, phase scope & heatmap not yet built.";
                break;
            case 2: // Speech clarification — vowel + monitor field
                SelectInspectorTab("Vowel");
                _status.Text = "CLARIFY preset — vowel space + monitor field in view. Faders not yet built.";
                break;
            case 3: // Ballistics — params + honest note
                SelectInspectorTab("Params");
                _status.Text = "BALLISTICS preset — ms/distance ruler not yet built; processor params shown.";
                break;
            case 4:
                _status.Text = "COURT preset — clean canvas + transport only. RAW/ENHANCED via A/B.";
                break;
            default:
                SelectInspectorTab("Audit");
                _status.Text = "Default layout restored";
                break;
        }
    }

    // ================= timeline lanes =================
    private void WireLanes()
    {
        _lanes.LoadRefRequested += LoadRefTrack;
        _lanes.MeasureRequested += MeasureDrift;
        _lanes.CompensateRequested += CompensateDrift;
        _lanes.RemoveRequested += () =>
        {
            _lanes.RemoveLane(_lanes.SelectedIndex);
            _inspector.AppendAudit("timeline lane removed");
        };
        _lanes.ClearPinsRequested += () =>
        {
            for (int i = 0; i < _lanes.Lanes.Count; i++) _lanes.ClearPins(i);
            _inspector.AppendAudit("timeline pins cleared");
        };
        _lanes.SeekRequested += sec => _player?.TrySeek(TimeSpan.FromSeconds(sec));
        _lanes.ExtractRegionRequested += ExtractPinRegion;
        _lanes.EnhanceRegionRequested += EnhancePinRegion;
        _lanes.Notify += s => _status.Text = s;
        _lanes.LanesChanged += () =>
        {
            if (_centre is not null)
                _centre.RowStyles[0].Height = _taskCourt ? 0 : Math.Min(_lanes.DesiredHeight, 260);
        };
    }

    private async void LoadRefTrack()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select reference recording for timeline",
            Filter = "Audio files|*.wav;*.flac;*.mp3;*.ogg;*.m4a;*.aac;*.wma;*.opus|All files|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _status.Text = "Loading reference track…";
        try
        {
            var ex = await Exhibit.LoadAsync(dlg.FileName);
            _lanes.AddTrackLane(ex, ex.FileName);
            _inspector.AppendAudit($"timeline ref track: {ex.FileName} ({ex.DurationSeconds:F1}s)");
            _status.Text = $"Ref '{ex.FileName}' on timeline — click lane, set Pin A/B on EXHIBIT + ref, Measure drift";
        }
        catch (Exception exx) { _status.Text = $"Ref track failed: {exx.Message}"; }
    }

    private void MeasureDrift()
    {
        var ex = _lanes.Lanes.Count > 0 ? _lanes.Lanes[0] : null;
        if (ex?.PinA is not { } ea || ex.PinB is not { } eb)
        {
            _lanes.NotifyStatus("set Pin A and Pin B on the EXHIBIT lane first");
            return;
        }
        bool any = false;
        for (int i = 1; i < _lanes.Lanes.Count; i++)
        {
            var l = _lanes.Lanes[i];
            if (l.PinA is not { } fa || l.PinB is not { } fb) { _lanes.SetDrift(i, null); continue; }
            try
            {
                double k = DriftCompensator.DriftRatio(ea, eb, fa, fb);
                double ppm = (k - 1) * 1e6;
                _lanes.SetDrift(i, ppm);
                any = true;
                _inspector.AppendAudit($"drift {l.Name}: {ppm:+0.0000;-0.0000} ppm (k={k:F7})");
            }
            catch { _lanes.SetDrift(i, null); }
        }
        _lanes.NotifyStatus(any
            ? "drift measured — select a lane and Compensate to retime it"
            : "no reference lane has both pins set");
    }

    private async void CompensateDrift()
    {
        var lane = _lanes.Selected;
        if (lane is null || lane.IsExhibit) { _lanes.NotifyStatus("select a reference lane"); return; }
        var ex = _lanes.Lanes.Count > 0 ? _lanes.Lanes[0] : null;
        if (ex?.PinA is not { } ea || ex.PinB is not { } eb ||
            lane.PinA is not { } fa || lane.PinB is not { } fb)
        {
            _lanes.NotifyStatus("need Pin A + Pin B on EXHIBIT and this lane");
            return;
        }
        double k;
        try { k = DriftCompensator.DriftRatio(ea, eb, fa, fb); }
        catch (Exception exx) { _lanes.NotifyStatus(exx.Message); return; }
        if (Math.Abs(k - 1) < 2e-6) { _lanes.NotifyStatus("drift negligible (<2 ppm)"); return; }
        var src = lane.Source;
        if (src is null) return;
        double step = 1.0 / k;   // varispeed step: display duration = file × k
        _status.Text = $"Compensating drift on {lane.Name}…";
        try
        {
            float[] comp = await Task.Run(() =>
                DriftCompensator.Varispeed(src.Samples, src.Channels, step));
            string dir = Path.Combine(Path.GetDirectoryName(src.SourcePath)!, ".clarityforge");
            Directory.CreateDirectory(dir);
            string outPath = Path.Combine(dir,
                $"{Path.GetFileNameWithoutExtension(src.SourcePath)}.driftcomp.wav");
            await DriftCompensator.WriteWavAsync(outPath, comp, src.SampleRate, src.Channels);
            double ppm = (k - 1) * 1e6;
            _lanes.ApplyCompensation(_lanes.SelectedIndex, comp, src.SampleRate, outPath, k, ppm);
            _inspector.AppendAudit($"drift compensation {lane.Name}: k={k:F7} ({ppm:+0.0000} ppm) -> {outPath}");
            _status.Text = $"Drift compensated ({ppm:+0.0000} ppm) — lane realigned";
        }
        catch (Exception exx) { _status.Text = $"Compensation failed: {exx.Message}"; }
    }

    /// <summary>Extracts the EXHIBIT-lane pin region to a standalone WAV
    /// with a provenance sidecar (parent hash, frame-accurate range,
    /// context), logs it, then loads the extract as the working exhibit —
    /// the original stays sealed on disk.</summary>
    private async void ExtractPinRegion(double startSec, double endSec)
    {
        if (_exhibit == null) return;
        _status.Text = "Extracting pinned region…";
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(_exhibit.SourcePath)!,
                ".clarityforge", "extracts");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string outPath = Path.Combine(dir,
                $"{Path.GetFileNameWithoutExtension(_exhibit.FileName)}_{startSec:F2}-{endSec:F2}s_{stamp}.wav");
            await _exhibit.ExportRegionAsync(outPath, startSec, endSec);

            // frame-accurate region bounds (same clamp as ExportRegionAsync)
            int sr = _exhibit.SampleRate, ch = _exhibit.Channels;
            long sFrame = Math.Clamp((long)(startSec * sr), 0, _exhibit.TotalFrames);
            long eFrame = Math.Clamp((long)(endSec * sr), sFrame, _exhibit.TotalFrames);

            string outHash = await Sha256FileAsync(outPath);
            var prov = new
            {
                kind = "clarityforge.region-extract",
                version = 1,
                extractedUtc = DateTime.UtcNow.ToString("o"),
                parent = new
                {
                    path = _exhibit.SourcePath,
                    fileName = _exhibit.FileName,
                    sha256 = _exhibit.Sha256,
                    sampleRate = sr,
                    channels = ch,
                    durationSeconds = _exhibit.DurationSeconds,
                    decoder = _exhibit.DecoderName,
                },
                region = new
                {
                    startSec, endSec,
                    startFrame = sFrame, endFrame = eFrame,
                    frames = eFrame - sFrame,
                },
                output = new { path = outPath, sha256 = outHash, format = "wav-pcm32" },
                context = new
                {
                    caseId = _caseId.Text,
                    examiner = _examiner.Text,
                },
            };
            await File.WriteAllTextAsync(outPath + ".provenance.json",
                JsonSerializer.Serialize(prov, new JsonSerializerOptions { WriteIndented = true }));

            _inspector.AppendAudit($"region extract {startSec:F2}-{endSec:F2}s " +
                $"frames {sFrame}-{eFrame} -> {outPath} sha256={outHash[..16]} " +
                $"(parent {_exhibit.Sha256[..16]})");
            _status.Text = $"Extract saved — loading {Path.GetFileName(outPath)} as exhibit…";
            await LoadExhibitAsync(outPath);
        }
        catch (Exception ex)
        {
            _status.Text = $"Extract failed: {ex.Message}";
            _inspector.AppendAudit($"region extract FAILED {ex.Message}");
        }
    }

    private static async Task<string> Sha256FileAsync(string path)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Runs the enabled chain processors on just the pinned
    /// region of the working buffer, splices the result back with
    /// edge crossfades, then flushes the working copy. The original
    /// file is untouched; every processor's outcome is audit-logged.</summary>
    private async void EnhancePinRegion(double startSec, double endSec)
    {
        if (_exhibit == null) return;
        var options = BuildOptions();
        var procs = RestorationPipeline.BuildProcessorList(options)
            .Where(p => p.Proc is not null).ToList();
        if (procs.Count == 0) { _status.Text = "No processors enabled in the chain"; return; }

        int sr = _exhibit.SampleRate, ch = _exhibit.Channels;
        int sFrame = Math.Clamp((int)(startSec * sr), 0, (int)_exhibit.TotalFrames);
        int eFrame = Math.Clamp((int)(endSec * sr), sFrame, (int)_exhibit.TotalFrames);
        int len = eFrame - sFrame;
        if (len < sr / 20)
        { _status.Text = "Region too short for enhancement (need ≥ 50 ms)"; return; }

        _status.Text = $"Enhancing pinned region {startSec:F2}-{endSec:F2}s " +
            $"({procs.Count} processors)…";
        try
        {
            var region = new float[len * ch];
            Array.Copy(_exhibit.Samples, sFrame * ch, region, 0, region.Length);

            var applied = new List<string>();
            var failed = new List<string>();
            var auditLines = new List<string>();
            await Task.Run(() =>
            {
                foreach (var (proc, _) in procs)
                {
                    var p = proc!;
                    try
                    {
                        var stats = p.Process(region, ch, sr, CancellationToken.None);
                        applied.Add(p.Id);
                        string sj = JsonSerializer.Serialize(stats);
                        auditLines.Add($"region enhance {p.Name} [{p.Id}]: " +
                            (sj.Length > 400 ? sj[..400] + "…" : sj));
                    }
                    catch (Exception ex)
                    {
                        failed.Add(p.Name);
                        auditLines.Add($"region enhance {p.Name} FAILED: {ex.Message}");
                    }
                }
            });

            _exhibit.CommitRegion(sFrame, eFrame, region);
            await FlushWorkingCopy();
            _ = RefreshSpectrogramAsync();
            foreach (var line in auditLines) _inspector.AppendAudit(line);
            _inspector.AppendAudit($"region enhance {startSec:F2}-{endSec:F2}s " +
                $"frames {sFrame}-{eFrame}: [{string.Join(", ", applied)}]" +
                (failed.Count > 0 ? $" failed: {string.Join(", ", failed)}" : ""));
            _status.Text = $"Region enhanced — {applied.Count} processors applied" +
                (failed.Count > 0 ? $", {failed.Count} failed" : "");
        }
        catch (Exception ex)
        {
            _status.Text = $"Region enhance failed: {ex.Message}";
            _inspector.AppendAudit($"region enhance FAILED {ex.Message}");
        }
    }

    // ================= dosimeter =================
    private void OnOutputLevel(float db)
    {
        long now = Environment.TickCount64;
        lock (_doseGate)
        {
            _doseEnergy += Math.Pow(10.0, db / 10.0);
            _doseCount++;
            if (db > _dosePeak) _dosePeak = db;

            // NIOSH-style dose: % of allowable exposure, 3 dB exchange,
            // 100% = 8 h at 85 dB SPL (estimated via headphone profile).
            if (_lastLevelTick != 0)
            {
                double dt = (now - _lastLevelTick) / 1000.0;
                double spl = db + _hpOffset;
                _dosePct += dt * Math.Pow(2.0, (spl - 85.0) / 3.0) / 28800.0;
            }
            _lastLevelTick = now;
        }
        if (now - _doseUiTick < 200) return;
        _doseUiTick = now;
        try { BeginInvoke(UpdateDoseUi); } catch { }
    }

    private void ResetDose()
    {
        lock (_doseGate)
        {
            _doseEnergy = 0; _doseCount = 0; _dosePeak = -120;
            _dosePct = 0; _lastLevelTick = 0; _fatigueWarned = false;
        }
        UpdateDoseUi();
    }

    private void UpdateDoseUi()
    {
        double laeq, peak, pct;
        lock (_doseGate)
        {
            laeq = _doseCount > 0 ? 10.0 * Math.Log10(_doseEnergy / _doseCount) : -120.0;
            peak = _dosePeak;
            pct = _dosePct;
        }
        double spl = laeq + _hpOffset;
        double pkSpl = peak + _hpOffset;
        _doseLabel.Text = $"~{spl:F0} dB SPL · LAeq {laeq:F1} · pk {pkSpl:F0} · dose {pct:F0}%";
        _doseLabel.ForeColor = pct >= 100 ? Color.FromArgb(255, 110, 90)
                            : pct >= 50 ? Color.FromArgb(255, 200, 90)
                            : Color.FromArgb(150, 160, 175);
        if (pct >= 100 && _doseCount > 0 && !_fatigueWarned)
        {
            _fatigueWarned = true;
            _status.Text = "FATIGUE RISK — estimated NIOSH dose ≥100%. Take a break before trusting what you hear.";
        }
        int lvl = (int)Math.Clamp((spl - 40.0) / 80.0 * 100.0, 0, 100);
        if (_doseBar.Value != lvl) _doseBar.Value = lvl;
    }

    // ================= shuttle / translator =================
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_player is { IsPlaying: true, IsPaused: false })
        {
            // spec range 0.05x–4x: pitch-preserved inside the WSOLA window
            // (0.25–4x); beyond it falls back to varispeed so ultra-slow
            // scrub behaves like a slowing tape reel (pitch bends).
            float? rate = e.KeyCode switch
            {
                Keys.L => e.Control ? 8f : e.Shift ? 4f : 2f,
                Keys.J => e.Control ? 0.05f : e.Shift ? 0.25f : 0.5f,
                _ => null,
            };
            if (rate is { } r)
            {
                bool preserve = r is >= 0.25f and <= 4f;
                _player.PlaybackRate = r;
                _player.PitchPreserve = preserve;
                _shuttleActive = true;
                _status.Text = $"Shuttle {(r < 1 ? "slow" : "fast")} {r}× {(preserve ? "pitch-preserved" : "varispeed — pitch bends")}";
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.K)
            {
                _player.Pause();
                _playButton.Text = "Resume";
                e.Handled = true;
            }
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_shuttleActive && e.KeyCode is Keys.L or Keys.J)
        {
            _shuttleActive = false;
            if (_player is { IsPlaying: true }) _player.PlaybackRate = 1f;
            _status.Text = "Shuttle released — 1×";
            e.Handled = true;
        }
        base.OnKeyUp(e);
    }

    private async void SubClicked(object? s, EventArgs e)
    {
        if (_exhibit == null || _subBusy) return;
        _subDivision = _subDivision switch { 1 => 2, 2 => 4, 4 => 8, _ => 1 };
        _subButton.Text = $"Sub ÷{_subDivision}";
        if (_subDivision == 1)
        {
            _monitorOverride = null;
            _status.Text = "Sub-harmonic translator off — monitoring exhibit";
            PlayMonitor();
            return;
        }
        _subBusy = true; _subButton.Enabled = false;
        _status.Text = $"Rendering ÷{_subDivision} sub-harmonic monitor…";
        try
        {
            var progress = new Progress<int>(p =>
            {
                if (p % 10 == 0)
                    BeginInvoke(() => _status.Text = $"Rendering ÷{_subDivision} sub-harmonic… {p}%");
            });
            var path = await _exhibit.RenderSubHarmonicAsync(_subDivision, progress);
            _monitorOverride = path;
            _status.Text = $"Sub-harmonic ÷{_subDivision} ready — monitoring translated copy";
            await PlayMonitorSafe();
        }
        catch (Exception ex) { _status.Text = $"Translator failed: {ex.Message}"; }
        finally { _subBusy = false; _subButton.Enabled = true; }
    }

    private async void TranscribeClicked(object? s, EventArgs e)
    {
        if (_exhibit == null) { _status.Text = "Load an exhibit first"; return; }
        if (_masterMode)
        {
            _status.Text = "MASTER mode is read-only — switch to WORKING to transcribe";
            return;
        }
        _transcribeButton.Enabled = false;
        try
        {
            var prog = new Progress<string>(msg =>
                BeginInvoke(() => _status.Text = msg));
            var result = await TranscriptService.TranscribeAsync(
                _exhibit.Samples, _exhibit.Channels, _exhibit.SampleRate,
                progress: prog);

            // speaker attribution: voiceprint per transcript segment, clustered
            List<SpeakerAttribution.AttributedSegment>? attributed = null;
            try
            {
                attributed = await Task.Run(() =>
                {
                    var attr = SpeakerAttribution.Attribute(result.Segments,
                        _exhibit.Samples, _exhibit.Channels, _exhibit.SampleRate);
                    int nSpk = attr.Select(a => a.Speaker).Where(s => s is not null)
                        .Distinct().Count();
                    _status.Text = $"Speakers: {nSpk} voice(s) — attributing…";
                    return attr;
                });
            }
            catch (Exception sex)
            {
                _inspector.AppendAudit($"speaker attribution skipped: {sex.Message}");
            }

            // Silero VAD: precise speech regions on the source timeline
            IReadOnlyList<(double StartSec, double EndSec)>? vad = null;
            try
            {
                vad = await VadService.DetectSpeechAsync(
                    _exhibit.Samples, _exhibit.Channels, _exhibit.SampleRate,
                    progress: prog);
                _status.Text = $"VAD: {vad.Count} speech region(s)";
            }
            catch (Exception vex)
            {
                _inspector.AppendAudit($"VAD skipped: {vex.Message}");
            }

            // forensic outputs beside the source exhibit
            string dir = Path.GetDirectoryName(_exhibit.SourcePath)
                ?? Directory.GetCurrentDirectory();
            string stem = Path.GetFileNameWithoutExtension(_exhibit.SourcePath);
            string txtPath = Path.Combine(dir, $"{stem}.transcript.txt");
            string jsonPath = Path.Combine(dir, $"{stem}.transcript.json");

            var sb = new StringBuilder();
            sb.AppendLine($"# ClarityForge transcript — {result.ModelName} ({result.Language})");
            sb.AppendLine($"# source: {_exhibit.FileName}  sr={result.SourceSampleRate}Hz  dur={result.DurationSec:F2}s");
            for (int i = 0; i < result.Segments.Count; i++)
            {
                var seg = result.Segments[i];
                var who = attributed is { } a && i < a.Count && a[i].Speaker is { } sp
                    ? $"[{sp}] " : "";
                sb.AppendLine($"{who}[{seg.StartSec,8:F2} - {seg.EndSec,8:F2}] {seg.Text}");
            }
            await File.WriteAllTextAsync(txtPath, sb.ToString());
            await File.WriteAllTextAsync(jsonPath,
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    model = result.ModelName, language = result.Language,
                    source = _exhibit.FileName,
                    sampleRate = result.SourceSampleRate,
                    durationSec = result.DurationSec,
                    segments = result.Segments.Select((x, i) => new
                    {
                        start = x.StartSec, end = x.EndSec, text = x.Text,
                        speaker = attributed is { } a && i < a.Count ? a[i].Speaker : null,
                        confidence = attributed is { } a2 && i < a2.Count ? a2[i].Confidence : 0,
                    }),
                    words = result.Words.Select(x => new
                    { start = x.StartSec, end = x.EndSec, text = x.Text }),
                    vad = vad?.Select(v => new
                    { start = v.StartSec, end = v.EndSec }),
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

            string hash;
            await using (var fs = File.OpenRead(txtPath))
                hash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(fs))[..16];

            var viewSegs = attributed ?? result.Segments
                .Select(s => new SpeakerAttribution.AttributedSegment(s, null, 0))
                .ToList();
            _inspector.Transcript.SetData(viewSegs, result.Words);
            _lastTranscript = result;
            _inspector.SelectTabByTitle("Transcript");
            _inspector.AppendAudit($"transcript: {result.Segments.Count} segments / " +
                $"{result.Words.Count} words, model {result.ModelName}, " +
                $"lang {result.Language}, sha256:{hash}");
            _status.Text = $"Transcript: {result.Segments.Count} segments — {txtPath}";
        }
        catch (Exception ex)
        {
            _status.Text = $"Transcription failed: {ex.Message}";
        }
        finally { _transcribeButton.Enabled = true; }
    }

    // ---------- copilot (tier-2 assistive — output is NOT evidence) ----------

    private async void CopilotSendClicked(object? s, EventArgs e)
    {
        var q = _inspector.CopilotInput.Text.Trim();
        if (q.Length == 0) return;
        _inspector.CopilotInput.Clear();
        await RunCopilotAsync($"Question: {q}", $"ask: {q}");
    }

    private async void CopilotSummariseClicked(object? s, EventArgs e)
    {
        if (_lastTranscript is null)
        { _status.Text = "Transcribe an exhibit first"; return; }
        var text = _lastTranscript.PlainText;
        if (text.Length > 12000) text = text[..12000] + "\n[…truncated…]";
        await RunCopilotAsync(
            "Summarise the following forensic transcript as concise bullet " +
            "points. Preserve speaker attributions and flag anything that " +
            "looks like a factual claim needing verification.\n\n" + text,
            "summarise transcript");
    }

    /// <summary>Deterministic transcript search — no LLM involved.</summary>
    private void CopilotSearchClicked(object? s, EventArgs e)
    {
        var q = _inspector.CopilotInput.Text.Trim();
        if (q.Length == 0 || _lastTranscript is null)
        { _status.Text = "Enter a search term (transcribe first)"; return; }
        var terms = q.ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _lastTranscript.Segments
            .Where(seg => terms.Any(t =>
                seg.Text.ToLowerInvariant().Contains(t)))
            .Take(50).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"── transcript search: \"{q}\" — {hits.Count} hit(s) ──");
        foreach (var seg in hits)
            sb.AppendLine($"[{seg.StartSec,8:F2}s] {seg.Text}");
        _inspector.CopilotOutput.AppendText(sb.ToString());
        _inspector.AppendAudit($"copilot search: \"{q}\" -> {hits.Count} hits");
    }

    private async Task RunCopilotAsync(string prompt, string auditDesc)
    {
        try
        {
            _status.Text = "Copilot: preparing…";
            _copilot ??= await CopilotService.GetAsync(
                new Progress<string>(m => BeginInvoke(() => _status.Text = m)));
            _inspector.CopilotOutput.AppendText(
                "\n── AI assistive note (not evidence) ──\nCopilot: ");
            var pending = new StringBuilder();
            await foreach (var tok in _copilot.ChatAsync(prompt))
            {
                pending.Append(tok);
                if (pending.Length >= 40)
                {
                    var chunk = pending.ToString(); pending.Clear();
                    BeginInvoke(() => _inspector.CopilotOutput.AppendText(chunk));
                    await Task.Delay(1);
                }
            }
            if (pending.Length > 0)
            {
                var chunk = pending.ToString();
                BeginInvoke(() => _inspector.CopilotOutput.AppendText(chunk));
            }
            BeginInvoke(() => _inspector.CopilotOutput.AppendText("\n\n"));
            _inspector.AppendAudit(
                $"copilot ({_copilot.ModelName}): {auditDesc}");
            _status.Text = "Copilot ready";
        }
        catch (Exception ex)
        {
            _status.Text = $"Copilot failed: {ex.Message}";
            _inspector.AppendAudit($"copilot error: {ex.Message}");
        }
    }

    private void UpdateTransport()
    {
        if (_player is null) return;
        var pos = _player.Position;
        var dur = _player.Duration;
        _positionLabel.Text = $"{pos:mm\\:ss\\.f} / {dur:mm\\:ss}";
        if (_exhibit != null) { _canvas.SetPlayhead(pos.TotalSeconds); _lanes.SetPlayhead(pos.TotalSeconds); }
        _inspector.Vowel.SetPlayhead(pos.TotalSeconds);
        if (_soloSel is { } solo && _player.IsPlaying)
        {
            double p = pos.TotalSeconds;
            if (p >= solo.E || p < solo.S - 0.25)
                _player.TrySeek(TimeSpan.FromSeconds(solo.S));
        }
    }

    // ================= canvas actions =================
    private async void OnCanvasAction(SpectralCanvas.SelectionInfo info, SpectralCanvas.CanvasAction action)
    {
        // async void — an unhandled throw here kills the whole app
        try { await OnCanvasActionCore(info, action); }
        catch (Exception ex)
        {
            _status.Text = $"Canvas action failed: {ex.Message}";
            _inspector.AppendAudit($"canvas action error ({action}): {ex}");
        }
    }

    private async Task OnCanvasActionCore(SpectralCanvas.SelectionInfo info, SpectralCanvas.CanvasAction action)
    {
        if (_exhibit == null) return;
        if (_masterMode)
        {
            _status.Text = "MASTER mode is read-only — switch to WORKING to edit";
            return;
        }
        switch (action)
        {
            case SpectralCanvas.CanvasAction.Attenuate:
                _exhibit.ApplySpectralAttenuation(info.StartSec, info.EndSec,
                    info.FreqLowHz, info.FreqHighHz, -12.0);
                _inspector.AppendAudit($"spectral attenuate -12dB {info.StartSec:F2}-{info.EndSec:F2}s " +
                    $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz");
                _status.Text = "Selection attenuated -12 dB — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.CombAtten:
            case SpectralCanvas.CanvasAction.CombBoost:
                double f0 = _canvas.CombF0;
                if (f0 <= 0)
                {
                    _status.Text = "No comb f0 — Alt+wheel on the canvas to detect/adjust";
                    break;
                }
                double cgain = action == SpectralCanvas.CanvasAction.CombAtten ? -12.0 : 6.0;
                _exhibit.ApplyCombAttenuation(info.StartSec, info.EndSec, f0, 0.22,
                    info.FreqLowHz, info.FreqHighHz, cgain);
                _inspector.AppendAudit($"comb {(cgain < 0 ? "suppress" : "lift")} {cgain:+0;-0}dB " +
                    $"f0={f0:F1}Hz {info.StartSec:F2}-{info.EndSec:F2}s " +
                    $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz");
                _status.Text = $"Comb {(cgain < 0 ? "suppress" : "lift")} @ {f0:F1} Hz harmonics — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.NoisePrint:
                try
                {
                    string dir = Path.Combine(Path.GetDirectoryName(_exhibit.SourcePath)!, ".clarityforge");
                    Directory.CreateDirectory(dir);
                    string outPath = Path.Combine(dir,
                        $"noisenprint_{DateTime.Now:HHmmss}_{info.StartSec:F1}s.wav");
                    await _exhibit.ExportRegionAsync(outPath, info.StartSec, info.EndSec);
                    _inspector.AppendAudit($"noise print -> {outPath}");
                    _status.Text = $"Noise print saved: {outPath}";
                }
                catch (Exception ex) { _status.Text = $"Noise print failed: {ex.Message}"; }
                break;
            case SpectralCanvas.CanvasAction.Reverse:
                _exhibit.ApplyReverseRegion(info.StartSec, info.EndSec);
                _inspector.AppendAudit($"spectral reverse {info.StartSec:F2}-{info.EndSec:F2}s");
                _status.Text = "Region reversed — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.Delete:
                _exhibit.ApplyDeleteRegion(info.StartSec, info.EndSec);
                _inspector.AppendAudit($"spectral delete {info.StartSec:F2}-{info.EndSec:F2}s");
                _status.Text = "Region deleted (-100 dB) — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.Interpolate:
                await Task.Run(() => SpectralRegionTool.Interpolate(_exhibit.Samples,
                    _exhibit.Channels, _exhibit.SampleRate,
                    info.StartSec, info.EndSec, info.FreqLowHz, info.FreqHighHz));
                _inspector.AppendAudit($"spectral interpolate {info.StartSec:F2}-{info.EndSec:F2}s " +
                    $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz");
                _status.Text = "Selection interpolated from neighbours — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.CopyPatch:
                _specPatch = await Task.Run(() => SpectralRegionTool.CapturePatch(
                    _exhibit.Samples, _exhibit.Channels, _exhibit.SampleRate,
                    info.StartSec, info.EndSec, info.FreqLowHz, info.FreqHighHz));
                _inspector.AppendAudit($"spectral patch captured {info.StartSec:F2}-{info.EndSec:F2}s " +
                    $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz ({_specPatch.Frames} frames)");
                _status.Text = $"Patch captured ({info.EndSec - info.StartSec:F2}s) — select target, Patch";
                break;
            case SpectralCanvas.CanvasAction.PastePatch:
                if (_specPatch is null) { _status.Text = "No patch captured — Copy a selection first"; break; }
                await Task.Run(() => SpectralRegionTool.ApplyPatch(_exhibit.Samples,
                    _exhibit.Channels, _exhibit.SampleRate, _specPatch,
                    info.StartSec, info.EndSec, info.FreqLowHz, info.FreqHighHz));
                _inspector.AppendAudit($"spectral patch applied {info.StartSec:F2}-{info.EndSec:F2}s " +
                    $"{info.FreqLowHz:F0}-{info.FreqHighHz:F0}Hz");
                _status.Text = "Patch applied — flushing working copy…";
                await FlushWorkingCopy();
                _ = RefreshSpectrogramAsync();
                break;
            case SpectralCanvas.CanvasAction.FindSimilar:
                var specRef = _specBefore ?? _specAfter;
                if (specRef is null) { _status.Text = "Run the chain or load spectrogram first"; break; }
                var matches = await Task.Run(() => SpectralMatcher.FindMatches(specRef,
                    info.StartSec, info.EndSec, info.FreqLowHz, info.FreqHighHz));
                _canvas.ClearMarkers();
                foreach (var m in matches)
                    _canvas.AddMarker(m.Seconds, $"≈{m.Score:F2}", Color.FromArgb(255, 200, 90));
                _inspector.AppendAudit($"find-similar: {matches.Count} matches ≥0.70 for " +
                    $"{info.StartSec:F2}-{info.EndSec:F2}s");
                _status.Text = $"Find-similar: {matches.Count} candidate matches marked";
                break;
            case SpectralCanvas.CanvasAction.Solo:
                _soloSel = _soloSel is null ? (info.StartSec, info.EndSec) : null;
                _inspector.AppendAudit(_soloSel is null ? "solo cleared" :
                    $"solo region {info.StartSec:F2}-{info.EndSec:F2}s");
                _status.Text = _soloSel is { } s
                    ? $"SOLO {s.S:F2}-{s.E:F2}s looped — Solo again to clear"
                    : "Solo cleared";
                if (_soloSel is { } ss) _player?.TrySeek(TimeSpan.FromSeconds(ss.S));
                break;
            case SpectralCanvas.CanvasAction.Inspect:
                double rms = RegionRms(info);
                _inspector.SetReport(
                    $"SELECTION INSPECT\n\n" +
                    $"time      {info.StartSec:F3}s -> {info.EndSec:F3}s  ({info.EndSec - info.StartSec:F3}s)\n" +
                    $"freq      {info.FreqLowHz:F0} Hz -> {info.FreqHighHz:F0} Hz\n" +
                    $"region RMS {rms:F1} dBFS\n" +
                    $"samples   {((long)((info.EndSec - info.StartSec) * _exhibit.SampleRate)) * _exhibit.Channels:N0}\n\n" +
                    "Right-click canvas for playhead/zoom actions.\n" +
                    "Attenuate applies -12 dB inside the selected time ×\n" +
                    "frequency region (spectral STFT mask, cosine edges)\n" +
                    "to the working buffer and flushes a working-copy WAV.");
                SelectInspectorTab("Report");
                break;
        }
    }

    private double RegionRms(SpectralCanvas.SelectionInfo info)
    {
        if (_exhibit == null) return 0;
        long s = (long)(info.StartSec * _exhibit.SampleRate);
        long e = Math.Min((long)(info.EndSec * _exhibit.SampleRate), _exhibit.TotalFrames);
        int ch = _exhibit.Channels;
        double sum = 0; long n = 0;
        for (long f = s; f < e; f += Math.Max(1, (int)((e - s) / 200000)))
            for (int c = 0; c < ch; c++)
            {
                float v = _exhibit.Samples[f * ch + c];
                sum += v * v; n++;
            }
        return n > 0 ? 10 * Math.Log10(sum / n + 1e-12) : -120;
    }

    private async Task FlushWorkingCopy()
    {
        if (_exhibit == null) return;
        try
        {
            await _exhibit.FlushWorkingCopyAsync();
            var strip = Controls.Find("workingStatus", true).OfType<Label>().FirstOrDefault();
            if (strip != null)
                strip.Text = $"WORKING COPY active — {_exhibit.WorkingCopyPath}  (edits flushed)";
            _inspector.AppendAudit($"working copy flushed -> {_exhibit.WorkingCopyPath}");
            // refresh monitor to the new file
            _monitorOverride = null;
            PlayMonitor();
        }
        catch (Exception ex) { _status.Text = $"Working copy failed: {ex.Message}"; }
    }

    /// <summary>Recomputes the canvas spectrogram after a working-buffer
    /// edit; also drops the stale post-run A/B layer.</summary>
    private async Task RefreshSpectrogramAsync()
    {
        if (_exhibit == null || _spectrogramsBusy) return;
        _spectrogramsBusy = true;
        try
        {
            var spec = await Task.Run(() => SpectrogramData.Compute(_exhibit));
            var oldAfter = _specAfter;
            _specAfter = null;
            UpdateAbLabel();
            if (IsDisposed) { spec.Dispose(); oldAfter?.Dispose(); return; }
            await this.InvokeAsync(() =>
            {
                _specBefore?.Dispose();
                _specBefore = spec;
                oldAfter?.Dispose();
                _canvas.SetSpectrogram(spec);
            });
        }
        catch (Exception ex) { _inspector.AppendAudit($"spectrogram refresh failed: {ex.Message}"); }
        finally { _spectrogramsBusy = false; }
    }

    // ================= run =================
    private RestorationOptions BuildOptions()
    {
        bool On(string key) => _enabled.Contains(key);
        double? stretchRate = null;
        if (_stretchCheck.Checked &&
            double.TryParse(_stretchRate.Text, out var r) && r is > 0.25 and < 4.0)
            stretchRate = r;

        // case metadata — skip the blind-mode seal placeholder
        string? Meta(string s) => s is "" or "———" ? null : s.Trim();
        var o = new RestorationOptions
        {
            CaseId = Meta(_caseId.Text),
            Examiner = Meta(_examiner.Text),
            Declip = On("declip") ? new DeclipProcessor() : null,
            Declick = On("declick") ? new DeclickProcessor() : null,
            Decrackle = On("decrackle") ? new DecrackleProcessor() : null,
            Dethump = On("dethump") ? new DethumpProcessor() : null,
            SpectralRepair = On("spectralrepair") ? new SpectralRepairProcessor() : null,
            ToneNotch = On("tonenotch") ? new ToneNotchProcessor() : null,
            Dehum = On("dehum") ? new DehumProcessor() : null,
            Dehiss = On("dehiss") ? new DehissProcessor() : null,
            Dereverb = On("dereverb") ? new DereverbProcessor() : null,
            VoiceIsolation = On("voiceiso") ? new VoiceIsolationProcessor() : null,
            NeuralDenoise = On("neuralden") ? new NeuralDenoiseProcessor() : null,
            AdaptiveComb = On("comb") ? new AdaptiveCombProcessor() : null,
            WhisperBoost = On("whisper") ? new WhisperBoostProcessor() : null,
            BandwidthExtension = On("bwext") ? new BandwidthExtensionProcessor() : null,
            EqMatch = On("eqmatch") ? new EqMatchProcessor { ReferencePath = _eqRefPath.Text.Trim() } : null,
            Loudness = On("loudness") ? new LoudnessNormalizeProcessor() : null,
            Ambisonics = On("ambi") ? new AmbisonicsProcessor() : null,
            SpeakerSeparation = On("spksep") ? new SpeakerSeparationProcessor() : null,
            // forensic workstation: full artefact set on by default
            RunAuthenticityChecks = true,
            WriteResidualBus = true,
            ComputeStoi = true,
            BuildEventIndex = true,
            BuildSpeakerIndex = true,
            WriteAuditTrail = true,
            EmbedEvidenceInOutput = true,
            GenerateSpectrograms = true,
            TimeStretchRate = stretchRate,
            ChainOrder = _nodes.Nodes
                .Select(n => UiToStageKey.TryGetValue(n.Key, out var s) ? s : n.Key)
                .ToList(),
        };
        ApplyParamOverrides(o);
        return o;
    }

    private static readonly Dictionary<string, string> ProcessorProps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["declip"] = nameof(RestorationOptions.Declip),
        ["declick"] = nameof(RestorationOptions.Declick),
        ["decrackle"] = nameof(RestorationOptions.Decrackle),
        ["dethump"] = nameof(RestorationOptions.Dethump),
        ["spectralrepair"] = nameof(RestorationOptions.SpectralRepair),
        ["tonenotch"] = nameof(RestorationOptions.ToneNotch),
        ["dehum"] = nameof(RestorationOptions.Dehum),
        ["dehiss"] = nameof(RestorationOptions.Dehiss),
        ["dereverb"] = nameof(RestorationOptions.Dereverb),
        ["voiceiso"] = nameof(RestorationOptions.VoiceIsolation),
        ["neuralden"] = nameof(RestorationOptions.NeuralDenoise),
        ["comb"] = nameof(RestorationOptions.AdaptiveComb),
        ["whisper"] = nameof(RestorationOptions.WhisperBoost),
        ["bwext"] = nameof(RestorationOptions.BandwidthExtension),
        ["eqmatch"] = nameof(RestorationOptions.EqMatch),
        ["loudness"] = nameof(RestorationOptions.Loudness),
        ["ambi"] = nameof(RestorationOptions.Ambisonics),
        ["spksep"] = nameof(RestorationOptions.SpeakerSeparation),
    };

    /// <summary>UI node key → pipeline processor Id (for ChainOrder).</summary>
    private static readonly Dictionary<string, string> UiToStageKey = new(StringComparer.OrdinalIgnoreCase)
    {
        ["declip"] = "declip", ["declick"] = "declick", ["decrackle"] = "decrackle",
        ["dethump"] = "dethump", ["spectralrepair"] = "spectralrepair",
        ["tonenotch"] = "tonenotch", ["dehum"] = "dehum", ["dehiss"] = "dehiss",
        ["dereverb"] = "dereverb", ["voiceiso"] = "voiceiso",
        ["neuralden"] = "neuraldenoise",
        ["comb"] = "adaptivecomb",
        ["whisper"] = "whisperboost", ["bwext"] = "bandwidthext",
        ["eqmatch"] = "eqmatch", ["loudness"] = "loudnorm",
        ["ambi"] = "ambisonics", ["spksep"] = "speakersep",
    };

    /// <summary>Voice-panel slider → Params override line. Replaces an
    /// existing <c>proc.prop = value</c> line or appends one.</summary>
    private void SetParamOverride(string key, string value)
    {
        var lines = _inspector.Params.Text.Split('\n')
            .Select(l => l.TrimEnd('\r')).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i].Trim();
            int eq = l.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(l[..eq].Trim().Replace(" ", ""), key,
                    StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key} = {value}";
                _inspector.Params.Text = string.Join('\n', lines);
                return;
            }
        }
        _inspector.Params.Text = _inspector.Params.Text.TrimEnd() +
            $"\n{key} = {value}";
    }

    private void ApplyParamOverrides(RestorationOptions o)
    {
        foreach (var rawLine in _inspector.Params.Text.Split('\n'))
        {
            var line = rawLine.Trim();
            int eq = line.IndexOf('=');
            int dot = line.IndexOf('.');
            if (eq <= 0 || dot <= 0 || dot > eq) continue;
            string procKey = line[..dot].Trim().ToLowerInvariant();
            string propName = line[(dot + 1)..eq].Trim();
            string valStr = line[(eq + 1)..].Trim();
            if (!ProcessorProps.TryGetValue(procKey, out var optProp)) continue;

            var proc = typeof(RestorationOptions).GetProperty(optProp)?.GetValue(o);
            if (proc is null) continue;
            var prop = proc.GetType().GetProperty(propName,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.IgnoreCase);
            if (prop?.CanWrite != true) continue;
            try
            {
                object? val = prop.PropertyType == typeof(string)
                    ? valStr
                    : System.ComponentModel.TypeDescriptor.GetConverter(prop.PropertyType)
                        .ConvertFromString(valStr);
                prop.SetValue(proc, val);
            }
            catch { /* bad value — skip */ }
        }
    }

    private async void RunClicked(object? s, EventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        if (_exhibit == null) { _status.Text = "Load an exhibit first"; return; }

        _cts = new CancellationTokenSource();
        _runButton.Text = "CANCEL";
        _nodes.ClearStats();
        _inspector.SetReport("running…");
        _progress.Value = 0;

        try
        {
            var options = BuildOptions();
            string input = await _exhibit.EnsureRunnablePathAsync(_cts.Token);
            string outDir = Path.Combine(Path.GetDirectoryName(_exhibit.SourcePath)!, ".clarityforge", "output");
            Directory.CreateDirectory(outDir);
            string output = Path.Combine(outDir,
                Path.GetFileNameWithoutExtension(_exhibit.FileName) + options.OutputExtension);

            var progress = new Progress<PipelineProgress>(p =>
            {
                _progress.Value = (int)(p.Fraction * 100);
                _status.Text = $"{p.Stage}: {p.Message}";
            });
            _status.Text = "Decoding + analysing…";
            var report = await Task.Run(() =>
                new RestorationPipeline(options).RunAsync(input, output, progress, _cts.Token));
            _lastReport = report;
            _lastOutputPath = report.OutputPath;
            _lastResidualPath = report.ResidualPath;

            string reportPath = Path.ChangeExtension(output, null) + ".forensic.json";
            report.SaveTo(reportPath);
            try { ForensicDossier.Write(report, Path.ChangeExtension(reportPath, ".dossier.html")); }
            catch { /* dossier optional */ }

            ShowReport(report);
            UpdateNodeStats(report);
            _inspector.AppendAudit($"pipeline complete -> {output}");
            _status.Text = $"Done -> {output}";

            // after-spectrogram + markers, background
            _ = LoadAfterViewAsync(report.OutputPath);
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled"; _inspector.AppendAudit("run cancelled"); }
        catch (Exception ex)
        {
            _status.Text = $"FAILED: {ex.Message}";
            _inspector.SetReport("FAILED: " + ex);
            _inspector.AppendAudit($"RUN FAILED {ex.Message}");
        }
        finally
        {
            _cts.Dispose(); _cts = null;
            _runButton.Text = "RUN";
            _progress.Value = 0;
        }
    }

    private async Task LoadAfterViewAsync(string outputPath)
    {
        if (_spectrogramsBusy) return;
        _spectrogramsBusy = true;
        try
        {
            _status.Text = "Building after-view…";
            var ex = await Exhibit.LoadAsync(outputPath);
            var spec = await Task.Run(() => SpectrogramData.Compute(ex));
            ex.Dispose();
            _specAfter = spec;
            _canvas.SetAfterSpectrogram(spec, showAfter: true);
            UpdateAbLabel();
            _status.Text = "After-view ready — A/B toggles layers";
        }
        catch (Exception ex) { _inspector.AppendAudit($"after-view failed: {ex.Message}"); }
        finally { _spectrogramsBusy = false; }
    }

    private void AbClicked(object? s, EventArgs e)
    {
        if (_canvas.ShowingAfter) _canvas.ShowingAfter = false;
        else if (_canvas.HasAfter) _canvas.ShowingAfter = true;
        else { _status.Text = "No after-view yet — run the chain first"; return; }
        UpdateAbLabel();
    }

    private void UpdateAbLabel()
    {
        if (!_blindMode)
        {
            _abButton.Text = !_canvas.HasAfter ? "A/B"
                : _canvas.ShowingAfter ? "A/B: After" : "A/B: Before";
            return;
        }
        // blind: streams are anonymised; X/Y mapping is per-session random
        char other = _blindAfterStream == 'X' ? 'Y' : 'X';
        _abButton.Text = $"STREAM {(_canvas.ShowingAfter ? _blindAfterStream : other)}";
    }

    private async void BatchClicked(object? s, EventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        var dlg = new FolderBrowserDialog { Description = "Folder of audio exhibits" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string inDir = dlg.SelectedPath;
        string outDir = Path.Combine(inDir, "clarityforge-out");
        Directory.CreateDirectory(outDir);

        var options = BuildOptions();
        _cts = new CancellationTokenSource();
        _batchButton.Text = "Cancel";
        _inspector.SetReport("batch running…");
        var progress = new Progress<PipelineProgress>(p =>
        {
            _progress.Value = (int)(p.Fraction * 100);
            _status.Text = $"{p.Stage}: {p.Message}";
        });
        try
        {
            var summary = await Task.Run(() =>
                new BatchRunner().RunAsync(inDir, outDir, options,
                    progress: progress, cancellationToken: _cts.Token));
            _inspector.SetReport(
                $"BATCH COMPLETE\n\nfiles: {summary.TotalFiles}\nsucceeded: {summary.Succeeded}\nfailed: {summary.Failed}\n\noutput: {outDir}");
            foreach (var item in summary.Items.Where(i => !i.Success).Take(20))
                _inspector.Report.AppendText($"\nFAIL {item.InputPath}: {item.Error}");
            _status.Text = $"Batch done: {summary.Succeeded}/{summary.TotalFiles}";
            _inspector.AppendAudit($"batch complete {summary.Succeeded}/{summary.TotalFiles}");
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled"; }
        catch (Exception ex) { _inspector.SetReport("BATCH FAILED: " + ex); _status.Text = "Failed"; }
        finally
        {
            _cts.Dispose(); _cts = null;
            _batchButton.Text = "Batch…";
            _progress.Value = 0;
        }
    }

    // ================= report =================
    private void UpdateNodeStats(ForensicReport r)
    {
        foreach (var p in r.Chain)
        {
            // compact: first two numeric-ish stats
            var parts = p.Stats.Take(2)
                .Select(kv => $"{kv.Key}={FormatVal(kv.Value)}");
            _nodes.SetNodeStats(p.Id, string.Join("  ", parts), enabled: true);
        }
    }

    private static string FormatVal(object? v) => v switch
    {
        double d => d.ToString("F2"),
        float f => f.ToString("F2"),
        long l => l.ToString("N0"),
        int i => i.ToString("N0"),
        bool b => b ? "yes" : "no",
        _ => v?.ToString() ?? "-",
    };

    /// <summary>Shows/hides the inspector dock; collapsing it gives the
    /// node graph the full width again.</summary>
    private void ToggleInspector()
    {
        bool show = !_inspector.Visible;
        _inspector.Visible = show;
        if (_bottomPanel != null)
            _bottomPanel.ColumnStyles[1].Width = show ? 330 : 0;
        _inspectButton.Text = show ? "HIDE»" : "INSPECT";
        _inspector.AppendAudit($"inspector {(show ? "shown" : "hidden")}");
    }

    private void EnsureInspectorVisible()
    {
        if (!_inspector.Visible) ToggleInspector();
    }

    /// <summary>Selects an inspector page by tab title.</summary>
    private void SelectInspectorTab(string title)
    {
        EnsureInspectorVisible();
        _inspector.SelectTabByTitle(title);
    }

    private void ShowReport(ForensicReport r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"INPUT  {r.InputPath}");
        sb.AppendLine($"  sha256 {r.InputSha256[..16]}...  {r.SampleRate} Hz {r.Channels}ch  {r.DurationSeconds:F1}s");
        sb.AppendLine($"  decoder {r.DecoderName} ({r.DecoderBackend}) verified={r.DecoderVerified}");
        sb.AppendLine($"OUTPUT {r.OutputPath}");
        sb.AppendLine($"  sha256 {r.OutputSha256[..16]}...  codec {r.OutputCodec}");
        if (r.InputFrameChainHead is not null)
            sb.AppendLine($"  frame-chain in={r.InputFrameChainHead[..16]}... out={r.OutputFrameChainHead?[..16]}...");
        sb.AppendLine();
        sb.AppendLine("MEASUREMENTS          before -> after");
        Row(sb, "LUFS", r.Before?.IntegratedLufs, r.After?.IntegratedLufs, "F1");
        Row(sb, "True peak dBTP", r.Before?.TruePeakDbTp, r.After?.TruePeakDbTp, "F2");
        Row(sb, "Clipped samples", r.Before?.ClippedSamples, r.After?.ClippedSamples, "N0");
        Row(sb, "Noise floor dB", r.Before?.NoiseFloorDb, r.After?.NoiseFloorDb, "F1");
        Row(sb, "Hum Hz / conf", r.Before?.HumFundamentalHz, r.After?.HumFundamentalHz, "F1");
        if (r.Residual is not null)
            sb.AppendLine($"RESIDUAL   rms {r.Residual.ResidualRmsDbfs:F1} dBFS, removed {r.Residual.RemovedEnergyDb:F1} dB, speech-band {r.Residual.SpeechBandFraction:F2}");
        if (r.StoiInputToOutput is not null)
            sb.AppendLine($"STOI       {r.StoiInputToOutput:F3} / 1.000");
        sb.AppendLine();
        sb.AppendLine("CHAIN");
        foreach (var p in r.Chain)
        {
            sb.AppendLine($"  {p.Id,-14} {p.Name}");
            foreach (var kv in p.Stats.Take(6))
                sb.AppendLine($"      {kv.Key} = {kv.Value}");
        }
        if (r.Authenticity is { } a)
        {
            sb.AppendLine();
            sb.AppendLine("AUTHENTICITY");
            if (a.SyntheticScore is not null)
                sb.AppendLine($"  synthetic screen {a.SyntheticScore:F2} - {(a.SyntheticFlags.Count > 0 ? string.Join("; ", a.SyntheticFlags.Take(3)) : "clean")}");
            if (a.EnfDetected == true) sb.AppendLine($"  ENF {a.EnfGridHz:F0} Hz conf {a.EnfConfidence:F2}");
            if (a.SpliceCandidateCount > 0) sb.AppendLine($"  splice candidates {a.SpliceCandidateCount}");
            foreach (var o in a.ContainerObservations.Take(4)) sb.AppendLine($"  container: {o}");
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine(); sb.AppendLine("WARNINGS");
            foreach (var w in r.Warnings) sb.AppendLine($"  ! {w}");
        }
        sb.AppendLine();
        sb.AppendLine($"report json: {Path.ChangeExtension(r.OutputPath, null)}.forensic.json");
        sb.AppendLine($"dossier:    {Path.ChangeExtension(Path.ChangeExtension(r.OutputPath, null) + ".forensic.json", ".dossier.html")}");
        _inspector.SetReport(sb.ToString());
        SelectInspectorTab("Report");
    }

    private static void Row(System.Text.StringBuilder sb, string label,
        object? b, object? a, string fmt)
    {
        string F(object? v) => v switch
        {
            double d => d.ToString(fmt),
            float f => f.ToString(fmt),
            long l => l.ToString("N0"),
            int i => i.ToString("N0"),
            _ => v?.ToString() ?? "-",
        };
        sb.AppendLine($"  {label,-16} {F(b),10} -> {F(a),10}");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        _player?.Stop();
        _player?.Dispose();
        _transportTimer.Stop();
        _specBefore?.Dispose();
        _specAfter?.Dispose();
        base.OnFormClosing(e);
    }
}
