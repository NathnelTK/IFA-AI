using System.Text.Json;
using IFA.Domain.Entities;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IFA.API.Controllers;

public sealed partial class AssetsController
{
    [HttpGet("{id:guid}/captions/{derivativeId:guid}.vtt"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> DownloadCaptions(Guid id, Guid derivativeId, CancellationToken ct)
    {
        if (!_features.AssetUploads) return NotFound();
        var actor = await GetCurrentLearnerIdAsync(_db);
        var video = await _db.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (video == null || !LocalVideoTranscriber.IsScannedVideo(video)) return NotFound();
        var derivative = await _db.AssetDerivatives.AsNoTracking().SingleOrDefaultAsync(d => d.Id == derivativeId && d.AssetId == id && d.Kind == LocalVideoTranscriber.CaptionKind, ct);
        if (derivative == null) return NotFound();
        // Unaccepted previews are only available to the course manager through the Studio endpoint.
        if (!await CanReadSavedMaterialAsync(video, LocalVideoTranscriber.CaptionUrl(id, derivativeId), actor, ct)) return Forbid();
        return Redirect(await _storage.CreateReadUrlAsync(derivative.StorageKey, null, TimeSpan.FromMinutes(_storageOptions.DownloadUrlMinutes), ct));
    }

    private async Task<bool> CanReadSavedMaterialAsync(Asset asset, string? generatedTrack, Guid actor, CancellationToken ct)
    {
        var refs = _db.AssetReferences.Where(r => r.AssetId == asset.Id);
        var materialPurpose = $"Material:{asset.Id}";
        var courseRefs = refs.Where(r => r.EntityType == nameof(Course) && r.Purpose == materialPurpose).Select(r => r.EntityId);
        var lessonRefs = refs.Where(r => r.EntityType == nameof(Lesson));
        var related = courseRefs.Union(_db.Lessons.Where(l => lessonRefs.Any(r => r.EntityId == l.Id)).Select(l => l.Module!.CourseId));
        var enrollments = _db.CourseEnrollments.Where(e => e.LearnerId == actor && e.Status == "Active" && e.Course!.IsPublished && e.Course.WorkspaceId == asset.WorkspaceId);
        foreach (var courseId in await _db.Courses.Where(c => c.WorkspaceId == asset.WorkspaceId && related.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct))
        {
            var manager = await _authorization.CanManageCourseAsync(actor, courseId, ct);
            if (manager && generatedTrack == null) return true;
            if (!manager && !await enrollments.AnyAsync(e => e.CourseId == courseId && e.ReleaseId == null, ct)) continue;
            var lessons = _db.Lessons.Where(l => l.Module!.CourseId == courseId && (courseRefs.Contains(courseId) || lessonRefs.Any(r => r.EntityId == l.Id)));
            if (generatedTrack != null)
            {
                if (await lessons.AnyAsync(l => l.CaptionUrl == generatedTrack, ct)) return true;
                continue;
            }
            if (await lessons.AnyAsync(l => lessonRefs.Any(r => r.EntityId == l.Id && r.Purpose != "LessonVideo" && r.Purpose != "LessonCaptions"), ct)) return true;
            await foreach (var l in lessons.Where(l => l.VideoUrl != null || l.CaptionUrl != null || l.ContentMarkdown.Contains("/api/assets/"))
                .Select(l => new { l.VideoUrl, l.CaptionUrl, l.ContentMarkdown }).AsAsyncEnumerable().WithCancellation(ct))
                if (LessonAssetLinks.Downloads(l.VideoUrl, l.CaptionUrl, l.ContentMarkdown).Contains(asset.Id)) return true;
        }

        var pinned = from enrollment in enrollments
            join release in _db.CourseReleases on enrollment.ReleaseId equals (Guid?)release.Id
            join module in _db.ReleaseModules on release.Id equals module.ReleaseId
            join lesson in _db.ReleaseLessons on module.Id equals lesson.ReleaseModuleId
            where release.CourseId == enrollment.CourseId
            select new { lesson, enrollment.CourseId, release.PublishedAt };
        if (generatedTrack != null) return await pinned.AnyAsync(p => p.lesson.CaptionUrl == generatedTrack, ct);

        var url = LocalVideoTranscriber.DownloadUrl(asset.Id);
        // The text check is only a transfer-size filter; it is never an authorization decision.
        var snapshots = pinned.Where(p => p.lesson.AssetReferencesJson != "[]" || p.lesson.VideoUrl == url || p.lesson.CaptionUrl == url || p.lesson.ContentMarkdown.ToLower().Contains(url))
            .Select(p => new { p.lesson.AssetReferencesJson, p.lesson.VideoUrl, p.lesson.CaptionUrl,
                Body = p.lesson.ContentMarkdown.ToLower().Contains(url) ? p.lesson.ContentMarkdown : "",
                Retained = refs.Any(r => r.EntityType == nameof(Course) && r.EntityId == p.CourseId && r.Purpose == materialPurpose && r.CreatedAt <= p.PublishedAt) });
        await foreach (var snapshot in snapshots.AsAsyncEnumerable().WithCancellation(ct))
        {
            var listed = JsonSerializer.Deserialize<Guid[]>(snapshot.AssetReferencesJson)?.Contains(asset.Id) == true;
            // An older manifest could list the source of an accepted derivative. That is not a raw-video grant.
            if (listed && !(LocalVideoTranscriber.TryMediaUrl(snapshot.CaptionUrl, out var parent, out var track) && parent == asset.Id && track != null)) return true;
            // Releases predating complete manifests may still contain an exact link to a retained course asset.
            if ((listed || snapshot.Retained) && LessonAssetLinks.Downloads(snapshot.VideoUrl, snapshot.CaptionUrl, snapshot.Body).Contains(asset.Id)) return true;
        }
        return false;
    }
}
