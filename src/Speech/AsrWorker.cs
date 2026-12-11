using System.Diagnostics;
using System.Text;

namespace GHelper.Linux.Speech;

/// <summary>
/// "ghelper --asr-worker": keeps the speech model loaded in its own process, so the
/// app's memory stays small and an engine crash cannot stop the app. It talks
/// <see cref="AsrProtocol"/> on stdin and stdout.
/// </summary>
internal static class AsrWorker
{
    private static readonly object OutLock = new();

    internal static int Run()
    {
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        void Emit(AsrProtocol.Kind kind, string text = "")
        {
            lock (OutLock)
                stdout.WriteLine(AsrProtocol.Encode(kind, text));
        }

        SpeechEngine engine;
        try
        {
            engine = new SpeechEngine();
        }
        catch (Exception ex)
        {
            Emit(AsrProtocol.Kind.Error, ex.Message);
            return 1;
        }

        Emit(AsrProtocol.Kind.Ready);
        using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        Session? session = null;
        string? line;
        while ((line = stdin.ReadLine()) != null && line != AsrProtocol.Quit)
        {
            if (line == AsrProtocol.Start)
            {
                session?.Stop();
                session = new Session(engine, Emit);
                if (!session.Start())
                    session = null;
            }
            else if (line == AsrProtocol.Stop)
            {
                session?.Stop();
                session = null;
                Emit(AsrProtocol.Kind.Done);
            }
        }
        session?.Stop();
        engine.Dispose();
        return 0;
    }

    /// <summary>One hold of the key: records, cuts phrases at pauses, sends their text.</summary>
    private sealed class Session(SpeechEngine engine, Action<AsrProtocol.Kind, string> emit)
    {
        private const int Chunk = 512;
        // Silence before speech that is kept (0.5 s), and the most a preview decodes (12 s),
        // so an unlimited hold keeps memory and decode time small.
        private const int PreRoll = SpeechEngine.SampleRate / 2;
        private const int MaxPreview = SpeechEngine.SampleRate * 12;
        private static readonly long PartialEvery = Stopwatch.Frequency * 6 / 10;
        private static readonly Lazy<ProcessStartInfo?> RecorderInfo = new(Recorder);

        private Process? _recorder;
        private Thread? _reader;
        private readonly List<float> _audio = new();
        private string _lastPartial = "";
        private volatile bool _stopping;

        internal bool Start()
        {
            engine.Reset();
            var psi = RecorderInfo.Value;
            if (psi == null)
            {
                emit(AsrProtocol.Kind.Error, "no recorder (pw-record or parecord)");
                return false;
            }
            try
            {
                _recorder = Process.Start(psi);
            }
            catch (Exception ex)
            {
                emit(AsrProtocol.Kind.Error, ex.Message);
                return false;
            }
            if (_recorder == null)
                return false;
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "AsrRecorder" };
            _reader.Start();
            return true;
        }

        internal void Stop()
        {
            _stopping = true;
            try
            { _recorder?.Kill(); }
            catch (InvalidOperationException) { }
            _reader?.Join();
            _recorder?.Dispose();
            engine.Flush();
            PopPhrases();
        }

        private void ReadLoop()
        {
            var stream = _recorder!.StandardOutput.BaseStream;
            var bytes = new byte[Chunk * sizeof(float)];
            var samples = new float[Chunk];
            long lastPartial = Stopwatch.GetTimestamp();
            int filled = 0;
            int n;
            while ((n = stream.Read(bytes, filled, bytes.Length - filled)) > 0)
            {
                filled += n;
                if (filled < bytes.Length)
                    continue;
                filled = 0;
                Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
                _audio.AddRange(samples);
                engine.AcceptAudio(samples);
                PopPhrases();
                if (!engine.Speaking && _audio.Count > PreRoll)
                    _audio.RemoveRange(0, _audio.Count - PreRoll);
                if (engine.Speaking && Stopwatch.GetTimestamp() - lastPartial > PartialEvery)
                {
                    lastPartial = Stopwatch.GetTimestamp();
                    int from = Math.Max(0, _audio.Count - MaxPreview);
                    string text = engine.Decode(Louder(_audio.GetRange(from, _audio.Count - from).ToArray()));
                    if (text.Length > 0 && text != _lastPartial)
                        emit(AsrProtocol.Kind.Partial, text);
                    _lastPartial = text;
                }
            }
            // For example no microphone: the recorder ends before the key goes up.
            if (!_stopping)
                emit(AsrProtocol.Kind.Error, "the recorder stopped");
        }

        private void PopPhrases()
        {
            while (engine.TryPopPhrase(out _, out var phrase))
            {
                // The detector pops a phrase after its pause, so the next one starts here.
                _audio.Clear();
                _lastPartial = "";
                string text = engine.Decode(Louder(phrase));
                if (text.Length > 0)
                    emit(AsrProtocol.Kind.Final, text);
            }
        }

        // Quiet input decodes badly; lift the peak to 0.5, at most 10x.
        private static float[] Louder(float[] samples)
        {
            float peak = 0;
            foreach (var s in samples)
                peak = Math.Max(peak, Math.Abs(s));
            if (peak <= 0 || peak >= 0.5f)
                return samples;
            float gain = Math.Min(0.5f / peak, 10f);
            for (int i = 0; i < samples.Length; i++)
                samples[i] *= gain;
            return samples;
        }

        private static ProcessStartInfo? Recorder()
        {
            string? pw = Which("pw-record");
            var psi = pw != null && SupportsRaw(pw)
                ? new ProcessStartInfo(pw, ["--raw", "--rate", "16000", "--channels", "1", "--format", "f32", "--latency", "20ms", "-"])
                : Which("parecord") is { } pa
                    ? new ProcessStartInfo(pa, ["--raw", "--format=float32le", "--rate=16000", "--channels=1", "--latency-msec=20"])
                    : null;
            if (psi == null)
                return null;
            psi.RedirectStandardOutput = true;
            psi.UseShellExecute = false;
            return psi;
        }

        private static bool SupportsRaw(string pwRecord)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(pwRecord, "--help")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                });
                string help = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(2000);
                return help.Contains("--raw");
            }
            catch (Exception) { return false; }
        }

        private static string? Which(string name) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin")
                .Split(':', StringSplitOptions.RemoveEmptyEntries)
                .Select(dir => Path.Combine(dir, name))
                .FirstOrDefault(File.Exists);
    }
}
