using System.Data;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IFA.Infrastructure.Services;

public sealed class CourseAccessException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record CourseAccessResult(Course Course, Guid? LearnerId, CourseEnrollment? Enrollment, bool CanManage)
{
    public bool IsOwner => LearnerId.HasValue && CanManage;
    public bool HasContentAccess => IsOwner || (Course.IsPublished && Enrollment?.Status == "Active");

    public void RequireMetadata()
    {
        if (IsOwner) return;
        if (!Course.IsPublished)
            throw new CourseAccessException(403, "This course is an unpublished draft.");
        if (Course.Visibility is not ("Public" or "Unlisted") && Enrollment == null)
            throw new CourseAccessException(LearnerId.HasValue ? 403 : 401, "This private course requires an enrollment or an owner-issued invitation.");
    }

    public void RequireContent(bool learnerMutation = false)
    {
        if (!LearnerId.HasValue)
            throw new CourseAccessException(401, "Sign in to access this course.");
        if (learnerMutation && IsOwner)
            throw new CourseAccessException(403, "Owner preview does not record learner progress. Use a separate enrolled learner account.");
        if (!HasContentAccess)
            throw new CourseAccessException(403, Course.IsPublished
                ? "An Active enrollment is required to access this course content."
                : "This course is an unpublished draft.");
    }
}

public static class CourseAccess
{
    public static async Task<CourseAccessResult> GetAsync(
        IApplicationDbContext context, Guid courseId, Guid? learnerId, CancellationToken ct = default)
    {
        var course = await context.Courses.FirstOrDefaultAsync(c => c.Id == courseId, ct)
            ?? throw new CourseAccessException(404, "Course not found.");
        var enrollment = learnerId.HasValue
            ? await context.CourseEnrollments.FirstOrDefaultAsync(e => e.CourseId == courseId && e.LearnerId == learnerId, ct)
            : null;
        var canManage = learnerId.HasValue && await CanManageCourseAsync(context, course, learnerId.Value, ct);
        return new CourseAccessResult(course, learnerId, enrollment, canManage);
    }

    // Serializable writes protect capacity, attempt limits and first-action counters across requests/hosts.
    public static async Task<IDbContextTransaction?> BeginMutationAsync(IApplicationDbContext context, CancellationToken ct = default)
    {
        return context is DbContext db && db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;
    }

    internal static bool RequiresInvitation(Course course) => course.Visibility == "Private" || course.EnrollmentMode == "InviteOnly";

    public static async Task<(Course Course, CourseShareInvite? Invite)> ResolveShareAsync(
        IApplicationDbContext context, string shareCode, CancellationToken ct = default, Guid? recipientId = null)
    {
        if (string.IsNullOrWhiteSpace(shareCode) || shareCode.Length > 128 ||
            shareCode.StartsWith(CourseSharingService.DigestPrefix, StringComparison.OrdinalIgnoreCase))
            throw new CourseAccessException(404, "Invalid or expired share code.");

        var digest = CourseSharingService.Digest(shareCode);
        var invite = await context.CourseShareInvites.AsNoTracking().Include(i => i.Course)
            .FirstOrDefaultAsync(i => i.ShareCode == digest || (i.RecipientEmail == null && i.ShareCode == shareCode), ct);
        if (invite != null)
        {
            await RequireUsableInviteAsync(context, invite.Course!, invite, recipientId, ct);
            return (invite.Course!, invite);
        }

        var course = await context.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.ShareCode == shareCode && c.IsPublished && !c.IsArchived &&
            (c.EnrollmentMode == "Open" || c.EnrollmentMode == "ApprovalRequired") &&
            (c.Visibility == "Public" || c.Visibility == "Unlisted"), ct)
            ?? throw new CourseAccessException(404, "Invalid or expired share code.");
        return (course, null);
    }

    private static async Task RequireUsableInviteAsync(IApplicationDbContext context, Course course, CourseShareInvite invite,
        Guid? recipientId, CancellationToken ct)
    {
        if (!course.IsPublished || course.IsArchived || invite.IsAccepted || invite.CreatedAt <= DateTime.UtcNow.AddDays(-7) ||
            course.Visibility is not ("Public" or "Unlisted" or "Private") || course.EnrollmentMode is not ("Open" or "ApprovalRequired" or "InviteOnly"))
            throw new CourseAccessException(404, "Invalid, used or expired invitation.");
        if (!RequiresInvitation(course) && invite.RecipientEmail == null) return;
        // Never upgrade a previously issued public bearer link into a private invitation.
        if (string.IsNullOrWhiteSpace(invite.RecipientEmail) || !invite.ShareCode.StartsWith(CourseSharingService.DigestPrefix, StringComparison.Ordinal) ||
            !await CanIssueInvitationAsync(context, course, invite.SenderLearnerId, ct))
            throw new CourseAccessException(404, "Invalid, used or expired invitation.");
        if (!recipientId.HasValue)
            throw new CourseAccessException(401, "Sign in with the verified email address that received this invitation.");
        // Legacy registration/backfill set EmailVerifiedAt = CreatedAt without mailbox verification.
        var verifiedEmail = await context.Learners.Where(l => l.Id == recipientId && l.DisabledAt == null && l.EmailVerifiedAt != null &&
                (l.EmailVerifiedAt > l.CreatedAt || l.GoogleSubject != null))
            .Select(l => l.Email).SingleOrDefaultAsync(ct);
        if (!string.Equals(verifiedEmail?.Trim(), invite.RecipientEmail, StringComparison.OrdinalIgnoreCase))
            throw new CourseAccessException(403, "Use the account with the invited, verified email address.");
    }

    public static async Task<CourseEnrollment> EnrollAsync(
        IApplicationDbContext context, Guid courseId, Guid learnerId, Guid? inviteId = null, CancellationToken ct = default, bool paymentsEnabled = false)
    {
        await using var transaction = await BeginMutationAsync(context, ct);
        if (learnerId == Guid.Empty || !await context.Learners.AnyAsync(l => l.Id == learnerId, ct))
            throw new CourseAccessException(401, "Sign in with a valid learner account.");

        var access = await GetAsync(context, courseId, learnerId, ct);
        var course = access.Course;
        if (access.IsOwner)
            throw new CourseAccessException(403, "Owners can preview their course without creating a learner enrollment.");
        if (!course.IsPublished)
            throw new CourseAccessException(409, "This course is not published for enrollment.");
        if (course.IsPaid && !paymentsEnabled && access.Enrollment?.Status != "Active")
            throw new CourseAccessException(409, "Enrollment for this paid course is paused during early access.");

        if (inviteId.HasValue)
        {
            if (transaction == null) throw new CourseAccessException(503, "Invitation redemption requires transactional storage.");
            var invite = await context.CourseShareInvites.AsNoTracking().SingleOrDefaultAsync(i => i.Id == inviteId && i.CourseId == courseId, ct)
                ?? throw new CourseAccessException(404, "Invalid, used or expired invitation.");
            await RequireUsableInviteAsync(context, course, invite, learnerId, ct);
            // Claim inside the enrollment transaction, including when the recipient is already enrolled.
            var cutoff = DateTime.UtcNow.AddDays(-7);
            if (await context.CourseShareInvites.Where(i => i.Id == invite.Id && !i.IsAccepted && i.CreatedAt > cutoff)
                    .ExecuteUpdateAsync(update => update.SetProperty(i => i.IsAccepted, true), ct) != 1)
                throw new CourseAccessException(409, "This invitation is no longer available.");
        }

        // Existing pending requests never become Active merely by following a different link.
        if (access.Enrollment != null)
        {
            if (access.Enrollment.Status == "Rejected")
                throw new CourseAccessException(403, "Your enrollment request was rejected. Contact the educator.");
            if (transaction != null) await transaction.CommitAsync(ct);
            return access.Enrollment;
        }

        if (course.Visibility is not ("Public" or "Unlisted" or "Private") ||
            course.EnrollmentMode is not ("Open" or "ApprovalRequired" or "InviteOnly"))
            throw new CourseAccessException(409, "The course enrollment settings need educator review.");
        if (RequiresInvitation(course) && !inviteId.HasValue)
            throw new CourseAccessException(403, "An unused owner-issued invitation is required to enroll.");

        var now = DateTime.UtcNow;
        if (course.EnrollmentOpensAt > now)
            throw new CourseAccessException(409, "Enrollment has not opened yet.");
        if (course.EnrollmentClosesAt <= now)
            throw new CourseAccessException(409, "Enrollment is closed.");
        if (course.EnrollmentLimit.HasValue && await context.CourseEnrollments
                .CountAsync(e => e.CourseId == courseId && e.LearnerId != course.CreatorLearnerId && e.Status == "Active", ct) >= course.EnrollmentLimit.Value)
            throw new CourseAccessException(409, "This course has reached its enrollment limit.");
        if (course.IsPaid && course.PriceAmount <= 0)
            throw new CourseAccessException(409, "The educator must configure a valid course price before enrollment.");

        Guid? cohortId = null;
        if (course.ActiveReleaseId.HasValue)
        {
            cohortId = await context.CourseCohorts
                .Where(cohort => cohort.CourseId == course.Id
                    && cohort.ReleaseId == course.ActiveReleaseId.Value
                    && cohort.Status == "Open"
                    && (!cohort.EnrollmentOpensAt.HasValue || cohort.EnrollmentOpensAt <= now)
                    && (!cohort.EnrollmentClosesAt.HasValue || cohort.EnrollmentClosesAt > now))
                .OrderByDescending(cohort => cohort.CreatedAt)
                .Select(cohort => (Guid?)cohort.Id)
                .FirstOrDefaultAsync(ct);
            if (!cohortId.HasValue)
                throw new CourseAccessException(409, "No enrollment cohort is open for the active course release.");
        }

        var enrollment = new CourseEnrollment
        {
            CourseId = courseId,
            LearnerId = learnerId,
            ReleaseId = course.ActiveReleaseId,
            CohortId = cohortId,
            Status = course.IsPaid ? "PendingPayment" : course.RequiresApproval ? "PendingApproval" : "Active",
            EnrolledAt = now,
            LastAccessedAt = now
        };
        context.Add(enrollment);
        context.Add(new ProductActivityEvent
        {
            EventType = "course.enrollment.requested",
            ActorAccountId = learnerId,
            WorkspaceId = course.WorkspaceId,
            CourseId = course.Id,
            ReleaseId = course.ActiveReleaseId,
            MetadataJson = System.Text.Json.JsonSerializer.Serialize(new { enrollment.Status, enrollment.CohortId }),
            OccurredAt = now
        });
        await context.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return enrollment;
    }

    internal static async Task<bool> CanIssueInvitationAsync(IApplicationDbContext context, Course course, Guid senderId, CancellationToken ct) =>
        await context.Learners.AnyAsync(l => l.Id == senderId && l.DisabledAt == null, ct) &&
        await CanManageCourseAsync(context, course, senderId, ct, requireEducatorGrant: true);

    private static async Task<bool> CanManageCourseAsync(
        IApplicationDbContext context,
        Course course,
        Guid accountId,
        CancellationToken cancellationToken,
        bool requireEducatorGrant = false)
    {
        if (!course.WorkspaceId.HasValue)
        {
            return course.CreatorLearnerId == accountId;
        }

        var workspace = await context.EducatorWorkspaces.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == course.WorkspaceId.Value,
            cancellationToken);
        if (workspace == null || workspace.Status != EducatorWorkspaceStatus.Verified)
        {
            return false;
        }
        if (workspace.Type == EducatorWorkspaceType.System)
        {
            return await context.AccountRoleGrants.AnyAsync(grant =>
                grant.AccountId == accountId
                && grant.Role == AccountRoleKind.PlatformAdmin
                && grant.IsActive
                && grant.RevokedAt == null,
                cancellationToken);
        }

        if (requireEducatorGrant && !await context.AccountRoleGrants.AnyAsync(g => g.AccountId == accountId &&
            g.Role == AccountRoleKind.Educator && g.IsActive && g.RevokedAt == null, cancellationToken)) return false;
        var membership = await context.WorkspaceMemberships.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.WorkspaceId == course.WorkspaceId.Value
            && candidate.AccountId == accountId
            && candidate.State == WorkspaceMembershipState.Active,
            cancellationToken);
        if (membership == null)
        {
            return false;
        }
        if (membership.Role is WorkspaceMembershipRole.Owner or WorkspaceMembershipRole.Admin)
        {
            return true;
        }
        return membership.Role == WorkspaceMembershipRole.Instructor
            && await context.CourseInstructorAssignments.AnyAsync(assignment =>
                assignment.CourseId == course.Id
                && assignment.MembershipId == membership.Id
                && assignment.IsActive,
                cancellationToken);
    }
}
