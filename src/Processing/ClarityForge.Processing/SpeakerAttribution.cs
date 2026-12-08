using System;
using System.Collections.Generic;
using System.Linq;
using AudioForge.Analysis;

namespace ClarityForge.Processing;

/// <summary>
/// Attributes transcript segments to speakers by voiceprint clustering.
/// Each transcript segment's audio is converted to a voiceprint
/// (<see cref="SpeakerIndexer.ComputePrint"/>), the prints are clustered
/// (<see cref="SpeakerIndexer.Cluster"/>), and each segment inherits its
/// cluster's label. This uses the transcript's own speech boundaries —
/// no dependence on the energy-gated event indexer, which under-detects
/// clean/studio speech.
/// </summary>
public static class SpeakerAttribution
{
    public sealed record AttributedSegment(
        TranscriptSegment Segment, string? Speaker, double Confidence);

    /// <summary>Labels every transcript segment with a speaker cluster.
    /// Segments too short for a stable voiceprint get the label of the
    /// nearest overlapping longer segment, or null.</summary>
    public static List<AttributedSegment> Attribute(
        IReadOnlyList<TranscriptSegment> segments,
        float[] samples, int channels, int sampleRate)
    {
        // voiceprint per segment (skip too-short ones)
        var prints = new List<(int SegIdx, SpeakerIndexer.Voiceprint Print)>();
        for (int i = 0; i < segments.Count; i++)
        {
            double dur = segments[i].EndSec - segments[i].StartSec;
            if (dur < 0.6) continue;
            try
            {
                prints.Add((i, SpeakerIndexer.ComputePrint(
                    samples, channels, sampleRate,
                    segments[i].StartSec, dur)));
            }
            catch { /* segment outside buffer or too short — skip */ }
        }
        if (prints.Count == 0)
            return segments.Select(s => new AttributedSegment(s, null, 0)).ToList();

        var index = prints.Select((p, i) => new SpeakerIndexer.SpeakerSegment
        {
            Print = p.Print, SegmentIndex = i,
        }).ToList();
        var clusters = SpeakerIndexer.Cluster(index);
        if (clusters.Count == 0)
            return segments.Select(s => new AttributedSegment(s, null, 0)).ToList();

        // chronological labels: Spk1 = first voice heard
        var ordered = clusters
            .OrderBy(c => c.Members.Min(m => prints[m.SegmentIndex].Print.StartSeconds))
            .Select((c, i) => (c, Label: $"Spk{i + 1}·{c.Centroid.MedianPitchHz:F0}Hz"))
            .ToList();
        var clusterLabel = new Dictionary<int, string>();
        foreach (var (c, label) in ordered) clusterLabel[c.Id] = label;

        // segment idx -> cluster id
        var segCluster = new Dictionary<int, int>();
        foreach (var (c, _) in ordered)
            foreach (var m in c.Members)
                segCluster[prints[m.SegmentIndex].SegIdx] = c.Id;

        var result = new List<AttributedSegment>(segments.Count);
        for (int i = 0; i < segments.Count; i++)
        {
            if (segCluster.TryGetValue(i, out var cid))
                result.Add(new AttributedSegment(segments[i], clusterLabel[cid], 1.0));
            else
            {
                // short segment: inherit the temporally closest labelled neighbour
                int prev = -1, next = -1;
                for (int j = i - 1; j >= 0; j--) if (segCluster.ContainsKey(j)) { prev = j; break; }
                for (int j = i + 1; j < segments.Count; j++) if (segCluster.ContainsKey(j)) { next = j; break; }
                int pick = prev >= 0 && (next < 0 || i - prev <= next - i) ? prev : next;
                result.Add(new AttributedSegment(segments[i],
                    pick >= 0 ? clusterLabel[segCluster[pick]] : null, 0.5));
            }
        }
        return result;
    }
}
