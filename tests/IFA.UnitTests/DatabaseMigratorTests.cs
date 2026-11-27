using System.Text.Json;
using IFA.Infrastructure;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using IFA.Domain.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IFA.UnitTests;

public sealed class DatabaseMigratorTests
{
    [Fact]
    public async Task MigrateAsync_SeedsDemoAccountsWhenEnabled()
    {
        await using var connection = new SqliteConnection("Data Source=seed-enabled;Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await using var provider = CreateProvider(connection.ConnectionString);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseMigratorTests");

        await DatabaseMigrator.MigrateAsync(provider, logger, seedDemoData: true);

        await using (var preparationScope = provider.CreateAsyncScope())
        {
            var preparationDb = preparationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var demoLearner = await preparationDb.Learners.SingleAsync(learner => learner.Email == DemoAccounts.All[0].Email);
            demoLearner.PasswordHash = PasswordHasher.Hash("stale-password");
            demoLearner.DisabledAt = DateTime.UtcNow;
            demoLearner.EmailVerifiedAt = null;

            var educatorSpec = DemoAccounts.All.Single(account => account.Role == "Educator");
            var demoEducator = await preparationDb.Learners.SingleAsync(learner => learner.Email == educatorSpec.Email);
            demoEducator.Role = "Learner";
            var educatorGrant = await preparationDb.AccountRoleGrants.SingleAsync(grant =>
                grant.AccountId == demoEducator.Id && grant.Role == AccountRoleKind.Educator);
            educatorGrant.IsActive = false;
            educatorGrant.RevokedAt = DateTime.UtcNow;
            var educatorMembership = await preparationDb.WorkspaceMemberships.SingleAsync(membership =>
                membership.AccountId == demoEducator.Id && preparationDb.EducatorWorkspaces.Any(workspace =>
                    workspace.Id == membership.WorkspaceId && workspace.Type == EducatorWorkspaceType.Individual));
            educatorMembership.State = WorkspaceMembershipState.Revoked;
            educatorMembership.RevokedAt = DateTime.UtcNow;
            await preparationDb.SaveChangesAsync();
        }

        await DatabaseMigrator.MigrateAsync(provider, logger, seedDemoData: true);

        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var seededLearners = await db.Learners
            .Where(learner => DemoAccounts.All.Select(account => account.Email).Contains(learner.Email))
            .ToListAsync();

        Assert.Equal(DemoAccounts.All.Length, seededLearners.Count);
        var repairedDemoLearner = seededLearners.Single(learner => learner.Email == DemoAccounts.All[0].Email);
        Assert.True(PasswordHasher.Verify(repairedDemoLearner.PasswordHash, DemoAccounts.All[0].Password));
        Assert.Null(repairedDemoLearner.DisabledAt);
        Assert.NotNull(repairedDemoLearner.EmailVerifiedAt);

        var learnerIds = seededLearners.Select(learner => learner.Id).ToArray();
        Assert.Equal(learnerIds.Length, await db.AccountRoleGrants.CountAsync(grant =>
            learnerIds.Contains(grant.AccountId)
            && grant.Role == AccountRoleKind.Learner
            && grant.IsActive
            && grant.RevokedAt == null));

        var educator = seededLearners.Single(learner => learner.Email == DemoAccounts.All.Single(account => account.Role == "Educator").Email);
        Assert.Equal("Educator", educator.Role);
        Assert.Equal("Educator", educator.RegistrationIntent);
        Assert.True(await db.AccountRoleGrants.AnyAsync(grant =>
            grant.AccountId == educator.Id
            && grant.Role == AccountRoleKind.Educator
            && grant.IsActive
            && grant.RevokedAt == null));
        var workspace = await db.EducatorWorkspaces.SingleAsync(candidate => candidate.CreatedByAccountId == educator.Id
            && candidate.Type == EducatorWorkspaceType.Individual);
        Assert.Equal(EducatorWorkspaceStatus.Verified, workspace.Status);
        Assert.True(await db.WorkspaceMemberships.AnyAsync(membership =>
            membership.WorkspaceId == workspace.Id
            && membership.AccountId == educator.Id
            && membership.Role == WorkspaceMembershipRole.Owner
            && membership.State == WorkspaceMembershipState.Active
            && membership.RevokedAt == null));

        var seededCourses = await db.Courses.ToListAsync();
        Assert.NotEmpty(seededCourses);
        Assert.All(seededCourses, course =>
        {
            Assert.False(string.IsNullOrWhiteSpace(course.Overview));
            Assert.True(course.CourseAssistantEnabled);
            Assert.True(course.AwardsCertificate);
            Assert.Null(course.AppearanceJson);
            Assert.Equal(0, course.AppearanceVersion);
            Assert.False(course.IsArchived);
            Assert.Null(course.ArchivedAt);
        });
        var seededLessons = await db.Lessons.ToListAsync();
        Assert.NotEmpty(seededLessons);
        Assert.All(seededLessons, lesson =>
        {
            Assert.Null(lesson.VideoUrl);
            Assert.Null(lesson.CaptionUrl);
            Assert.Equal(string.Empty, lesson.TranscriptText);
            Assert.Equal("en", lesson.TranscriptLanguage);
        });
    }

    [Fact]
    public async Task MigrateAsync_DoesNotSeedDemoAccountsByDefault()
    {
        await using var connection = new SqliteConnection("Data Source=seed-disabled;Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await using var provider = CreateProvider(connection.ConnectionString);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseMigratorTests");

        await DatabaseMigrator.MigrateAsync(provider, logger);

        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Assert.Empty(await db.Learners.ToListAsync());
        Assert.False(await db.OrganizationSites.AnyAsync());
        Assert.False(await db.CourseReleases.AnyAsync());
    }

    [Fact]
    public async Task MigrateAsync_SeedsEditableWetforgeSiteAndCourseWithoutRepublishingOnRerun()
    {
        await using var connection = new SqliteConnection("Data Source=wetforge-edits;Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await using var provider = CreateProvider(connection.ConnectionString);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("WetforgeDemo");
        await DatabaseMigrator.MigrateAsync(provider, logger, seedDemoData: true);

        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var educator = await db.Learners.SingleAsync(account => account.Email == "ermiyas@ifa.local");
        Assert.True(PasswordHasher.Verify(educator.PasswordHash, DemoAccounts.DefaultPassword));
        Assert.NotNull(educator.EmailVerifiedAt);
        Assert.Null(educator.DisabledAt);
        var workspace = await db.EducatorWorkspaces.SingleAsync(workspace => workspace.Type == EducatorWorkspaceType.Organization);
        Assert.Equal(("Wetforge", EducatorWorkspaceStatus.Verified), (workspace.Name, workspace.Status));
        var membership = await db.WorkspaceMemberships.SingleAsync(item => item.WorkspaceId == workspace.Id);
        Assert.Equal((educator.Id, WorkspaceMembershipRole.Owner), (membership.AccountId, membership.Role));
        var auth = new PlatformAuthorizationService(db, Options.Create(new FeatureOptions { Workspaces = true }));
        Assert.True(await auth.CanManageWorkspaceAsync(educator.Id, workspace.Id));
        var learner = await db.Learners.SingleAsync(account => account.Email == "nathnel@ifa.local");
        Assert.False(await auth.CanManageWorkspaceAsync(learner.Id, workspace.Id));

        var site = await db.OrganizationSites.SingleAsync(site => site.IsPublished && site.WorkspaceId == workspace.Id);
        Assert.Equal(("Wetforge", "wetforge"), (site.Name, site.Slug));
        var pages = await db.OrganizationSitePages.Where(page => page.OrganizationSiteId == site.Id && page.IsVisible)
            .OrderBy(page => page.NavigationOrder).ToListAsync();
        Assert.Equal(new[] { "Home", "Courses", "About", "Instructors", "FAQ" }, pages.Select(page => page.Title));
        foreach (var page in pages)
        {
            using var schema = JsonDocument.Parse(page.SchemaJson);
            var sections = schema.RootElement.GetProperty("sections");
            Assert.Equal("hero", sections[0].GetProperty("type").GetString());
            Assert.False(string.IsNullOrWhiteSpace(sections[0].GetProperty("heading").GetString()));
            Assert.Equal(page.PageType switch
            {
                OrganizationPageType.Home or OrganizationPageType.Courses => "courseGrid",
                OrganizationPageType.Faq => "faq",
                _ => "richText"
            }, sections[sections.GetArrayLength() - 1].GetProperty("type").GetString());
        }

        var course = await db.Courses.SingleAsync(course => course.WorkspaceId == workspace.Id);
        Assert.Equal(("Getting Started with Wetforge", "Beginner", "Public", "Open"), (course.Title, course.Level, course.Visibility, course.EnrollmentMode));
        Assert.True(course.IsPublished && course.IsPublic && !course.IsPaid && !course.IsArchived);
        Assert.True(await auth.CanManageCourseAsync(educator.Id, course.Id));
        var project = await db.AuthoringProjects.SingleAsync(project => project.CourseId == course.Id);
        Assert.Equal((workspace.Id, AuthoringProjectState.Published), (project.WorkspaceId, project.State));
        var release = await db.CourseReleases.SingleAsync(release => release.Id == course.ActiveReleaseId);
        Assert.Equal((educator.Id, 1, "Published"), (release.PublishedByAccountId, release.Version, release.Status));
        Assert.True(await db.CourseCohorts.AnyAsync(cohort => cohort.ReleaseId == release.Id && cohort.Status == "Open"));
        var modules = await db.ReleaseModules.Where(module => module.ReleaseId == release.Id).OrderBy(module => module.ModuleNumber).ToListAsync();
        Assert.Equal(new[] { 1, 2, 3 }, modules.Select(module => module.ModuleNumber));
        foreach (var module in modules)
        {
            var lessons = await db.ReleaseLessons.Where(lesson => lesson.ReleaseModuleId == module.Id).OrderBy(lesson => lesson.LessonNumber).ToListAsync();
            Assert.Equal(new[] { 1, 2 }, lessons.Select(lesson => lesson.LessonNumber));
            Assert.All(lessons, lesson => Assert.True(lesson.ContentMarkdown.Length > 300));
        }
        var quiz = await db.ReleaseQuizzes.SingleAsync(quiz => quiz.ReleaseModuleId == modules.Last().Id);
        using var questions = JsonDocument.Parse(quiz.DefinitionJson);
        Assert.Equal(4, questions.RootElement.GetArrayLength());
        Assert.Equal(75, quiz.PassingScorePercentage);

        var firstModule = modules[0].SourceModuleId;
        var lesson = await db.Lessons.SingleAsync(item => item.ModuleId == firstModule && item.LessonNumber == 1);
        lesson.ContentMarkdown = "My draft instructions";
        var workInProgress = new Module { CourseId = course.Id, ModuleNumber = 4, Title = "My next workshop", GenerationStatus = ModuleGenerationStatus.Generating };
        db.Modules.Add(workInProgress);
        course.Title = "My renamed course";
        course.IsPublished = false;
        site.IsPublished = false;
        site.Slug = workspace.Slug = "renamed-by-owner";
        pages[0].SchemaJson = """{"sections":[{"type":"richText","body":"My welcome"}]}""";
        db.OrganizationSitePages.Remove(pages.Last());
        membership.State = WorkspaceMembershipState.Revoked;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await DatabaseMigrator.MigrateAsync(provider, logger, seedDemoData: true);

        var keptCourse = await db.Courses.SingleAsync(item => item.WorkspaceId == workspace.Id);
        Assert.Equal(("My renamed course", false, course.ActiveReleaseId), (keptCourse.Title, keptCourse.IsPublished, keptCourse.ActiveReleaseId));
        Assert.Equal("My draft instructions", (await db.Lessons.SingleAsync(item => item.Id == lesson.Id)).ContentMarkdown);
        Assert.NotEqual(lesson.ContentMarkdown, (await db.ReleaseLessons.SingleAsync(item => item.SourceLessonId == lesson.Id)).ContentMarkdown);
        Assert.Equal(ModuleGenerationStatus.Generating, (await db.Modules.SingleAsync(item => item.Id == workInProgress.Id)).GenerationStatus);
        Assert.Equal(1, await db.CourseReleases.CountAsync(item => item.CourseId == course.Id));
        Assert.Equal(1, await db.CourseCohorts.CountAsync(item => item.CourseId == course.Id));
        var keptSite = await db.OrganizationSites.SingleAsync();
        Assert.Equal(("renamed-by-owner", false), (keptSite.Slug, keptSite.IsPublished));
        Assert.Equal(pages[0].SchemaJson, (await db.OrganizationSitePages.SingleAsync(item => item.Id == pages[0].Id)).SchemaJson);
        Assert.Equal(4, await db.OrganizationSitePages.CountAsync(item => item.OrganizationSiteId == site.Id));
        Assert.False(await auth.CanManageWorkspaceAsync(educator.Id, workspace.Id));
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("site")]
    [InlineData("alias")]
    public async Task MigrateAsync_SkipsWetforgeWhenAnotherOwnerReservedTheSlug(string collision)
    {
        await using var connection = new SqliteConnection($"Data Source=wetforge-{collision};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await using var provider = CreateProvider(connection.ConnectionString);
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("WetforgeDemo");
        await DatabaseMigrator.MigrateAsync(provider, logger);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var workspace = new EducatorWorkspace { Type = EducatorWorkspaceType.Organization, Name = "Existing workspace", Slug = collision == "workspace" ? "wetforge" : "another-workspace" };
        var site = new OrganizationSite { WorkspaceId = workspace.Id, Name = "Existing unpublished site", Slug = collision == "site" ? "wetforge" : "another-site" };
        db.EducatorWorkspaces.Add(workspace);
        db.OrganizationSites.Add(site);
        if (collision == "alias") db.PublicSlugAliases.Add(new() { TargetType = "Organization", Slug = "wetforge", TargetId = site.Id });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await DatabaseMigrator.MigrateAsync(provider, logger, seedDemoData: true);

        var untouched = await db.OrganizationSites.SingleAsync();
        Assert.Equal((site.Id, site.Name, false), (untouched.Id, untouched.Name, untouched.IsPublished));
        Assert.False(await db.WorkspaceMemberships.AnyAsync(item => item.WorkspaceId == workspace.Id));
        Assert.False(await db.OrganizationSitePages.AnyAsync());
        Assert.False(await db.CourseReleases.AnyAsync());
    }

    private static ServiceProvider CreateProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DB_PROVIDER"] = "sqlite"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(connectionString, configuration);
        return services.BuildServiceProvider(validateScopes: true);
    }
}
