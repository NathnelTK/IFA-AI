using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;

namespace IFA.Infrastructure.Services;

// This scope is deliberately separate from verified workspace management and educator roles.
public static class EarlyAccessDrafts
{
    public static IQueryable<EducatorWorkspace> Workspaces(IApplicationDbContext db, Guid accountId) =>
        from account in db.Learners
        from workspace in db.EducatorWorkspaces
        join member in db.WorkspaceMemberships on workspace.Id equals member.WorkspaceId
        where account.Id == accountId && account.DisabledAt == null && account.EmailVerifiedAt != null
            && account.RegistrationIntent == "Educator" && account.EarlyAccessWorkspaceId == workspace.Id
            && workspace.CreatedByAccountId == accountId && workspace.SuspendedAt == null
            && (workspace.Type == EducatorWorkspaceType.Individual || workspace.Type == EducatorWorkspaceType.Organization)
            && (workspace.Status == EducatorWorkspaceStatus.Draft || workspace.Status == EducatorWorkspaceStatus.PendingReview)
            && member.AccountId == accountId && member.Role == WorkspaceMembershipRole.Owner
            && member.State == WorkspaceMembershipState.Active && member.SuspendedAt == null && member.RevokedAt == null
            && !db.AccountRoleGrants.Any(g => g.AccountId == accountId && (g.Role == AccountRoleKind.Educator || g.Role == AccountRoleKind.Learner) && (!g.IsActive || g.RevokedAt != null))
            && db.EducatorApplications.Any(a => a.WorkspaceId == workspace.Id && a.ApplicantAccountId == accountId
                && (a.Status == "Draft" || a.Status == "PendingReview"))
        select workspace;
}
