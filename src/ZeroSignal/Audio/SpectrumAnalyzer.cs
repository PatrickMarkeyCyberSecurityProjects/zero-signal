namespace ZeroSignal.Audio;

/// <summary>One analysis frame. Every value is computed from captured audio; with no signal they are all zero.</summary>
public sealed class SpectrumFrame
{
    public readonly byte[] Bands = new byte[SpectrumAnalyzer.BandCount];   // 0..255, log-spaced 30 Hz..18 kHz
    public float PeakL, PeakR;       // linear 0..1
    public float Rms;                // linear 0..1
    public float Bass, Mid, Treble;  // 0..1 band energies
    public float CentroidHz;         // spectral centroid
    public float PeakHz;             // loudest frequency
    public bool Signal;              // true when real, non-silent audio is arriving
}

/// <summary>
/// Hann-windowed 2048-point FFT of the live capture ring, folded into log-spaced bands.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int BandCount = 48;
    private const int N = 2048;
    private const float MinDb = -72f, MaxDb = -6f;

    private readonly AudioRing _ring;
    private readonly float[] _window = new float[N];
    private readonly float[] _mono = new float[N];
    private readonly float[] _re = new float[N];
    private readonly float[] _im = new float[N];
    private readonly int[] _bandStart = new int[BandCount + 1];
    private readonly int[] _bitrev = new int[N];
    private readonly float[] _cos = new float[N / 2];
    private readonly float[] _sin = new float[N / 2];
    private long _lastWritten;
    private int _stalled;

    public SpectrumAnalyzer(AudioRing ring)
    {
        _ring = ring;
        for (int i = 0; i < N; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (N - 1));
        int bits = (int)Math.Log2(N);
        for (int i = 0; i < N; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
            _bitrev[i] = r;
        }
        for (int i = 0; i < N / 2; i++) { _cos[i] = MathF.Cos(-2 * MathF.PI * i / N); _sin[i] = MathF.Sin(-2 * MathF.PI * i / N); }
        double lo = 30, hi = 18000, binHz = (double)ProcessLoopbackCapture.SampleRate / N;
        for (int b = 0; b <= BandCount; b++)
        {
            double f = lo * Math.Pow(hi / lo, (double)b / BandCount);
            _bandStart[b] = Math.Clamp((int)Math.Round(f / binHz), 1, N / 2 - 1);
        }
        for (int b = 1; b <= BandCount; b++) if (_bandStart[b] <= _bandStart[b - 1]) _bandStart[b] = _bandStart[b - 1] + 1;
    }

    public void Analyze(SpectrumFrame f)
    {
        // If the capture stopped delivering frames, the ring is stale: report silence, not old audio.
        long written = _ring.Written;
        _stalled = written == _lastWritten ? _stalled + 1 : 0;
        _lastWritten = written;
        if (_stalled > 3 || !_ring.CopyLatestMono(_mono, out f.PeakL, out f.PeakR) || Math.Max(f.PeakL, f.PeakR) < 1e-4f)
        {
            Array.Clear(f.Bands);
            f.PeakL = f.PeakR = f.Rms = f.Bass = f.Mid = f.Treble = f.CentroidHz = f.PeakHz = 0;
            f.Signal = false;
            return;
        }

        double sumSq = 0;
        for (int i = 0; i < N; i++)
        {
            float s = _mono[i];
            sumSq += s * s;
            int j = _bitrev[i];
            _re[j] = s * _window[i];
            _im[j] = 0;
        }
        f.Rms = (float)Math.Sqrt(sumSq / N);

        for (int size = 2; size <= N; size <<= 1)
        {
            int half = size >> 1, step = N / size;
            for (int start = 0; start < N; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * step], wi = _sin[k * step];
                    int a = start + k, b = a + half;
                    float tr = _re[b] * wr - _im[b] * wi, ti = _re[b] * wi + _im[b] * wr;
                    _re[b] = _re[a] - tr; _im[b] = _im[a] - ti;
                    _re[a] += tr; _im[a] += ti;
                }
            }
        }

        float binHz = (float)ProcessLoopbackCapture.SampleRate / N;
        const float norm = 2f / (N * 0.5f);     // window-compensated amplitude
        double centroidNum = 0, centroidDen = 0; float maxMag = 0; int maxBin = 0;
        double bass = 0, mid = 0, treble = 0;
        for (int b = 0; b < BandCount; b++)
        {
            float peak = 0;
            for (int k = _bandStart[b]; k < _bandStart[b + 1]; k++)
            {
                float mag = MathF.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) * norm;
                if (mag > peak) peak = mag;
                if (mag > maxMag) { maxMag = mag; maxBin = k; }
                centroidNum += mag * k; centroidDen += mag;
                float hz = k * binHz;
                if (hz < 250) bass += mag * mag; else if (hz < 4000) mid += mag * mag; else treble += mag * mag;
            }
            float db = 20f * MathF.Log10(peak + 1e-9f);
            f.Bands[b] = (byte)Math.Clamp((db - MinDb) / (MaxDb - MinDb) * 255f, 0f, 255f);
        }
        f.Bass = Level(bass); f.Mid = Level(mid); f.Treble = Level(treble);
        f.CentroidHz = centroidDen > 0 ? (float)(centroidNum / centroidDen) * binHz : 0;
        f.PeakHz = maxBin * binHz;
        f.Signal = true;

        static float Level(double energy)
        {
            float db = 10f * MathF.Log10((float)energy + 1e-12f);
            return Math.Clamp((db + 60f) / 54f, 0f, 1f);
        }
    }
}
