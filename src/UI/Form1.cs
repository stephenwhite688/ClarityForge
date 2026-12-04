using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ClarityForge.Processing;
using ClarityForge.Processing.Processors;
using AudioForge.IO.Codecs;

namespace ClarityForge.UI;

/// <summary>
/// ClarityForge workstation shell v1: pick an exhibit, choose a
/// restoration chain, run the forensic pipeline, inspect the report and
/// open the artefacts (output, dossier, residual bus, event index).
/// </summary>
public partial class Form1 : Form
{
    private readonly TextBox _inputPath = new() { Dock = DockStyle.Fill };
    private readonly TextBox _outputDir = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _preset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckedListBox _chain = new() { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly TextBox _params = new()
    {
        Dock = DockStyle.Bottom, Height = 58, Multiline = true,
        ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 8f),
    };
    private readonly CheckedListBox _extras = new() { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly Button _runButton = new() { Text = "Run Restoration", Dock = DockStyle.Fill };
    private readonly Button _batchButton = new() { Text = "Batch Folder…", Dock = DockStyle.Fill };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly TextBox _report = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9f),
        BackColor = Color.FromArgb(24, 24, 28), ForeColor = Color.Gainsboro,
    };
    private readonly Panel _artefactPanel = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _spectroPanel = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly PictureBox _specBefore = new() { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill };
    private readonly PictureBox _specAfter = new() { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill };
    private readonly Button _playButton = new();
    private readonly Button _stopButton = new();
    private readonly Label _nowPlaying = new();
    private readonly Label _positionLabel = new();
    private AudioForge.Engine.RealtimePlayer? _player;
    private string? _playPath;
    private readonly System.Windows.Forms.Timer _transportTimer = new() { Interval = 250 };

    private CancellationTokenSource? _cts;
    private ForensicReport? _lastReport;

    private static readonly (string Key, string Label)[] ChainItems =
    {
        ("declip", "De-clip"), ("declick", "De-click"),
        ("decrackle", "De-crackle (ground noise)"), ("dethump", "De-thump (LF bumps)"),
        ("spectralrepair", "Spectral repair (dropouts)"),
        ("tonenotch", "Tone notch (CQT whistles)"),
        ("dehum", "De-hum (50/60 Hz)"),
        ("dehiss", "De-hiss (spectral denoise)"), ("dereverb", "De-reverb (WPE)"),
        ("comb", "Adaptive comb (engine/hum)"), ("whisper", "Whisper boost"),
        ("bwext", "Bandwidth extension"), ("loudness", "Loudness normalise (-23 LUFS)"),
    };

    private static readonly (string Key, string Label)[] ExtraItems =
    {
        ("auth", "Authenticity checks (ENF/splice/MP3/synthetic)"),
        ("residual", "Residual audition bus (.residual.wav)"),
        ("stoi", "STOI intelligibility metric"),
        ("events", "Acoustic event index (.events.json)"),
        ("speakers", "Speaker voiceprint index (.speakers.json)"),
        ("audit", "Hash-chained audit log"),
        ("evidence", "Embed evidence in WAV (bext+CFGR)"),
        ("stretch", "WSOLA time-stretch (set rate below)"),
        ("dossier", "HTML forensic dossier"),
    };

    public Form1()
    {
        Text = "ClarityForge - Audio Forensic Workstation";
        Width = 1180; Height = 780;
        StartPosition = FormStartPosition.CenterScreen;

        BuildLayout();
        LoadDefaults();

        _transportTimer.Tick += (_, _) =>
        {
            if (_player is null) return;
            _positionLabel.Text = $"{_player.Position:mm\\:ss} / {_player.Duration:mm\\:ss}";
            _playButton.Text = _player.IsPaused ? "Resume" : "Pause";
        };
        _transportTimer.Start();
    }

    private async void PlayFile(string path)
    {
        try
        {
            _player ??= new AudioForge.Engine.RealtimePlayer();
            _playPath = path;
            _nowPlaying.Text = Path.GetFileName(path);
            await _player.PlayAsync(path);
            _player.PlaybackCompleted += (_, _) =>
                BeginInvoke(() => { _playButton.Text = "Play"; _positionLabel.Text = ""; });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Playback failed: {ex.Message}");
        }
    }

    private void PlayClicked(object? s, EventArgs e)
    {
        if (_player is { IsPlaying: true })
        {
            if (_player.IsPaused) _player.Resume(); else _player.Pause();
            return;
        }
        if (_playPath is not null) PlayFile(_playPath);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // ---- Top: file selection ----
        var filePanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 };
        filePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        filePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        filePanel.Controls.Add(new Label { Text = "Input exhibit:", Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 0, 0) }, 0, 0);
        filePanel.Controls.Add(_inputPath, 1, 0);
        var browseIn = new Button { Text = "Browse..." };
        browseIn.Click += BrowseInput;
        filePanel.Controls.Add(browseIn, 2, 0);
        filePanel.Controls.Add(new Label { Text = "Output folder:", Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 0, 0) }, 0, 1);
        filePanel.Controls.Add(_outputDir, 1, 1);
        var browseOut = new Button { Text = "Browse..." };
        browseOut.Click += BrowseOutput;
        filePanel.Controls.Add(browseOut, 2, 1);
        root.Controls.Add(filePanel, 0, 0);

        // ---- Middle: chain + extras ----
        var mid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 260));
        mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var chainGroup = new GroupBox { Text = "Restoration chain", Dock = DockStyle.Fill };
        _preset.Dock = DockStyle.Top; _preset.Height = 26;
        _preset.SelectedIndexChanged += (_, _) => ApplyPreset();
        _chain.Dock = DockStyle.Fill;
        chainGroup.Controls.Add(_chain);
        chainGroup.Controls.Add(_params);
        chainGroup.Controls.Add(_preset);
        new ToolTip().SetToolTip(_params,
            "Processor parameter overrides, one per line.\n" +
            "Format: <processor>.<Property> = <value>\n" +
            "e.g. dehum.FundamentalHz = 100\n" +
            "     dehiss.OverSubtraction = 3\n" +
            "Processors: declip declick decrackle dethump spectralrepair dehum dehiss\n" +
            "            dereverb comb whisper bwext loudness");
        mid.Controls.Add(chainGroup, 0, 0);

        var extrasGroup = new GroupBox { Text = "Forensic outputs", Dock = DockStyle.Fill };
        _extras.Dock = DockStyle.Fill;
        extrasGroup.Controls.Add(_extras);
        mid.Controls.Add(extrasGroup, 1, 0);

        var artefactGroup = new GroupBox { Text = "Artefacts", Dock = DockStyle.Fill };
        _artefactPanel.Dock = DockStyle.Fill;
        artefactGroup.Controls.Add(_artefactPanel);
        mid.Controls.Add(artefactGroup, 2, 0);
        root.Controls.Add(mid, 0, 1);

        // ---- Run row ----
        var runPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        runPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        runPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        runPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        runPanel.Controls.Add(_progress, 0, 0);
        _runButton.Height = 30;
        _runButton.Click += RunClicked;
        runPanel.Controls.Add(_runButton, 1, 0);
        _batchButton.Height = 30;
        _batchButton.Click += BatchClicked;
        runPanel.Controls.Add(_batchButton, 2, 0);
        root.Controls.Add(runPanel, 0, 3);

        // ---- Transport (in-app playback of output / residual) ----
        var transport = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        transport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _playButton.Text = "Play"; _playButton.Dock = DockStyle.Fill;
        _playButton.Click += PlayClicked;
        transport.Controls.Add(_playButton, 0, 0);
        _stopButton.Text = "Stop"; _stopButton.Dock = DockStyle.Fill;
        _stopButton.Click += (_, _) => _player?.Stop();
        transport.Controls.Add(_stopButton, 1, 0);
        _nowPlaying.AutoSize = false; _nowPlaying.Dock = DockStyle.Fill;
        _nowPlaying.TextAlign = ContentAlignment.MiddleLeft;
        transport.Controls.Add(_nowPlaying, 2, 0);
        _positionLabel.Dock = DockStyle.Fill; _positionLabel.TextAlign = ContentAlignment.MiddleRight;
        transport.Controls.Add(_positionLabel, 3, 0);
        root.Controls.Add(transport, 0, 2);

        // ---- Spectrograms (before/after) ----
        var specSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        specSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        specSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _specBefore.BackColor = Color.Black; _specAfter.BackColor = Color.Black;
        specSplit.Controls.Add(_specBefore, 0, 0);
        specSplit.Controls.Add(_specAfter, 1, 0);
        _spectroPanel.Controls.Add(specSplit);
        root.Controls.Add(_spectroPanel, 0, 4);

        // ---- Report ----
        var reportGroup = new GroupBox { Text = "Forensic report", Dock = DockStyle.Fill };
        reportGroup.Controls.Add(_report);
        root.Controls.Add(reportGroup, 0, 5);

        _status.Dock = DockStyle.Bottom;
        Controls.Add(root);
        Controls.Add(_status);
    }

    private void LoadDefaults()
    {
        _preset.Items.AddRange(new object[] { "Standard", "Custom" });
        _preset.SelectedIndex = 0;

        foreach (var (key, label) in ChainItems)
        {
            _chain.Items.Add(label);
            _chain.SetItemChecked(_chain.Items.Count - 1,
                key is "declip" or "declick" or "dehum" or "loudness");
        }
        foreach (var (key, label) in ExtraItems)
        {
            _extras.Items.Add(label);
            _extras.SetItemChecked(_extras.Items.Count - 1,
                key is "auth" or "audit" or "evidence" or "dossier");
        }

        _outputDir.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ClarityForge");
    }

    private void ApplyPreset()
    {
        if (_preset.SelectedIndex != 0) return; // Custom: leave as-is
        for (int i = 0; i < _chain.Items.Count; i++)
            _chain.SetItemChecked(i, ChainItems[i].Key is "declip" or "declick" or "dehum" or "loudness");
    }

    private void BrowseInput(object? s, EventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Audio files|" + string.Join(";", CodecManager.GetAllCodecs()
                .Where(c => c.CanRead).SelectMany(c => c.SupportedExtensions)
                .Distinct().Select(x => "*" + x)) + "|All files|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _inputPath.Text = dlg.FileName;
    }

    private void BrowseOutput(object? s, EventArgs e)
    {
        var dlg = new FolderBrowserDialog();
        if (dlg.ShowDialog(this) == DialogResult.OK) _outputDir.Text = dlg.SelectedPath;
    }

    private RestorationOptions BuildOptions()
    {
        // _chain/_extras item order matches the arrays exactly.
        bool On(string key)
        {
            int i = Array.FindIndex(ChainItems, x => x.Key == key);
            return i >= 0 && _chain.GetItemChecked(i);
        }
        bool Extra(string key)
        {
            int i = Array.FindIndex(ExtraItems, x => x.Key == key);
            return i >= 0 && _extras.GetItemChecked(i);
        }

        var o = new RestorationOptions
        {
            Declip = On("declip") ? new DeclipProcessor() : null,
            Declick = On("declick") ? new DeclickProcessor() : null,
            Decrackle = On("decrackle") ? new DecrackleProcessor() : null,
            Dethump = On("dethump") ? new DethumpProcessor() : null,
            SpectralRepair = On("spectralrepair") ? new SpectralRepairProcessor() : null,
            ToneNotch = On("tonenotch") ? new ToneNotchProcessor() : null,
            Dehum = On("dehum") ? new DehumProcessor() : null,
            Dehiss = On("dehiss") ? new DehissProcessor() : null,
            Dereverb = On("dereverb") ? new DereverbProcessor() : null,
            AdaptiveComb = On("comb") ? new AdaptiveCombProcessor() : null,
            WhisperBoost = On("whisper") ? new WhisperBoostProcessor() : null,
            BandwidthExtension = On("bwext") ? new BandwidthExtensionProcessor() : null,
            Loudness = On("loudness") ? new LoudnessNormalizeProcessor() : null,
            RunAuthenticityChecks = Extra("auth"),
            WriteResidualBus = Extra("residual"),
            ComputeStoi = Extra("stoi"),
            BuildEventIndex = Extra("events"),
            BuildSpeakerIndex = Extra("speakers"),
            WriteAuditTrail = Extra("audit"),
            EmbedEvidenceInOutput = Extra("evidence"),
        };
        // WSOLA stretch: only when the extra is ticked; rate comes from a
        // params-box line "stretch.Rate = 0.8" (default 0.8x for mumbled speech).
        if (Extra("stretch"))
        {
            double rate = 0.8;
            foreach (var rawLine in _params.Text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("stretch.Rate", StringComparison.OrdinalIgnoreCase)
                    && line.Contains('='))
                {
                    var v = line[(line.IndexOf('=') + 1)..].Trim();
                    if (double.TryParse(v, out var r) && r is > 0.25 and < 4.0) rate = r;
                }
            }
            o.TimeStretchRate = rate;
        }
        ApplyParamOverrides(o);
        return o;
    }

    // Maps UI chain keys to RestorationOptions processor property names.
    private static readonly Dictionary<string, string> ProcessorProps = new()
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
        ["comb"] = nameof(RestorationOptions.AdaptiveComb),
        ["whisper"] = nameof(RestorationOptions.WhisperBoost),
        ["bwext"] = nameof(RestorationOptions.BandwidthExtension),
        ["loudness"] = nameof(RestorationOptions.Loudness),
    };

    /// <summary>
    /// Applies "processor.Property = value" lines from the params box to the
    /// enabled processor instances via reflection. Invalid lines are ignored
    /// silently — this is a power-user escape hatch, not a config format.
    /// </summary>
    private void ApplyParamOverrides(RestorationOptions o)
    {
        foreach (var rawLine in _params.Text.Split('\n'))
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
        if (!File.Exists(_inputPath.Text)) { MessageBox.Show(this, "Choose a valid input file."); return; }

        var options = BuildOptions();
        string input = _inputPath.Text;
        string outDir = _outputDir.Text;
        Directory.CreateDirectory(outDir);
        string output = Path.Combine(outDir,
            Path.GetFileNameWithoutExtension(input) + options.OutputExtension);

        _cts = new CancellationTokenSource();
        _runButton.Text = "Cancel";
        _report.Clear();
        _artefactPanel.Controls.Clear();
        var progress = new Progress<PipelineProgress>(p =>
        {
            if (p.Fraction <= 1) _progress.Value = (int)(p.Fraction * 100);
            _status.Text = $"{p.Stage}: {p.Message}";
        });

        try
        {
            var report = await Task.Run(() =>
                new RestorationPipeline(options).RunAsync(input, output, progress, _cts.Token));
            _lastReport = report;

            // The pipeline returns the report; persist artefacts the same
            // way BatchRunner does.
            string reportPath = Path.ChangeExtension(output, null) + ".forensic.json";
            report.SaveTo(reportPath);
            int di = Array.FindIndex(ExtraItems, x => x.Key == "dossier");
            if (di >= 0 && _extras.GetItemChecked(di))
                ForensicDossier.Write(report, Path.ChangeExtension(reportPath, ".dossier.html"));

            ShowReport(report);
            ShowSpectrograms(report);
            BuildArtefactLinks(report);
            _status.Text = $"Done -> {output}";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Cancelled";
        }
        catch (Exception ex)
        {
            _report.Text = "FAILED: " + ex;
            _status.Text = "Failed";
        }
        finally
        {
            _cts.Dispose(); _cts = null;
            _runButton.Text = "Run Restoration";
            _progress.Value = 0;
        }
    }

    private async void BatchClicked(object? s, EventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        var dlg = new FolderBrowserDialog { Description = "Folder of audio exhibits to process" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string inDir = dlg.SelectedPath;
        string outDir = Path.Combine(inDir, "clarityforge-out");
        Directory.CreateDirectory(outDir);

        var options = BuildOptions();
        // Batch: keep forensic outputs but skip per-file UI artefacts spam —
        // BatchRunner already writes reports + dossiers.
        _cts = new CancellationTokenSource();
        _batchButton.Text = "Cancel";
        _report.Clear();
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
            _report.Text = $"BATCH COMPLETE\n\nfiles: {summary.TotalFiles}\nsucceeded: {summary.Succeeded}\nfailed: {summary.Failed}\n\noutput: {outDir}";
            foreach (var item in summary.Items.Where(i => !i.Success).Take(20))
                _report.AppendText($"\nFAIL {item.InputPath}: {item.Error}");
            _status.Text = $"Batch done: {summary.Succeeded}/{summary.TotalFiles}";
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled"; }
        catch (Exception ex) { _report.Text = "BATCH FAILED: " + ex; _status.Text = "Failed"; }
        finally
        {
            _cts.Dispose(); _cts = null;
            _batchButton.Text = "Batch Folder…";
            _progress.Value = 0;
        }
    }

    private void ShowSpectrograms(ForensicReport r)
    {
        bool any = false;
        if (r.SpectrogramBeforePng is { Length: > 0 } bp)
        {
            _specBefore.Image?.Dispose();
            _specBefore.Image = Image.FromStream(new MemoryStream(bp));
            any = true;
        }
        if (r.SpectrogramAfterPng is { Length: > 0 } ap)
        {
            _specAfter.Image?.Dispose();
            _specAfter.Image = Image.FromStream(new MemoryStream(ap));
            any = true;
        }
        _spectroPanel.Visible = any;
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
        {
            sb.AppendLine($"RESIDUAL   rms {r.Residual.ResidualRmsDbfs:F1} dBFS, removed {r.Residual.RemovedEnergyDb:F1} dB, speech-band {r.Residual.SpeechBandFraction:F2}");
        }
        if (r.StoiInputToOutput is not null)
            sb.AppendLine($"STOI       {r.StoiInputToOutput:F3} / 1.000");
        sb.AppendLine();
        sb.AppendLine("CHAIN");
        foreach (var p in r.Chain)
            sb.AppendLine($"  {p.Id,-14} {p.Name}");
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
        _report.Text = sb.ToString();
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

    private void BuildArtefactLinks(ForensicReport r)
    {
        void Add(string label, string? path, bool play = false)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            var b = new Button { Text = label, AutoSize = true, Margin = new Padding(4) };
            var p = path;
            b.Click += (_, _) =>
            {
                if (play) PlayFile(p);
                else Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
            };
            _artefactPanel.Controls.Add(b);
        }
        Add("Play output", r.OutputPath, play: true);
        string reportPath = Path.ChangeExtension(r.OutputPath, null) + ".forensic.json";
        Add("Forensic JSON", reportPath);
        Add("Dossier (HTML)", Path.ChangeExtension(reportPath, ".dossier.html"));
        Add("Residual bus", r.ResidualPath, play: true);
        if (r.ResidualEnergyPath is not null)
            Add("Residual energy (CSV)", r.ResidualEnergyPath);
        Add("Event index", r.EventIndexPath);
        Add("Event index (CSV)", r.EventIndexCsvPath);
        Add("Speaker index", r.SpeakerIndexPath);
        Add("Audit log", r.AuditLogPath);
        Add("Open folder", Path.GetDirectoryName(r.OutputPath));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        _player?.Stop();
        _player?.Dispose();
        _transportTimer.Stop();
        base.OnFormClosing(e);
    }
}
