using System;
using System.Collections.Generic;
using System.Linq;

namespace ClarityForge.UI.Audio;

/// <summary>
/// Find-similar-event matcher (Retouch parity, classical): normalised
/// cross-correlation of the selection's spectrogram patch against a
/// 4×-downsampled copy of the whole spectrogram, then non-max suppression.
/// Returns candidate match times + scores for canvas markers.
/// </summary>
public static class SpectralMatcher
{
    public readonly record struct Match(double Seconds, double Score);

    /// <summary>Finds spectrogram regions matching the selection described
    /// by time/frequency bounds. <paramref name="spec"/> is the BEFORE
    /// spectrogram (pristine reference — edits shouldn't hunt themselves).</summary>
    public static List<Match> FindMatches(SpectrogramData spec,
        double startSec, double endSec, double freqLowHz, double freqHighHz,
        double threshold = 0.70, int maxResults = 40)
    {
        var sel = (StartSec: startSec, EndSec: endSec,
                   FreqLowHz: freqLowHz, FreqHighHz: freqHighHz);
        // selection -> spectrogram (col, bin) space
        int c0 = spec.SecondsToColumn(sel.StartSec);
        int c1 = Math.Max(c0 + 2, spec.SecondsToColumn(sel.EndSec));
        int b0 = Math.Clamp((int)(sel.FreqLowHz / spec.FrequencyPerBin), 0, spec.Bins - 1);
        int b1 = Math.Clamp((int)(sel.FreqHighHz / spec.FrequencyPerBin) + 1, b0 + 1, spec.Bins);
        c1 = Math.Min(c1, spec.Columns);
        b1 = Math.Min(b1, spec.Bins);
        int pw = c1 - c0, ph = b1 - b0;
        if (pw < 3 || ph < 3 || pw >= spec.Columns || ph >= spec.Bins) return new();

        // downsample factor 4 both axes -> coarse search grid
        const int DS = 4;
        int cw = spec.Columns / DS, ch = spec.Bins / DS;
        var coarse = new float[cw * ch];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                double sum = 0;
                for (int dy = 0; dy < DS; dy++)
                    for (int dx = 0; dx < DS; dx++)
                        sum += spec.DbAt(x * DS + dx, y * DS + dy);
                coarse[y * cw + x] = (float)(sum / (DS * DS));
            }

        // patch on coarse grid
        int px0 = c0 / DS, px1 = Math.Min(cw, (c1 + DS - 1) / DS);
        int py0 = b0 / DS, py1 = Math.Min(ch, (b1 + DS - 1) / DS);
        int ww = px1 - px0, wh = py1 - py0;
        if (ww < 2 || wh < 2) return new();
        var patch = new float[ww * wh];
        double pm = 0;
        for (int y = 0; y < wh; y++)
            for (int x = 0; x < ww; x++)
            { patch[y * ww + x] = coarse[(py0 + y) * cw + px0 + x]; pm += patch[y * ww + x]; }
        pm /= patch.Length;
        double pVar = 0;
        for (int i = 0; i < patch.Length; i++) { double d = patch[i] - pm; pVar += d * d; }
        if (pVar < 1e-6) return new();
        pVar = Math.Sqrt(pVar);

        // search: stride ~ patch/3 for speed, then NMS
        int sx = Math.Max(1, ww / 3), sy = Math.Max(1, wh / 3);
        var hits = new List<(int x, int y, double ncc)>();
        for (int y = 0; y + wh <= ch; y += sy)
            for (int x = 0; x + ww <= cw; x += sx)
            {
                double wm = 0;
                for (int j = 0; j < wh; j++)
                    for (int i = 0; i < ww; i++)
                        wm += coarse[(y + j) * cw + x + i];
                wm /= ww * wh;
                double num = 0, wVar = 0;
                for (int j = 0; j < wh; j++)
                    for (int i = 0; i < ww; i++)
                    {
                        double w = coarse[(y + j) * cw + x + i] - wm;
                        double p = patch[j * ww + i] - pm;
                        num += p * w; wVar += w * w;
                    }
                if (wVar < 1e-9) continue;
                double ncc = num / (pVar * Math.Sqrt(wVar));
                if (ncc >= threshold) hits.Add((x, y, ncc));
            }

        // non-max suppression: keep best score per patch-width neighbourhood
        hits.Sort((a, b) => b.ncc.CompareTo(a.ncc));
        int minDistX = Math.Max(ww, 8), minDistY = Math.Max(wh, 8);
        var kept = new List<Match>();
        foreach (var h in hits)
        {
            bool close = kept.Any(m =>
                Math.Abs(m.Seconds - CoarseToSeconds(spec, h.x * DS, h.y * DS)) <
                (sel.EndSec - sel.StartSec) * 0.5);
            // time-only NMS is enough — matches are time-localised events
            if (close) continue;
            kept.Add(new Match(CoarseToSeconds(spec, h.x * DS, h.y * DS), h.ncc));
            if (kept.Count >= maxResults) break;
        }
        return kept.OrderBy(m => m.Seconds).ToList();
    }

    private static double CoarseToSeconds(SpectrogramData spec, int col, int bin)
        => spec.ColumnToSeconds(col);
}
