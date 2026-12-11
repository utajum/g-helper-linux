using System.Runtime.InteropServices;

namespace GHelper.Linux.Speech;

/// <summary>
/// The Parakeet recognizer and the Silero voice detector, through the sherpa-onnx
/// C API (v2.0.3, downloaded by <see cref="AsrModel"/>). Not thread-safe: one
/// caller at a time.
/// </summary>
internal sealed unsafe class SpeechEngine : IDisposable
{
    internal const int SampleRate = 16000;

    // Config structs of c-api.h v2.0.3, only the fields set here at their offsetof().
    // Zero fields take the C API defaults.
    [StructLayout(LayoutKind.Explicit, Size = 624)]
    private struct RecognizerConfig
    {
        [FieldOffset(8)] public IntPtr Encoder;
        [FieldOffset(16)] public IntPtr Decoder;
        [FieldOffset(24)] public IntPtr Joiner;
        [FieldOffset(104)] public IntPtr Tokens;
        [FieldOffset(112)] public int NumThreads;
        [FieldOffset(128)] public IntPtr ModelType;
    }

    [StructLayout(LayoutKind.Explicit, Size = 88)]
    private struct VadConfig
    {
        [FieldOffset(0)] public IntPtr Model;
        [FieldOffset(8)] public float Threshold;
        [FieldOffset(12)] public float MinSilence;
        [FieldOffset(16)] public float MinSpeech;
        [FieldOffset(20)] public int WindowSize;
        [FieldOffset(24)] public float MaxSpeech;
        [FieldOffset(32)] public int SampleRate;
        [FieldOffset(36)] public int NumThreads;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct SpeechSegment
    {
        [FieldOffset(0)] public long Start;
        [FieldOffset(8)] public float* Samples;
        [FieldOffset(16)] public int Count;
    }

    private readonly IntPtr _lib;
    private readonly IntPtr _recognizer;
    private readonly IntPtr _vad;

    private readonly delegate* unmanaged<IntPtr, void> _destroyRecognizer;
    private readonly delegate* unmanaged<IntPtr, IntPtr> _createStream;
    private readonly delegate* unmanaged<IntPtr, void> _destroyStream;
    private readonly delegate* unmanaged<IntPtr, int, float*, int, void> _acceptWaveform;
    private readonly delegate* unmanaged<IntPtr, IntPtr, void> _decode;
    private readonly delegate* unmanaged<IntPtr, IntPtr> _getResult;
    private readonly delegate* unmanaged<IntPtr, void> _destroyResult;
    private readonly delegate* unmanaged<IntPtr, void> _destroyVad;
    private readonly delegate* unmanaged<IntPtr, float*, int, void> _vadAccept;
    private readonly delegate* unmanaged<IntPtr, int> _vadEmpty;
    private readonly delegate* unmanaged<IntPtr, int> _vadDetected;
    private readonly delegate* unmanaged<IntPtr, SpeechSegment*> _vadFront;
    private readonly delegate* unmanaged<IntPtr, void> _vadPop;
    private readonly delegate* unmanaged<IntPtr, void> _vadFlush;
    private readonly delegate* unmanaged<IntPtr, void> _vadReset;
    private readonly delegate* unmanaged<SpeechSegment*, void> _destroySegment;

    /// <summary>Loads the engine from the files of <see cref="AsrModel"/>. Throws when it cannot.</summary>
    internal SpeechEngine()
    {
        _lib = NativeLibrary.Load(AsrModel.EngineLibrary);
        var createRecognizer = (delegate* unmanaged<RecognizerConfig*, IntPtr>)Export("SherpaOnnxCreateOfflineRecognizer");
        var createVad = (delegate* unmanaged<VadConfig*, float, IntPtr>)Export("SherpaOnnxCreateVoiceActivityDetector");
        _destroyRecognizer = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxDestroyOfflineRecognizer");
        _createStream = (delegate* unmanaged<IntPtr, IntPtr>)Export("SherpaOnnxCreateOfflineStream");
        _destroyStream = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxDestroyOfflineStream");
        _acceptWaveform = (delegate* unmanaged<IntPtr, int, float*, int, void>)Export("SherpaOnnxAcceptWaveformOffline");
        _decode = (delegate* unmanaged<IntPtr, IntPtr, void>)Export("SherpaOnnxDecodeOfflineStream");
        _getResult = (delegate* unmanaged<IntPtr, IntPtr>)Export("SherpaOnnxGetOfflineStreamResult");
        _destroyResult = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxDestroyOfflineRecognizerResult");
        _destroyVad = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxDestroyVoiceActivityDetector");
        _vadAccept = (delegate* unmanaged<IntPtr, float*, int, void>)Export("SherpaOnnxVoiceActivityDetectorAcceptWaveform");
        _vadEmpty = (delegate* unmanaged<IntPtr, int>)Export("SherpaOnnxVoiceActivityDetectorEmpty");
        _vadDetected = (delegate* unmanaged<IntPtr, int>)Export("SherpaOnnxVoiceActivityDetectorDetected");
        _vadFront = (delegate* unmanaged<IntPtr, SpeechSegment*>)Export("SherpaOnnxVoiceActivityDetectorFront");
        _vadPop = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxVoiceActivityDetectorPop");
        _vadFlush = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxVoiceActivityDetectorFlush");
        _vadReset = (delegate* unmanaged<IntPtr, void>)Export("SherpaOnnxVoiceActivityDetectorReset");
        _destroySegment = (delegate* unmanaged<SpeechSegment*, void>)Export("SherpaOnnxDestroySpeechSegment");

        var strings = new List<IntPtr>();
        IntPtr Utf8(string s)
        {
            var p = Marshal.StringToCoTaskMemUTF8(s);
            strings.Add(p);
            return p;
        }
        try
        {
            var rc = new RecognizerConfig
            {
                Encoder = Utf8(AsrModel.ModelFile("encoder.int8.onnx")),
                Decoder = Utf8(AsrModel.ModelFile("decoder.int8.onnx")),
                Joiner = Utf8(AsrModel.ModelFile("joiner.int8.onnx")),
                Tokens = Utf8(AsrModel.ModelFile("tokens.txt")),
                NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                ModelType = Utf8("nemo_transducer"),
            };
            _recognizer = createRecognizer(&rc);
            if (_recognizer == IntPtr.Zero)
                throw new InvalidOperationException("recognizer did not load");

            // A pause of 0.4 s ends a phrase; a phrase longer than 12 s is cut.
            var vc = new VadConfig
            {
                Model = Utf8(AsrModel.VadModel),
                Threshold = 0.5f,
                MinSilence = 0.4f,
                MinSpeech = 0.25f,
                WindowSize = 512,
                MaxSpeech = 12f,
                SampleRate = SampleRate,
                NumThreads = 1,
            };
            _vad = createVad(&vc, 60f);
            if (_vad == IntPtr.Zero)
                throw new InvalidOperationException("voice detector did not load");
        }
        finally
        {
            foreach (var p in strings)
                Marshal.FreeCoTaskMem(p);
        }
    }

    private IntPtr Export(string name) => NativeLibrary.GetExport(_lib, name);

    /// <summary>Text of 16 kHz mono samples, trimmed.</summary>
    internal string Decode(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
            return "";
        IntPtr stream = _createStream(_recognizer);
        try
        {
            fixed (float* p = samples)
                _acceptWaveform(stream, SampleRate, p, samples.Length);
            _decode(_recognizer, stream);
            IntPtr result = _getResult(stream);
            try
            {
                return Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(result))?.Trim() ?? "";
            }
            finally { _destroyResult(result); }
        }
        finally { _destroyStream(stream); }
    }

    /// <summary>True while the detector hears speech.</summary>
    internal bool Speaking => _vadDetected(_vad) != 0;

    internal void AcceptAudio(ReadOnlySpan<float> samples)
    {
        fixed (float* p = samples)
            _vadAccept(_vad, p, samples.Length);
    }

    /// <summary>Next finished phrase: its first sample index since the last reset, and its samples.</summary>
    internal bool TryPopPhrase(out long start, out float[] samples)
    {
        start = 0;
        samples = [];
        if (_vadEmpty(_vad) != 0)
            return false;
        SpeechSegment* seg = _vadFront(_vad);
        try
        {
            start = seg->Start;
            samples = new ReadOnlySpan<float>(seg->Samples, seg->Count).ToArray();
        }
        finally
        {
            _destroySegment(seg);
            _vadPop(_vad);
        }
        return true;
    }

    /// <summary>Ends the open phrase, so <see cref="TryPopPhrase"/> returns it.</summary>
    internal void Flush() => _vadFlush(_vad);

    internal void Reset() => _vadReset(_vad);

    public void Dispose()
    {
        if (_vad != IntPtr.Zero)
            _destroyVad(_vad);
        if (_recognizer != IntPtr.Zero)
            _destroyRecognizer(_recognizer);
    }
}
