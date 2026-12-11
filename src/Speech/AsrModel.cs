using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using GHelper.Linux.Helpers;

namespace GHelper.Linux.Speech;

/// <summary>
/// Speech-to-text files, downloaded on demand from the sherpa-onnx GitHub releases:
/// the engine libraries, the Parakeet TDT 110M English model (CC-BY-4.0, NVIDIA)
/// and the Silero voice detector. Each download is checked against its SHA-256.
/// </summary>
internal static class AsrModel
{
    private const string Release = "https://github.com/k2-fsa/sherpa-onnx/releases/download/";
    private const string LibName = "sherpa-onnx-v2.0.3-linux-x64-shared-no-tts-lib";
    private const string ModelName = "sherpa-onnx-nemo-parakeet_tdt_transducer_110m-en-36000-int8";
    private const string VadName = "silero_vad.onnx";

    private record struct Download(string Url, string Sha256, long Size);

    private static readonly Download[] Downloads =
    [
        new(Release + "v2.0.3/" + LibName + ".tar.bz2", "7e8dcc277dfab8efdb4a3461df46983fa565a95313732ecb4ae1682f0b3ff58d", 9_754_798),
        new(Release + "asr-models/" + ModelName + ".tar.bz2", "f628312e9fdf8686374cb01a69425c41732529d540860311f16f37cbc32cfe9b", 108_035_095),
        new(Release + "asr-models/" + VadName, "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6", 643_854),
    ];

    private static readonly object Lock = new();
    private static CancellationTokenSource? _download;

    /// <summary>Download size in MB, for the UI.</summary>
    internal static int SizeMb => (int)Math.Round(Downloads.Sum(d => d.Size) / 1_000_000.0);

    /// <summary>The libraries exist for x86-64 only.</summary>
    internal static bool Supported => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    internal static string Root => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data
            ? data
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"),
        "ghelper", "asr");

    internal static string EngineLibrary => Path.Combine(Root, LibName, "lib", "libsherpa-onnx-c-api.so");
    internal static string ModelFile(string name) => Path.Combine(Root, ModelName, name);
    internal static string VadModel => Path.Combine(Root, VadName);

    internal static bool Installed =>
        File.Exists(EngineLibrary) && File.Exists(ModelFile("encoder.int8.onnx"))
        && File.Exists(ModelFile("tokens.txt")) && File.Exists(VadModel);

    /// <summary>Download progress 0..1, or null when no download runs.</summary>
    internal static double? Progress { get; private set; }

    /// <summary>Why the last download failed, or null.</summary>
    internal static string? Error { get; private set; }

    /// <summary>Raised on any thread when <see cref="Progress"/>, <see cref="Error"/> or the files change.</summary>
    internal static event Action? Changed;

    internal static void StartDownload()
    {
        CancellationTokenSource cts;
        lock (Lock)
        {
            if (_download != null)
                return;
            _download = cts = new CancellationTokenSource();
        }
        Error = null;
        Progress = 0;
        Changed?.Invoke();
        Task.Run(async () =>
        {
            try
            {
                await DownloadAll(cts.Token);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("ASR download failed", ex);
                Error = ex.Message;
                DeleteFiles();
            }
            finally
            {
                lock (Lock)
                    _download = null;
                Progress = null;
                Changed?.Invoke();
            }
        });
    }

    internal static void Delete()
    {
        DeleteFiles();
        Changed?.Invoke();
    }

    private static void DeleteFiles()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("ASR delete failed", ex);
        }
    }

    private static async Task DownloadAll(CancellationToken ct)
    {
        Directory.CreateDirectory(Root);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        long total = Downloads.Sum(d => d.Size);
        long done = 0;
        foreach (var d in Downloads)
        {
            string name = Path.GetFileName(new Uri(d.Url).LocalPath);
            string part = Path.Combine(Root, name + ".part");
            using (var response = await http.GetAsync(d.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var file = File.Create(part);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    sha.AppendData(buffer, 0, n);
                    done += n;
                    double progress = Math.Min(1.0, (double)done / total);
                    if ((int)(progress * 100) == (int)(Progress.GetValueOrDefault() * 100))
                        continue;
                    Progress = progress;
                    Changed?.Invoke();
                }
                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != d.Sha256)
                    throw new InvalidDataException($"{name}: SHA-256 does not match");
            }

            if (name.EndsWith(".tar.bz2", StringComparison.Ordinal))
            {
                Extract(part);
                File.Delete(part);
            }
            else
            {
                File.Move(part, Path.Combine(Root, name), overwrite: true);
            }
        }
    }

    private static void Extract(string archive)
    {
        using var tar = Process.Start(new ProcessStartInfo("tar", ["-xjf", archive, "-C", Root])
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("tar did not start");
        string err = tar.StandardError.ReadToEnd();
        tar.WaitForExit();
        if (tar.ExitCode != 0)
            throw new InvalidOperationException("tar: " + err.Trim());
    }
}
