using System.Text;
using System.Text.Json;
using IFA.Domain.Entities;
using IFA.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IFA.Infrastructure.Services;

public sealed partial class AssetProcessingBackgroundService
{
    private static bool IsLessonMedia(Asset asset) => asset.Purpose.Equals("CourseMaterial", StringComparison.OrdinalIgnoreCase)
        && asset.ContentType is "video/mp4" or "video/webm" or "text/vtt";

    private async Task<string> StageVideoMediaAsync(Asset asset, CancellationToken ct)
    {
        // A presigned PUT may still be usable. Scan and promote the same worker-only object, not a mutable upload key.
        var key = $"quarantine/scan/{asset.WorkspaceId:N}/{asset.Id:N}";
        var metadata = await _storage.GetMetadataAsync(key, ct);
        if (metadata == null)
        {
            await _storage.PromoteAsync(asset.QuarantineStorageKey, key, ct);
            metadata = await _storage.GetMetadataAsync(key, ct);
        }
        var cap = asset.ContentType == "text/vtt" ? LocalVideoTranscriber.MaxCaptionBytes : LocalVideoTranscriber.MaxVideoBytes;
        if (metadata == null || metadata.SizeBytes != asset.SizeBytes || metadata.SizeBytes > cap || metadata.SizeBytes < 6 || metadata.ContentType != asset.ContentType)
        {
            await _storage.DeleteAsync(key, ct);
            throw new InvalidOperationException("The uploaded media size or type did not match the upload session or exceeded its limit.");
        }
        var header = new byte[(int)Math.Min(16, metadata.SizeBytes)];
        await using (var source = await _storage.OpenReadAsync(key, ct)) await source.ReadExactlyAsync(header, ct);
        if (!HasMediaHeader(header, asset.ContentType))
        {
            await _storage.DeleteAsync(key, ct);
            throw new InvalidOperationException("The uploaded media does not have the selected MP4, WebM or WebVTT format.");
        }
        return key;
    }

    internal static bool HasMediaHeader(ReadOnlySpan<byte> prefix, string contentType)
    {
        if (contentType == "video/mp4") return prefix.Length >= 8 && prefix.Slice(4, 4).SequenceEqual("ftyp"u8);
        if (contentType == "video/webm") return prefix.StartsWith((ReadOnlySpan<byte>)[0x1a, 0x45, 0xdf, 0xa3]);
        if (prefix.StartsWith(Encoding.UTF8.Preamble)) prefix = prefix[3..];
        return contentType == "text/vtt" && prefix.StartsWith("WEBVTT"u8) && (prefix.Length == 6 || prefix[6] is 9 or 10 or 13 or 32);
    }

    private async Task TranscribeAsync(IServiceProvider services, ApplicationDbContext db, AssetProcessingJob job, Asset asset, AssetLease lease, CancellationToken leaseToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(leaseToken);
        budget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(services.GetRequiredService<IOptions<LocalWhisperOptions>>().Value.TimeoutSeconds, 5, 900)));
        var ct = budget.Token;
        try
        {
            var draft = await services.GetRequiredService<ILocalVideoTranscriber>().TranscribeAsync(asset, ct);
            var derivative = new AssetDerivative { AssetId = asset.Id, Kind = LocalVideoTranscriber.CaptionKind, ContentType = "text/vtt", CreatedAt = UtcNow(),
                MetadataJson = JsonSerializer.Serialize(new { draft.TranscriptText, draft.Language }, JsonSerializerOptions.Web) };
            derivative.StorageKey = $"derived/{asset.WorkspaceId:N}/{asset.Id:N}/{derivative.Id:N}.vtt";
            await using var captions = new MemoryStream(Encoding.UTF8.GetBytes(draft.WebVtt));
            derivative.SizeBytes = captions.Length;

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Fence the immutable result before writing it. A revoked/reclaimed lease must not publish a stale preview.
            var now = UtcNow();
            if (await db.AssetProcessingJobs.Where(j => j.Id == job.Id && j.State == "Running" && j.LeaseToken == lease.Token)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.UpdatedAt, now), ct) != 1) return;
            await db.Entry(asset).ReloadAsync(ct);
            if (!LocalVideoTranscriber.IsScannedVideo(asset)) throw new VideoTranscriptionException("video_not_clean", "The video is no longer available as a scanned upload.");
            await _storage.PutAsync(derivative.StorageKey, captions, derivative.ContentType, ct);
            db.AssetDerivatives.Add(derivative);
            job.State = "Succeeded";
            job.CompletedAt = now;
            job.UpdatedAt = now;
            ClearLease(job);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !leaseToken.IsCancellationRequested)
        { throw new VideoTranscriptionException("video_timeout", "Local transcription timed out. Try a shorter video or provide your own transcript and WebVTT."); }
    }
}
