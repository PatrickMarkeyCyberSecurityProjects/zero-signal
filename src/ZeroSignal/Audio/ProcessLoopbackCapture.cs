using System.Runtime.InteropServices;

namespace ZeroSignal.Audio;

/// <summary>
/// Captures the audio rendered by ONE process tree (the Apple Music app) using the Windows
/// Application Loopback API (ActivateAudioInterfaceAsync + VAD\Process_Loopback).
///
/// Privacy contract: only the target process tree is captured, never the whole system mix.
/// Samples are handed to the callback and then discarded. Nothing is written to disk.
/// </summary>
public sealed class ProcessLoopbackCapture : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;

    /// <summary>Interleaved stereo float samples; the span is only valid during the call.</summary>
    public delegate void SamplesHandler(ReadOnlySpan<float> interleaved, int frames);

    private readonly int _pid;
    private readonly SamplesHandler _onSamples;
    private Thread? _thread;
    private volatile bool _stop;

    public int ProcessId => _pid;
    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }
    public long FramesCaptured => Interlocked.Read(ref _frames);
    /// <summary>Environment.TickCount64 of the last packet that contained non-silent audio.</summary>
    public long LastSignalTick => Interlocked.Read(ref _lastSignalTick);

    private long _frames;
    private long _lastSignalTick;

    public ProcessLoopbackCapture(int processId, SamplesHandler onSamples)
    {
        _pid = processId;
        _onSamples = onSamples;
    }

    public void Start()
    {
        if (_thread != null) return;
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "zs-loopback", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1500);
        _thread = null;
    }

    private unsafe void Run()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IntPtr activationBlob = IntPtr.Zero, propVariant = IntPtr.Zero, format = IntPtr.Zero;
        using var packetReady = new AutoResetEvent(false);
        try
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS { type = PROCESS_LOOPBACK, { pid, INCLUDE_TARGET_PROCESS_TREE } }
            activationBlob = Marshal.AllocHGlobal(12);
            Marshal.WriteInt32(activationBlob, 0, 1);
            Marshal.WriteInt32(activationBlob, 4, _pid);
            Marshal.WriteInt32(activationBlob, 8, 0);

            // PROPVARIANT { vt = VT_BLOB, blob = { cbSize, pBlobData } }
            propVariant = Marshal.AllocHGlobal(24);
            new Span<byte>((void*)propVariant, 24).Clear();
            Marshal.WriteInt16(propVariant, 0, 65);
            Marshal.WriteInt32(propVariant, 8, 12);
            Marshal.WriteIntPtr(propVariant, 16, activationBlob);

            var handler = new ActivationHandler();
            var iidAudioClient = typeof(IAudioClient).GUID;
            int hr = ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iidAudioClient, propVariant, handler, out var op);
            Marshal.ThrowExceptionForHR(hr);
            if (!handler.Done.Wait(5000)) throw new TimeoutException("Audio interface activation timed out.");
            op.GetActivateResult(out int activateHr, out object? unk);
            Marshal.ThrowExceptionForHR(activateHr);
            client = (IAudioClient)unk!;

            // WAVEFORMATEX: 48 kHz stereo 32-bit float. The loopback endpoint has no mix format of
            // its own, so we ask Windows to convert to ours.
            format = Marshal.AllocHGlobal(18);
            Marshal.WriteInt16(format, 0, 3);                                   // WAVE_FORMAT_IEEE_FLOAT
            Marshal.WriteInt16(format, 2, Channels);
            Marshal.WriteInt32(format, 4, SampleRate);
            Marshal.WriteInt32(format, 8, SampleRate * Channels * 4);          // nAvgBytesPerSec
            Marshal.WriteInt16(format, 12, (short)(Channels * 4));             // nBlockAlign
            Marshal.WriteInt16(format, 14, 32);                                // wBitsPerSample
            Marshal.WriteInt16(format, 16, 0);

            const uint LOOPBACK = 0x00020000, EVENTCALLBACK = 0x00040000, AUTOCONVERTPCM = 0x80000000, SRC_DEFAULT_QUALITY = 0x08000000;
            hr = client.Initialize(0, LOOPBACK | EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY, 200_000, 0, format, IntPtr.Zero);
            Marshal.ThrowExceptionForHR(hr);

            var iidCapture = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iidCapture, out object svc));
            capture = (IAudioCaptureClient)svc;
            Marshal.ThrowExceptionForHR(client.SetEventHandle(packetReady.SafeWaitHandle.DangerousGetHandle()));
            Marshal.ThrowExceptionForHR(client.Start());
            IsRunning = true;

            float[] silence = new float[4096 * Channels];
            while (!_stop)
            {
                packetReady.WaitOne(100);
                while (!_stop)
                {
                    if (capture.GetNextPacketSize(out uint packetFrames) < 0 || packetFrames == 0) break;
                    if (capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _) < 0) break;
                    try
                    {
                        int n = (int)frames;
                        bool silent = (flags & 0x2) != 0 || data == IntPtr.Zero;   // AUDCLNT_BUFFERFLAGS_SILENT
                        if (silent)
                        {
                            for (int done = 0; done < n;)
                            {
                                int chunk = Math.Min(n - done, silence.Length / Channels);
                                _onSamples(silence.AsSpan(0, chunk * Channels), chunk);
                                done += chunk;
                            }
                        }
                        else
                        {
                            var span = new ReadOnlySpan<float>((void*)data, n * Channels);
                            float peak = 0;
                            for (int i = 0; i < span.Length; i += 16) { float a = Math.Abs(span[i]); if (a > peak) peak = a; }
                            if (peak > 1e-4f) Interlocked.Exchange(ref _lastSignalTick, Environment.TickCount64);
                            _onSamples(span, n);
                        }
                        Interlocked.Add(ref _frames, n);
                    }
                    finally { capture.ReleaseBuffer(frames); }
                }
            }
            client.Stop();
        }
        catch (Exception ex)
        {
            Error = $"{ex.GetType().Name}: {ex.Message} (0x{ex.HResult:X8})";
        }
        finally
        {
            IsRunning = false;
            if (capture != null) Marshal.ReleaseComObject(capture);
            if (client != null) Marshal.ReleaseComObject(client);
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
            if (propVariant != IntPtr.Zero) Marshal.FreeHGlobal(propVariant);
            if (activationBlob != IntPtr.Zero) Marshal.FreeHGlobal(activationBlob);
        }
    }

    private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler
    {
        public readonly ManualResetEventSlim Done = new(false);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) => Done.Set();
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
