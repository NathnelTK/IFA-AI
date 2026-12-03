using System.Data;
using IFA.Domain.Entities;
using IFA.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IFA.Infrastructure.Data;

internal static class OrganizationDemoSeeder
{
    internal static async Task SeedAsync(ApplicationDbContext db, ILogger logger, Guid workspaceId, string name, string slug, Guid courseId,
        Action<ApplicationDbContext, Learner, WorkspaceMembership, DateTime> addSite, Func<Guid, DateTime, Course> buildCourse)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        // The workspace ID marks a complete installation, including an owner's later edits or removals.
        if (await db.EducatorWorkspaces.AnyAsync(workspace => workspace.Id == workspaceId)) return;
        if (await db.EducatorWorkspaces.AnyAsync(workspace => workspace.Slug == slug)
            || await db.OrganizationSites.AnyAsync(site => site.Slug == slug)
            || await db.PublicSlugAliases.AnyAsync(alias => alias.TargetType == "Organization" && alias.Slug == slug)
            || await db.Courses.AnyAsync(course => course.Id == courseId))
        {
            logger.LogWarning("Skipping the {Name} demo: its slug or course identity is already in use.", name);
            return;
        }

        var educator = await db.Learners.SingleAsync(account => account.Email == DemoAccounts.EducatorEmail);
        var now = DateTime.UtcNow;
        db.EducatorWorkspaces.Add(new EducatorWorkspace
        {
            Id = workspaceId, Name = name, Slug = slug, Type = EducatorWorkspaceType.Organization,
            Status = EducatorWorkspaceStatus.Verified, CreatedByAccountId = educator.Id, CreatedAt = now, UpdatedAt = now
        });
        var membership = new WorkspaceMembership
        {
            WorkspaceId = workspaceId, AccountId = educator.Id, Role = WorkspaceMembershipRole.Owner,
            State = WorkspaceMembershipState.Active, AcceptedAt = now
        };
        db.WorkspaceMemberships.Add(membership);
        educator.AuthorizationVersion++;
        db.WorkspaceInstructorProfiles.Add(new WorkspaceInstructorProfile
        {
            MembershipId = membership.Id, DisplayName = educator.Name, Title = "Workshop instructor",
            Bio = "Teaches course design by pairing each short demonstration with a task learners can check for themselves."
        });
        addSite(db, educator, membership, now);
        var course = buildCourse(educator.Id, now);
        db.Courses.Add(course);
        var project = new EducatorProject
        {
            WorkspaceId = workspaceId, EducatorLearnerId = educator.Id, CourseId = course.Id,
            Title = course.Title, Description = course.Description, Status = "Published"
        };
        db.EducatorProjects.Add(project);
        db.AuthoringProjects.Add(new AuthoringProject
        {
            Id = project.Id, LegacyEducatorProjectId = project.Id, WorkspaceId = workspaceId, CourseId = course.Id,
            CreatedByAccountId = educator.Id, Mode = AuthoringMode.Manual, State = AuthoringProjectState.PublishReady, Title = course.Title
        });
        db.LegacyProjectAliases.Add(new LegacyProjectAlias { LegacyProjectId = project.Id, AuthoringProjectId = project.Id });
        await db.SaveChangesAsync();
        await new CourseReleaseService(db, TimeProvider.System).PublishInTransactionAsync(course.Id, educator.Id);
        await transaction.CommitAsync();
        logger.LogInformation("Seeded {Name} at /org/{Slug} and its course at /courses/{CourseId}.", name, slug, course.Id);
    }
}
