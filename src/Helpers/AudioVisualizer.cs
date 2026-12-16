using System.Diagnostics;
using System.Numerics;

namespace GHelper.Linux.Helpers;

/// <summary>
/// The spectrum of the default audio output, for music-driven lighting. It
/// records the monitor of the default output with pw-record (or parec). Each
/// block gives the subscribers the FFT magnitude of its first millisecond
/// (48 samples at 48 kHz, zero-padded to 64).
/// </summary>
public class AudioVisualizer
{
    public static readonly AudioVisualizer Shared = new();

    private const int Rate = 48000;
    private const int BlockSamples = Rate / 100;   // 10 ms reads
    private const int WindowSamples = Rate / 1000;  // the first millisecond of a block

    private readonly HashSet<Action<double[]>> subscribers = new();
    private volatile Action<double[]>[] subscriberSnapshot = Array.Empty<Action<double[]>>();
    private readonly object _lock = new();
    private Process? capture;
    private volatile bool _running;

    public bool Subscribe(Action<double[]> handler)
    {
        lock (_lock)
        {
            if (subscribers.Contains(handler))
                return true;
            if (!StartCapture())
                return false;
            subscribers.Add(handler);
            subscriberSnapshot = subscribers.ToArray();
            return true;
        }
    }

    public void Unsubscribe(Action<double[]> handler)
    {
        lock (_lock)
        {
            if (!subscribers.Remove(handler))
                return;
            subscriberSnapshot = subscribers.ToArray();
            if (subscribers.Count == 0)
                StopCapture();
        }
    }

    // pw-record follows the default output when it changes.
    // parec stays on the output that was the default at start; it covers PulseAudio.
    private static IEnumerable<ProcessStartInfo> Recorders()
    {
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (runtime != null && File.Exists(Path.Combine(runtime, "pipewire-0")))
        {
            var pw = new ProcessStartInfo("pw-record");
            foreach (var a in new[] { "-P", "{ stream.capture.sink=true }", "--format", "f32", "--channels", "1", "--rate", $"{Rate}", "-" })
                pw.ArgumentList.Add(a);
            yield return pw;
        }

        var parec = new ProcessStartInfo("parec");
        foreach (var a in new[] { "--raw", "--format=float32le", "--channels=1", $"--rate={Rate}", "--latency-msec=10", "--device=@DEFAULT_MONITOR@" })
            parec.ArgumentList.Add(a);
        yield return parec;
    }

    // Tests run the music lighting without recording.
    private static readonly bool TestRun = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GHELPER_TEST_ROOT"));

    private bool StartCapture()
    {
        if (_running)
            return true;
        if (TestRun)
        {
            _running = true;
            return true;
        }
        foreach (var psi in Recorders())
        {
            try
            {
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var p = Process.Start(psi);
                if (p == null)
                    continue;
                p.ErrorDataReceived += (_, _) => { };
                p.BeginErrorReadLine();
                capture = p;
                _running = true;
                new Thread(() => ReadLoop(p)) { IsBackground = true, Name = "audio-visualizer" }.Start();
                Logger.WriteLine($"AudioVisualizer: recording the default output with {psi.FileName}");
                return true;
            }
            catch (Exception ex)
            {
                Logger.WriteLine($"AudioVisualizer: {psi.FileName}: {ex.Message}");
            }
        }
        Logger.WriteLine("AudioVisualizer: no recorder (parec or pw-record)");
        return false;
    }

    private void StopCapture()
    {
        _running = false;
        try
        {
            if (capture is { HasExited: false })
                capture.Kill();
            capture?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("AudioVisualizer: stop failed: " + ex.Message);
        }
        capture = null;
    }

    private void ReadLoop(Process p)
    {
        var stream = p.StandardOutput.BaseStream;
        var block = new byte[BlockSamples * sizeof(float)];
        var samples = new double[WindowSamples];
        try
        {
            while (_running && capture == p)
            {
                int read = 0;
                while (read < block.Length)
                {
                    int n = stream.Read(block, read, block.Length - read);
                    if (n <= 0)
                        return;
                    read += n;
                }
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToSingle(block, i * sizeof(float));
                var mag = Magnitude(samples);
                foreach (var sub in subscriberSnapshot)
                {
                    try
                    { sub(mag); }
                    catch (Exception ex) { Logger.WriteLine("AudioVisualizer: subscriber threw: " + ex.Message); }
                }
            }
        }
        catch (Exception ex)
        {
            if (_running)
                Logger.WriteLine("AudioVisualizer: read failed: " + ex.Message);
        }
        finally
        {
            // The recorder ended: the next Subscribe starts a new one.
            lock (_lock)
            {
                if (capture == p)
                {
                    _running = false;
                    capture = null;
                }
            }
        }
    }

    /// <summary>
    /// Zero-pads to a power of two and returns the one-sided magnitude: DC
    /// over N, the other bins twice over N (FftSharp's FFT.Magnitude).
    /// </summary>
    internal static double[] Magnitude(double[] samples)
    {
        int n = 1;
        while (n < samples.Length)
            n <<= 1;
        var x = new Complex[n];
        for (int i = 0; i < samples.Length; i++)
            x[i] = samples[i];
        Fft(x);
        var mag = new double[n / 2 + 1];
        mag[0] = x[0].Magnitude / n;
        for (int i = 1; i < mag.Length; i++)
            mag[i] = 2 * x[i].Magnitude / n;
        return mag;
    }

    // In-place radix-2 FFT; the length is a power of two.
    private static void Fft(Complex[] x)
    {
        int n = x.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                (x[i], x[j]) = (x[j], x[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var w = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                Complex wk = 1;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = x[i + k];
                    var v = x[i + k + len / 2] * wk;
                    x[i + k] = u + v;
                    x[i + k + len / 2] = u - v;
                    wk *= w;
                }
            }
        }
    }
}

/// <summary>Envelope and hue state for audio-driven lighting, one instance per device.</summary>
public class AudioLevels
{
    public const int Bands = 8;

    public double[] Bars { get; } = new double[Bands];
    public double Scale { get; private set; } = 1;
    public double Brightness { get; private set; }

    private readonly List<double> maxes = new();
    private readonly double decay = AppConfig.Get("audio_decay", 70) / 100.0;
    public double DecayMultiplier { get; init; } = 1;
    private long lastPresent;
    private double peak;
    private double envelope;
    private double smoothedHue;

    public void Reset()
    {
        maxes.Clear();
        lastPresent = 0;
        envelope = 0;
        smoothedHue = 0;
    }

    public bool Update(double[] fftMag) => Update(fftMag, DateTimeOffset.Now.ToUnixTimeMilliseconds());

    internal bool Update(double[] fftMag, long now)
    {
        if (Math.Abs(now - lastPresent) < 50)
            return false;
        lastPresent = now;

        if (fftMag.Length < Bands)
            return false;

        peak = 0;
        for (int i = 0; i < Bands; i++)
        {
            Bars[i] = Math.Sqrt(fftMag[i] * 10000);
            if (Bars[i] > peak)
                peak = Bars[i];
        }

        maxes.Add(peak);
        if (maxes.Count > 100)
            maxes.RemoveAt(0);
        Scale = Math.Max(1, maxes.OrderByDescending(x => x).ElementAt(maxes.Count / 10));

        envelope = Math.Max(envelope * decay * DecayMultiplier, peak);
        double brightness = Math.Min(1.0, envelope / Scale);
        Brightness = brightness * brightness * brightness;
        return true;
    }

    public System.Drawing.Color DominantColor(System.Drawing.Color baseColor)
    {
        int dominant = 1;
        double dominantWeighted = Bars[1];
        for (int i = 2; i < Bands; i++)
        {
            double w = Bars[i] * (1 + (i - 1) * 0.15);
            if (w > dominantWeighted)
            {
                dominantWeighted = w;
                dominant = i;
            }
        }

        if (peak > Scale * 0.3)
        {
            var b = Avalonia.Media.Color.FromRgb(baseColor.R, baseColor.G, baseColor.B);
            double baseHue = ColorUtils.HSV.ToHSV(b).Hue;
            double targetHue = (baseHue + (dominant - 1) / (double)(Bands - 2) * (2.0 / 3.0)) % 1.0;
            smoothedHue = smoothedHue * 0.6 + targetHue * 0.4;
        }

        var c = new ColorUtils.HSV { Hue = smoothedHue, Saturation = 1.0, Value = Brightness }.ToRGB();
        return System.Drawing.Color.FromArgb(c.R, c.G, c.B);
    }
}
