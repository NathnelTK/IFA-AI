using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using IFA.Domain.Entities;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace IFA.API.Controllers;

public sealed partial class StudioCoursesController
{
    public sealed record SourceDecision(Guid ConflictId, string Resolution, Guid? ExcludeSourceId = null, [StringLength(500)] string? Note = null);
    public sealed record MaterialReviewRequest(long Version, [Required, MaxLength(50)] List<SourceDecision> Decisions);

    private IQueryable<ProjectSource> SelectedMaterials(Guid projectId, Guid legacyId) =>
        from source in _db.ProjectSources where source.ProjectId == legacyId
        join attachment in _db.AuthoringSources.Where(a => a.AuthoringProjectId == projectId) on (Guid?)source.Id equals attachment.LegacyProjectSourceId
        select source;

    private async Task<object> MaterialReviewAsync(Guid projectId, Guid legacyId, bool existingOutline, CancellationToken ct)
    {
        var conflicts = await _db.SourceConflicts.AsNoTracking().Where(c => c.ProjectId == legacyId && c.ResolvedAt == null)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        var sources = await SelectedMaterials(projectId, legacyId).AsNoTracking().OrderBy(s => s.CreatedAt).ThenBy(s => s.Id)
            .Select(s => new { s.Id, s.Title, s.Type, s.Url, s.Status, s.Included, excerpt = s.ExtractedContent == null || s.ExtractedContent.Length <= 4000 ? s.ExtractedContent : s.ExtractedContent.Substring(0, 4000) }).ToListAsync(ct);
        return new { existingOutline, sources, conflicts = conflicts.Select(c => new { c.Id, c.Kind, c.Explanation, sourceIds = c.ParticipatingSources(), suggestedResolutions = c.Suggestions() }) };
    }

    [HttpPost("{id:guid}/material-review")]
    [EnableRateLimiting("generation")]
    public async Task<IActionResult> ReviewMaterials(Guid id, [FromBody] MaterialReviewRequest request, CancellationToken ct)
    {
        if (!_features.UnifiedAuthoring) return NotFound();
        var actor = await GetCurrentLearnerIdAsync(_db);
        await using var transaction = await CourseAccess.BeginMutationAsync(_db, ct);
        var project = await _db.AuthoringProjects.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (project == null) return NotFound();
        if (!await _authorization.CanManageCourseAsync(actor, project.CourseId, ct)) return Forbid();
        if (project.Mode != AuthoringMode.Materials || project.Version != request.Version ||
            !await _db.Courses.AnyAsync(c => c.Id == project.CourseId && c.WorkspaceId == project.WorkspaceId && !c.IsPublished && !c.IsArchived, ct))
            return Conflict(new { message = "The material draft has changed. Refresh before reviewing sources." });
        var legacyId = project.LegacyEducatorProjectId ?? project.Id;
        var conflicts = await _db.SourceConflicts.Where(c => c.ProjectId == legacyId && c.ResolvedAt == null).ToDictionaryAsync(c => c.Id, ct);
        var existingOutline = await _db.Modules.AnyAsync(m => m.CourseId == project.CourseId, ct);
        // Older Studio versions could produce an outline before pausing for findings. Do not overwrite its content or edits.
        var reviewStage = existingOutline ? conflicts.Count > 0 && project.State is AuthoringProjectState.AwaitingApproval or AuthoringProjectState.Reviewing or AuthoringProjectState.Failed or AuthoringProjectState.Published
            : project.State == AuthoringProjectState.AwaitingSourceReview || project.State == AuthoringProjectState.Failed && conflicts.Count > 0;
        var analysis = await _db.AuthoringJobs.Where(j => j.AuthoringProjectId == project.Id && j.Kind == "AnalyzeSources" && j.State == AuthoringJobState.Succeeded)
            .OrderByDescending(j => j.CompletedAt).FirstOrDefaultAsync(ct);
        if (!reviewStage || analysis == null || await _db.AuthoringJobs.AnyAsync(j => j.AuthoringProjectId == project.Id &&
                (j.State == AuthoringJobState.Queued || j.State == AuthoringJobState.Running || j.State == AuthoringJobState.Waiting), ct))
            return Conflict(new { message = "Only a completed analysis awaiting educator review can continue." });
        if (request.Decisions is not { Count: <= 50 } || request.Decisions.Any(d => d == null) || request.Decisions.Count != conflicts.Count ||
            !conflicts.Keys.ToHashSet().SetEquals(request.Decisions.Select(d => d.ConflictId)))
            return BadRequest(new { message = "Choose exactly one decision for every outstanding finding in this draft." });

        var sources = await SelectedMaterials(project.Id, legacyId).ToDictionaryAsync(s => s.Id, ct);
        var excluded = new HashSet<Guid>();
        foreach (var decision in request.Decisions)
        {
            var cited = conflicts[decision.ConflictId].ParticipatingSources();
            if (cited.Length == 0 || cited.Any(key => !sources.TryGetValue(key, out var s) || !s.Included || s.Status != "Extracted" || string.IsNullOrWhiteSpace(s.ExtractedContent)))
                return Conflict(new { message = "A finding no longer matches the analyzed sources. No decisions were saved." });
            if (decision.Note?.Length > 500 || decision.Resolution is not ("Keep" or "Exclude") || decision.Resolution == "Keep" && decision.ExcludeSourceId.HasValue ||
                decision.Resolution == "Exclude" && (existingOutline || decision.ExcludeSourceId is not Guid target || !cited.Contains(target) || !string.IsNullOrWhiteSpace(decision.Note)))
                return BadRequest(new { message = "Keep the cited sources, or explicitly exclude one source cited by that finding before building an outline." });
            if (decision.ExcludeSourceId is Guid excludedId) excluded.Add(excludedId);
        }
        var remaining = sources.Values.Where(s => (s.Included || s.Status == "ReferenceOnly") && !excluded.Contains(s.Id)).Select(s => s.Id).ToArray();
        if (remaining.Length == 0)
            return BadRequest(new { message = "The draft needs at least one remaining material." });
        if (await _db.AuthoringSources.AnyAsync(s => s.AuthoringProjectId == project.Id && s.AssetId.HasValue && s.LegacyProjectSourceId.HasValue && remaining.Contains(s.LegacyProjectSourceId.Value)
                && (!_features.AssetUploads || !_db.Assets.Any(a => a.Id == s.AssetId && a.WorkspaceId == project.WorkspaceId && a.Purpose == "CourseMaterial" && a.Status == AssetStatus.Clean && a.CleanStorageKey != null && a.CleanStorageKey != "")), ct))
            return Conflict(new { message = "A retained upload is no longer a clean material in this workspace. No review decisions were saved." });
        if (request.Decisions.Any(d => d.Resolution == "Keep" && conflicts[d.ConflictId].ParticipatingSources().Any(excluded.Contains)))
            return BadRequest(new { message = "A source cannot be kept in one decision and excluded in another. Review the affected findings together." });

        var now = UtcNow();
        foreach (var decision in request.Decisions)
        {
            var conflict = conflicts[decision.ConflictId];
            conflict.Resolution = decision.Resolution;
            conflict.ManualNote = string.IsNullOrWhiteSpace(decision.Note) ? null : decision.Note.Trim();
            conflict.ResolvedAt = now;
            conflict.ResolvedBy = "User";
        }
        foreach (var key in excluded) sources[key].Included = false;
        if (excluded.Count != 0)
        {
            var assetIds = _db.AuthoringSources.Where(s => s.AuthoringProjectId == project.Id && s.AssetId.HasValue && s.LegacyProjectSourceId.HasValue && excluded.Contains(s.LegacyProjectSourceId.Value)).Select(s => s.AssetId!.Value);
            foreach (var reference in await _db.AssetReferences.Where(r => r.EntityType == nameof(Course) && r.EntityId == project.CourseId && r.Purpose.StartsWith("Material:") && assetIds.Contains(r.AssetId)).ToListAsync(ct))
                _db.Remove(reference);
        }
        if (!existingOutline)
        {
            _db.Add(new AuthoringJob { AuthoringProjectId = project.Id, ParentJobId = analysis.Id, Kind = StudioMaterials.OutlineJob,
                ActorAccountId = actor, CorrelationId = HttpContext.TraceIdentifier, AvailableAt = now, CreatedAt = now, UpdatedAt = now });
            project.State = AuthoringProjectState.BuildingOutline;
            project.FailureCode = null;
            project.FailureDetail = null;
        }
        project.UpdatedAt = now;
        project.Version++;
        _db.Add(new ProductActivityEvent { EventType = "studio.materials.reviewed", ActorAccountId = actor, CourseId = project.CourseId, WorkspaceId = project.WorkspaceId,
            MetadataJson = JsonSerializer.Serialize(new { projectId = project.Id, decisions = request.Decisions.Select(d => new { d.ConflictId, d.Resolution, d.ExcludeSourceId }) }, JsonOptions), OccurredAt = now });
        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return Accepted(new { project.Id, state = project.State.ToString(), project.Version });
    }
}
