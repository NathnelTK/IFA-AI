using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using Microsoft.Extensions.Options;

namespace IFA.Infrastructure.Services;

public sealed class LocalWhisperOptions
{
    public bool Enabled { get; set; }
    public string FfmpegPath { get; set; } = "";
    public string WhisperPath { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 600;
}

public sealed record VideoCaptionDraft(string TranscriptText, string WebVtt, string Language);
public sealed class VideoTranscriptionException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

public interface ILocalVideoTranscriber
{
    Task<VideoCaptionDraft> TranscribeAsync(Asset asset, CancellationToken ct);
}

public sealed class LocalVideoTranscriber(IObjectStorageService storage, IOptions<LocalWhisperOptions> settings) : ILocalVideoTranscriber
{
    public const string JobKind = "TranscribeVideo";
    public const string CaptionKind = "WhisperWebVtt";
    public const long MaxVideoBytes = 250L * 1024 * 1024;
    public const int MaxCaptionBytes = 1024 * 1024;
    private const int MaxSeconds = 30 * 60;
    private const int BytesPerSecond = 16000 * 2;

    public static string DownloadUrl(Guid assetId) => $"/api/assets/{assetId}/download";
    public static string CaptionUrl(Guid assetId, Guid derivativeId) => $"/api/assets/{assetId}/captions/{derivativeId}.vtt";
    public static bool TryMediaUrl(string? url, out Guid assetId, out Guid? derivativeId)
    {
        assetId = default;
        derivativeId = null;
        var parts = url?.Trim().Split('/');
        if (parts is ["", "api", "assets", var raw, "download"]) return Guid.TryParseExact(raw, "D", out assetId);
        if (parts is ["", "api", "assets", var video, "captions", var vtt] && vtt.EndsWith(".vtt", StringComparison.Ordinal)
            && Guid.TryParseExact(video, "D", out assetId) && Guid.TryParseExact(vtt[..^4], "D", out var caption))
        { derivativeId = caption; return true; }
        return false;
    }
    public static bool IsScannedVideo(Asset asset) => asset.Status == AssetStatus.Clean && asset.Purpose == "CourseMaterial"
        && asset.ContentType is "video/mp4" or "video/webm" && asset.ScannedAt.HasValue && !string.IsNullOrWhiteSpace(asset.CleanStorageKey)
        && asset.VerifiedSha256?.Length == 64 && asset.VerifiedSha256.Equals(asset.ExpectedSha256, StringComparison.OrdinalIgnoreCase);

    public async Task<VideoCaptionDraft> TranscribeAsync(Asset asset, CancellationToken ct)
    {
        if (!IsScannedVideo(asset)) throw new VideoTranscriptionException("video_not_clean", "Select a scanned MP4 or WebM upload.");
        if (asset.SizeBytes is <= 0 or > MaxVideoBytes) throw new VideoTranscriptionException("video_too_large", "Local transcription accepts videos up to 250 MiB.");
        var options = settings.Value;
        if (!options.Enabled || !LocalFile(options.FfmpegPath) || !LocalFile(options.WhisperPath) || !LocalFile(options.ModelPath))
            throw new VideoTranscriptionException("whisper_not_configured", "Local transcription is unavailable. Configure FFmpeg, whisper-cli and a local Whisper model on the asset worker.");

        var dir = Directory.CreateTempSubdirectory("ifa-whisper-");
        try
        {
            var input = Path.Combine(dir.FullName, "input");
            await using (var source = await storage.OpenReadAsync(asset.CleanStorageKey!, ct))
            await using (var file = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int count;
                while ((count = await source.ReadAsync(buffer, ct)) != 0)
                {
                    if (file.Position + count > asset.SizeBytes) throw IntegrityError();
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), ct);
                }
                if (file.Position != asset.SizeBytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.VerifiedSha256, StringComparison.OrdinalIgnoreCase))
                    throw IntegrityError();
            }

            // Force a container demuxer, never a playlist/URL. MOV external data references stay disabled.
            var mp4 = asset.ContentType == "video/mp4";
            string[] ffmpeg = ["-nostdin", "-v", "error", "-max_alloc", "67108864", "-filter_threads", "1", "-threads", "1", "-protocol_whitelist", "file",
                "-format_whitelist", "mov,matroska,webm", "-f", mp4 ? "mov" : "matroska", .. (mp4 ? new[] { "-enable_drefs", "0", "-use_absolute_path", "0" } : Array.Empty<string>()),
                "-i", "input", "-map", "0:a:0", "-vn", "-sn", "-dn", "-map_metadata", "-1", "-t", (MaxSeconds + 1).ToString(CultureInfo.InvariantCulture),
                "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-fs", (BytesPerSecond * (MaxSeconds + 2)).ToString(CultureInfo.InvariantCulture), "audio.wav"];
            await RunAsync(options.FfmpegPath, ffmpeg, dir.FullName, "FFmpeg could not decode an audio track from this MP4 or WebM.", ct);
            var durationMs = AudioDurationMs(Path.Combine(dir.FullName, "audio.wav"));
            await RunAsync(options.WhisperPath, ["-m", options.ModelPath, "-f", "audio.wav", "-t", "2", "-ng", "-l", "auto", "-np", "-oj", "-of", "captions"],
                dir.FullName, "Offline Whisper could not transcribe the audio. Check the worker's whisper-cli and compatible model.", ct);
            var output = new FileInfo(Path.Combine(dir.FullName, "captions.json"));
            if (!output.Exists || output.Length is <= 0 or > 4 * 1024 * 1024) throw InvalidOutput();
            var json = await File.ReadAllBytesAsync(output.FullName, ct);
            return ParseSegments(json, durationMs);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static bool LocalFile(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal) && File.Exists(path);

    private static VideoTranscriptionException IntegrityError() => new("video_integrity", "The stored video no longer matches the scanned upload. Upload it again.");
    private static VideoTranscriptionException InvalidOutput() => new("whisper_output_invalid", "Whisper returned no usable timed speech or exceeded the caption limits. Supply your own transcript or WebVTT instead.");

    private static async Task RunAsync(string program, string[] args, string dir, string failure, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment.Clear(); // Media tools do not need the worker's storage credentials, tokens or proxy settings.
        if (OperatingSystem.IsWindows()) start.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
        start.Environment["HOME"] = start.Environment["TEMP"] = start.Environment["TMP"] = start.Environment["TMPDIR"] = dir;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception) { throw new VideoTranscriptionException("whisper_not_configured", "The worker cannot start the configured local executable. Check its path and execute permissions."); }
        try
        {
            // Do not buffer or log native output: it may contain private speech or file data.
            await Task.WhenAll(process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct), process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, ct), process.WaitForExitAsync(ct)).WaitAsync(ct);
            if (process.ExitCode != 0) throw new VideoTranscriptionException("video_tool_failed", failure);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    private static int AudioDurationMs(string file)
    {
        using var stream = File.OpenRead(file);
        using var reader = new BinaryReader(stream);
        stream.Position = 12; // FFmpeg's RIFF/WAVE output: skip ancillary chunks, count just PCM samples.
        while (stream.Position + 8 <= stream.Length)
        {
            var kind = reader.ReadUInt32();
            var bytes = reader.ReadUInt32();
            if (bytes > stream.Length - stream.Position) break;
            if (kind == 0x61746164 && bytes > 0) // "data"
            {
                if (bytes > MaxSeconds * BytesPerSecond) throw new VideoTranscriptionException("video_too_long", "Local transcription accepts up to 30 minutes of audio. Split the video or provide your own text.");
                return (int)(bytes * 1000L / BytesPerSecond);
            }
            stream.Position += bytes + (bytes & 1L);
        }
        throw new VideoTranscriptionException("video_no_audio", "This video has no decodable audio track.");
    }

    internal static VideoCaptionDraft ParseSegments(byte[] json, int durationMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var language = doc.RootElement.GetProperty("result").GetProperty("language").GetString();
            if (language is null || language.Length is < 2 or > 16 || !language.All(c => char.IsAsciiLetter(c) || c == '-')) throw InvalidOutput();
            var cues = doc.RootElement.GetProperty("transcription");
            if (cues.GetArrayLength() is < 1 or > 4096) throw InvalidOutput();
            var text = new StringBuilder();
            var vtt = new StringBuilder("WEBVTT\n\n");
            var previousStart = 0;
            foreach (var cue in cues.EnumerateArray())
            {
                var offsets = cue.GetProperty("offsets");
                var start = offsets.GetProperty("from").GetInt32();
                var end = Math.Min(offsets.GetProperty("to").GetInt32(), durationMs);
                var words = string.Join(' ', (cue.GetProperty("text").GetString() ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (words.Length == 0) continue;
                if (start < previousStart || end <= start || words.Any(char.IsControl)) throw InvalidOutput();
                previousStart = start;
                var from = TimeSpan.FromMilliseconds(start);
                text.Append(CultureInfo.InvariantCulture, $"[{(int)from.TotalMinutes:00}:{from.Seconds:00}] {words}\n");
                var escaped = words.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
                vtt.Append(CultureInfo.InvariantCulture, $"{from:hh\\:mm\\:ss\\.fff} --> {TimeSpan.FromMilliseconds(end):hh\\:mm\\:ss\\.fff}\n{escaped}\n\n");
                if (text.Length > 100000 || vtt.Length > MaxCaptionBytes) throw InvalidOutput();
            }
            if (text.Length == 0 || Encoding.UTF8.GetByteCount(vtt.ToString()) > MaxCaptionBytes) throw InvalidOutput();
            return new(text.ToString().TrimEnd(), vtt.ToString(), language);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException || e is InvalidOperationException and not VideoTranscriptionException)
        { throw InvalidOutput(); }
    }
}
