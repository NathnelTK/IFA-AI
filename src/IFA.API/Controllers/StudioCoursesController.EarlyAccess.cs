using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using IFA.API.Authentication;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace IFA.API.Controllers;

public sealed partial class StudioCoursesController
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class PrivateDraftRequest
    {
        [Required, StringLength(200)] public string Title { get; set; } = string.Empty;
        [StringLength(2000)] public string Description { get; set; } = string.Empty;
        public Guid? ClientRequestId { get; set; }
    }

    [HttpPost("early-access"), AllowPendingEducator, EnableRateLimiting("generation")]
    public Task<IActionResult> CreatePrivateDraft([FromBody] PrivateDraftRequest request, CancellationToken cancellationToken) =>
        !_features.Workspaces || !_features.UnifiedAuthoring ? Task.FromResult<IActionResult>(NotFound()) : CreateAsync(new CreateDraftRequest
        {
            Mode = "Manual", Visibility = "Private", Title = request.Title, Description = request.Description, ClientRequestId = request.ClientRequestId
        }, true, cancellationToken);

    [HttpGet("early-access"), AllowPendingEducator]
    public async Task<IActionResult> PrivateDrafts(CancellationToken cancellationToken)
    {
        if (!_features.Workspaces || !_features.UnifiedAuthoring) return NotFound();
        var accountId = await GetCurrentLearnerIdAsync(_db);
        var workspace = EarlyAccessDrafts.Workspaces(_db, accountId);
        if (!await workspace.AnyAsync(cancellationToken)) return Forbid();
        var drafts = await (from w in workspace
                            join p in _db.AuthoringProjects on w.Id equals p.WorkspaceId
                            join c in _db.Courses on p.CourseId equals c.Id
                            where c.WorkspaceId == w.Id && c.CreatorLearnerId == accountId && p.CreatedByAccountId == accountId
                                && !c.IsPublished && !c.IsPublic && !c.IsArchived && c.ActiveReleaseId == null && c.Visibility == "Private"
                            orderby p.UpdatedAt descending
                            select new { p.Id, p.CourseId, c.Title, c.Description }).ToListAsync(cancellationToken);
        return Ok(drafts);
    }

    [HttpPut("early-access/{id:guid}"), AllowPendingEducator]
    public async Task<IActionResult> UpdatePrivateDraft(Guid id, [FromBody] PrivateDraftRequest request, CancellationToken cancellationToken)
    {
        if (!_features.Workspaces || !_features.UnifiedAuthoring) return NotFound();
        var accountId = await GetCurrentLearnerIdAsync(_db);
        await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
        var draft = await (from w in EarlyAccessDrafts.Workspaces(_db, accountId)
                           join p in _db.AuthoringProjects on w.Id equals p.WorkspaceId
                           join c in _db.Courses on p.CourseId equals c.Id
                           join l in _db.EducatorProjects on p.LegacyEducatorProjectId equals l.Id
                           where p.Id == id && c.WorkspaceId == w.Id && l.WorkspaceId == w.Id && l.CourseId == c.Id
                               && p.CreatedByAccountId == accountId && c.CreatorLearnerId == accountId && l.EducatorLearnerId == accountId
                               && !c.IsPublished && !c.IsPublic && !c.IsArchived && c.ActiveReleaseId == null && c.Visibility == "Private"
                           select new { Project = p, Course = c, Legacy = l }).SingleOrDefaultAsync(cancellationToken);
        if (draft == null) return NotFound();
        draft.Legacy.Title = draft.Project.Title = draft.Course.Title = request.Title.Trim();
        draft.Legacy.Description = draft.Course.Description = draft.Course.Overview = request.Description.Trim();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        draft.Legacy.UpdatedAt = now;
        draft.Project.UpdatedAt = now;
        draft.Course.UpdatedAt = now;
        draft.Project.Version++;
        await _db.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return NoContent();
    }
}
