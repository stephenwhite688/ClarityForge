using System.Collections.Generic;
using System.Threading;

namespace ClarityForge.Processing;

/// <summary>
/// A single restoration process applied to interleaved float PCM.
/// Implementations modify the buffer in place and return forensic
/// statistics describing what was done.
/// </summary>
public interface IAudioProcessor
{
    /// <summary>Stable machine id used in forensic reports and presets.</summary>
    string Id { get; }

    /// <summary>Human-readable name.</summary>
    string Name { get; }

    /// <summary>
    /// Applies the process to interleaved PCM in place.
    /// </summary>
    /// <param name="samples">Interleaved float PCM, values nominally in [-1, 1].</param>
    /// <param name="channels">Channel count.</param>
    /// <param name="sampleRate">Sample rate in Hz.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Forensic statistics for this process (JSON-serialisable values).</returns>
    IDictionary<string, object?> Process(
        float[] samples, int channels, int sampleRate, CancellationToken cancellationToken);
}
