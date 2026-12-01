namespace ClarityForge.Processing;

/// <summary>
/// Shared sample reconstruction for declip/declick: repairs a run of
/// suspect samples by cubic Lagrange interpolation through the nearest
/// good anchors on each side, falling back to linear when only one good
/// sample is available per side.
/// </summary>
internal static class RunRepair
{
    /// <summary>
    /// Attempts to repair frames [start, end) on one channel of an
    /// interleaved buffer. Returns true when interpolation was applied.
    /// </summary>
    public static bool TryRepair(float[] samples, int channels, int frames,
        int channel, int start, int end, Func<int, bool> isGood)
    {
        int runLength = end - start;
        if (runLength <= 0) return false;

        // Collect up to two good anchors on each side.
        var left = new List<int>(4);
        for (int i = start - 1; i >= 0 && left.Count < 2; i--)
            if (isGood(i)) left.Add(i);
        left.Reverse(); // ascending: [older, nearest]

        var right = new List<int>(4);
        for (int i = end; i < frames && right.Count < 2; i++)
            if (isGood(i)) right.Add(i); // [nearest, newer]

        if (left.Count == 0 || right.Count == 0) return false;

        int l1 = left[^1];
        int r1 = right[0];
        float yL1 = samples[l1 * channels + channel];
        float yR1 = samples[r1 * channels + channel];

        bool cubic = left.Count == 2 && right.Count == 2;
        if (cubic)
        {
            int l0 = left[0], r2 = right[1];
            float yL0 = samples[l0 * channels + channel];
            float yR2 = samples[r2 * channels + channel];
            for (int i = start; i < end; i++)
            {
                double y = Lagrange4(
                    l0, l1, r1, r2,
                    yL0, yL1, yR1, yR2, i);
                samples[i * channels + channel] = (float)y;
            }
        }
        else
        {
            for (int i = start; i < end; i++)
            {
                double t = (double)(i - l1) / (r1 - l1);
                samples[i * channels + channel] = yL1 + (float)(t * (yR1 - yL1));
            }
        }
        return true;
    }

    /// <summary>Cubic Lagrange interpolation through four nodes.</summary>
    private static double Lagrange4(int x0, int x1, int x2, int x3,
        double y0, double y1, double y2, double y3, double x)
    {
        double l0 = ((x - x1) * (x - x2) * (x - x3)) / ((x0 - x1) * (x0 - x2) * (x0 - x3));
        double l1 = ((x - x0) * (x - x2) * (x - x3)) / ((x1 - x0) * (x1 - x2) * (x1 - x3));
        double l2 = ((x - x0) * (x - x1) * (x - x3)) / ((x2 - x0) * (x2 - x1) * (x2 - x3));
        double l3 = ((x - x0) * (x - x1) * (x - x2)) / ((x3 - x0) * (x3 - x1) * (x3 - x2));
        return y0 * l0 + y1 * l1 + y2 * l2 + y3 * l3;
    }
}
