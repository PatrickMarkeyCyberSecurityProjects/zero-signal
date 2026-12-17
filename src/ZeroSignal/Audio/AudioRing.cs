namespace ZeroSignal.Audio;

/// <summary>
/// A short in-memory ring of the most recent stereo samples (about 0.7 s). One writer (the
/// capture thread), any number of readers. It is the only place audio lives, and it is
/// continuously overwritten: nothing is persisted.
/// </summary>
public sealed class AudioRing
{
    private const int Frames = 1 << 15;
    private const int Mask = Frames - 1;
    private readonly float[] _data = new float[Frames * 2];
    private long _written;

    public long Written => Volatile.Read(ref _written);

    public void Write(ReadOnlySpan<float> interleaved, int frames)
    {
        long w = _written;
        for (int i = 0; i < frames; i++)
        {
            int idx = (int)((w + i) & Mask) * 2;
            _data[idx] = interleaved[i * 2];
            _data[idx + 1] = interleaved[i * 2 + 1];
        }
        Volatile.Write(ref _written, w + frames);
    }

    /// <summary>Copies frames written since <paramref name="cursor"/> (bounded by the destination) and advances it.</summary>
    public int ReadNew(Span<float> interleaved, ref long cursor)
    {
        long w = Written;
        int capacity = interleaved.Length / 2;
        if (w - cursor > capacity) cursor = w - capacity;
        int n = (int)(w - cursor);
        for (int i = 0; i < n; i++)
        {
            int idx = (int)((cursor + i) & Mask) * 2;
            interleaved[i * 2] = _data[idx];
            interleaved[i * 2 + 1] = _data[idx + 1];
        }
        cursor = w;
        return n;
    }

    /// <summary>Copies the latest N frames as mono (L+R)/2 plus per-channel peaks. Returns false if not enough audio yet.</summary>
    public bool CopyLatestMono(Span<float> mono, out float peakL, out float peakR)
    {
        peakL = peakR = 0;
        long w = Written;
        if (w < mono.Length) return false;
        long start = w - mono.Length;
        for (int i = 0; i < mono.Length; i++)
        {
            int idx = (int)((start + i) & Mask) * 2;
            float l = _data[idx], r = _data[idx + 1];
            mono[i] = (l + r) * 0.5f;
            float al = Math.Abs(l), ar = Math.Abs(r);
            if (al > peakL) peakL = al;
            if (ar > peakR) peakR = ar;
        }
        return true;
    }
}
