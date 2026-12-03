using System.Text;
using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IFA.API.Controllers;

public partial class EducatorController
{
    public sealed class ExpectedLessonMedia
    {
        [StringLength(32)] public string? YouTubeVideoId { get; set; }
        [StringLength(2000)] public string? VideoUrl { get; set; }
        [StringLength(2000)] public string? CaptionUrl { get; set; }
        [StringLength(100000)] public string? TranscriptText { get; set; }
        [StringLength(16)] public string? TranscriptLanguage { get; set; }
        internal bool Matches(Lesson l) => (YouTubeVideoId == null || YouTubeVideoId == (l.YouTubeVideoId ?? ""))
            && (VideoUrl == null || VideoUrl == (l.VideoUrl ?? "")) && (CaptionUrl == null || CaptionUrl == (l.CaptionUrl ?? ""))
            && (TranscriptText == null || TranscriptText == l.TranscriptText) && (TranscriptLanguage == null || TranscriptLanguage == l.TranscriptLanguage);
    }

    private async Task SaveLessonMediaAsync(Course course, Lesson lesson, string? video, string? captions, CancellationToken ct)
    {
        var setVideo = video != null;
        var setCaptions = captions != null;
        video = (video ?? lesson.VideoUrl)?.Trim();
        captions = (captions ?? lesson.CaptionUrl)?.Trim();
        if (new[] { video, captions, lesson.VideoUrl, lesson.CaptionUrl }.Any(url => LocalVideoTranscriber.TryMediaUrl(url, out _, out _)))
        {
            var actor = await GetCurrentLearnerIdAsync(_context);
            var refs = await _context.AssetReferences.Where(r => r.EntityType == nameof(Lesson) && r.EntityId == lesson.Id
                && (r.Purpose == "LessonVideo" || r.Purpose == "LessonCaptions")).ToListAsync(ct);
            foreach (var (url, purpose) in new[] { (video, "LessonVideo"), (captions, "LessonCaptions") })
            {
                if (purpose == "LessonVideo" ? !setVideo : !setCaptions) continue;
                var prior = refs.SingleOrDefault(r => r.Purpose == purpose);
                if (!LocalVideoTranscriber.TryMediaUrl(url, out var id, out var derivative))
                {
                    if (prior != null) _context.Remove(prior);
                    continue;
                }
                var asset = await _context.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
                var isVideo = purpose == "LessonVideo" || derivative.HasValue;
                if (!_features.AssetUploads && url != (purpose == "LessonVideo" ? lesson.VideoUrl : lesson.CaptionUrl)
                    || asset == null || asset.WorkspaceId != course.WorkspaceId || asset.Status != AssetStatus.Clean
                    || asset.Purpose != "CourseMaterial" || string.IsNullOrWhiteSpace(asset.CleanStorageKey)
                    || (isVideo ? asset.ContentType is not ("video/mp4" or "video/webm") : asset.ContentType != "text/vtt"))
                    throw new CourseAccessException(409, "Attach a clean video or WebVTT upload from this course's workspace.");
                if (asset.OwnerAccountId != actor && !await _authorization.CanManageWorkspaceAsync(actor, asset.WorkspaceId, ct)
                    && !await HasCourseMediaReferenceAsync(course.Id, id, ct)) throw new CourseAccessException(403, "This upload is not available to this course.");
                if (derivative.HasValue && (purpose != "LessonCaptions"
                    || (url != lesson.CaptionUrl && video != LocalVideoTranscriber.DownloadUrl(id))
                    || !await _context.AssetDerivatives.AnyAsync(d => d.Id == derivative && d.AssetId == id && d.Kind == LocalVideoTranscriber.CaptionKind, ct)))
                    throw new CourseAccessException(409, "Review the generated caption track for the selected video before attaching it.");
                if (prior == null) _context.Add(new AssetReference { EntityType = nameof(Lesson), EntityId = lesson.Id, Purpose = purpose, AssetId = id, CreatedByAccountId = actor });
                else if (prior.AssetId != id) { prior.AssetId = id; prior.CreatedByAccountId = actor; }
            }
        }
        if (setVideo) lesson.VideoUrl = string.IsNullOrEmpty(video) ? null : video;
        if (setCaptions) lesson.CaptionUrl = string.IsNullOrEmpty(captions) ? null : captions;
    }

    private Task<bool> HasCourseMediaReferenceAsync(Guid courseId, Guid assetId, CancellationToken ct) =>
        _context.AssetReferences.AnyAsync(r => r.AssetId == assetId && ((r.EntityType == nameof(Course) && r.EntityId == courseId)
            || (r.EntityType == nameof(Lesson) && _context.Lessons.Any(l => l.Id == r.EntityId && l.Module!.CourseId == courseId))), ct);

    private async Task<IActionResult?> CheckVideoAsync(Guid courseId, Guid lessonId, Guid assetId, bool edit, CancellationToken ct)
    {
        if (!_features.AssetUploads) return NotFound();
        if (EducatorGuard() is { } guard) return guard;
        var actor = await GetCurrentLearnerIdAsync(_context);
        if (!await _authorization.CanManageCourseAsync(actor, courseId, ct)) return Forbid();
        if (edit && (await LoadEditableCourseAsync(courseId, ct)).error is { } error) return error;
        var lesson = await _context.Lessons.Where(l => l.Id == lessonId && l.Module!.CourseId == courseId)
            .Select(l => new { l.VideoUrl, l.Module!.Course!.WorkspaceId }).SingleOrDefaultAsync(ct);
        var asset = await _context.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct);
        if (lesson == null || asset == null || asset.WorkspaceId != lesson.WorkspaceId) return NotFound();
        if (lesson.VideoUrl != LocalVideoTranscriber.DownloadUrl(assetId) || !LocalVideoTranscriber.IsScannedVideo(asset)
            || !await HasCourseMediaReferenceAsync(courseId, assetId, ct))
            return Conflict(new { message = "Save a scanned MP4 or WebM upload on this lesson first. Linked videos are never fetched for transcription." });
        return null;
    }

    [Authorize, HttpPost("courses/{courseId:guid}/lessons/{lessonId:guid}/video/{assetId:guid}/transcription"), EnableRateLimiting("generation")]
    public async Task<IActionResult> GenerateVideoTranscription(Guid courseId, Guid lessonId, Guid assetId, [FromServices] IOptions<LocalWhisperOptions> options, CancellationToken ct)
    {
        await using var transaction = await CourseAccess.BeginMutationAsync(_context, ct);
        if (await CheckVideoAsync(courseId, lessonId, assetId, true, ct) is { } error) return error;
        if (await _context.AssetDerivatives.AnyAsync(d => d.AssetId == assetId && d.Kind == LocalVideoTranscriber.CaptionKind, ct)) return Ok(new { state = "Ready" });
        if (!options.Value.Enabled) return StatusCode(503, new { code = "whisper_not_configured", message = "Offline Whisper is not enabled on this installation. Supply your own transcript or WebVTT, or ask the operator to configure the asset worker." });
        var now = DateTime.UtcNow;
        var job = await _context.AssetProcessingJobs.SingleOrDefaultAsync(j => j.AssetId == assetId && j.Kind == LocalVideoTranscriber.JobKind, ct);
        if (job == null || job.State == "Failed" || Exhausted(job, now))
        {
            var workspace = _context.Courses.Where(c => c.Id == courseId).Select(c => c.WorkspaceId);
            if (await _context.AssetProcessingJobs.CountAsync(j => j.Kind == LocalVideoTranscriber.JobKind && j.AssetId != assetId
                && (j.State == "Queued" || (j.State == "Running" && (j.AttemptCount < j.MaxAttempts || j.LeaseExpiresAt > now)))
                && _context.Assets.Any(a => a.Id == j.AssetId && workspace.Contains(a.WorkspaceId)), ct) >= 4)
                return StatusCode(429, new { message = "Four video jobs are already waiting in this workspace. Let one finish before starting another." });
        }
        if (job == null)
        {
            job = new AssetProcessingJob { AssetId = assetId, Kind = LocalVideoTranscriber.JobKind, CorrelationId = HttpContext.TraceIdentifier, MaxAttempts = 3 };
            _context.Add(job);
        }
        else if (job.State == "Failed" || Exhausted(job, now))
        {
            job.State = "Queued"; job.AvailableAt = now; job.UpdatedAt = now; job.CompletedAt = null; job.AttemptCount = 0;
            job.LeaseToken = null; job.LeaseExpiresAt = null; job.LeaseOwner = null; job.ErrorCode = null; job.ErrorDetail = null;
        }
        await _context.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return Accepted(new { state = job.State });
    }

    private static bool Exhausted(AssetProcessingJob job, DateTime now) => job.State == "Running" && job.LeaseExpiresAt < now && job.AttemptCount >= job.MaxAttempts;

    [Authorize, HttpGet("courses/{courseId:guid}/lessons/{lessonId:guid}/video/{assetId:guid}/transcription"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetVideoTranscription(Guid courseId, Guid lessonId, Guid assetId, [FromServices] IObjectStorageService storage, CancellationToken ct)
    {
        if (await CheckVideoAsync(courseId, lessonId, assetId, false, ct) is { } error) return error;
        var result = await _context.AssetDerivatives.AsNoTracking().SingleOrDefaultAsync(d => d.AssetId == assetId && d.Kind == LocalVideoTranscriber.CaptionKind, ct);
        if (result == null)
        {
            var job = await _context.AssetProcessingJobs.AsNoTracking().SingleOrDefaultAsync(j => j.AssetId == assetId && j.Kind == LocalVideoTranscriber.JobKind, ct);
            if (job != null && Exhausted(job, DateTime.UtcNow)) return Ok(new { state = "Failed", message = "The asset worker was interrupted. You can explicitly retry generation." });
            return Ok(new { state = job?.State ?? "NotRequested", message = job?.ErrorDetail });
        }
        if (result.SizeBytes is <= 0 or > LocalVideoTranscriber.MaxCaptionBytes) return Conflict(new { message = "The stored preview exceeds the caption limit." });
        using var metadata = JsonDocument.Parse(result.MetadataJson);
        await using var source = await storage.OpenReadAsync(result.StorageKey, ct);
        var bytes = new byte[(int)result.SizeBytes];
        await source.ReadExactlyAsync(bytes, ct);
        return Ok(new { state = "Ready", transcriptText = metadata.RootElement.GetProperty("transcriptText").GetString(),
            language = metadata.RootElement.GetProperty("language").GetString(), webVtt = Encoding.UTF8.GetString(bytes), captionUrl = LocalVideoTranscriber.CaptionUrl(assetId, result.Id) });
    }
}
