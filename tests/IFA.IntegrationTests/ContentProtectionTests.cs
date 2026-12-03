using System.Security.Claims;
using System.Text.Json;
using IFA.API.Controllers;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class ContentProtectionTests
{
    [Theory]
    [InlineData("Private")]
    [InlineData("Public")]
    [InlineData("Unlisted")]
    public async Task BothReadersHonorPinnedPolicyWhileLegacyUnpinnedEnrollmentsUseCourseSettings(string visibility)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var owner = new Learner { Email = "owner@example.test", Role = "Educator" };
        var learner = new Learner { Email = "learner@example.test" };
        var course = new Course
        {
            CreatorLearnerId = owner.Id, Title = "Field methods", Visibility = visibility, Description = "Read the case.",
            LearningObjectives = ["Explain the case"], Modules = [new Module { Title = "Case study", ModuleNumber = 1,
                GenerationStatus = ModuleGenerationStatus.Ready, Lessons = [new Lesson { Title = "Notes", LessonNumber = 1, ContentMarkdown = "Case notes" }] }]
        };
        var historical = new CourseRelease { CourseId = course.Id, Version = 1, PublishedByAccountId = owner.Id, SnapshotJson = "{}" };
        var enrollment = new CourseEnrollment { CourseId = course.Id, LearnerId = learner.Id, ReleaseId = historical.Id };
        db.AddRange(owner, learner, course, historical, enrollment);
        await db.SaveChangesAsync();
        var features = Options.Create(new FeatureOptions { ImmutableReleases = true, Workspaces = false });
        var authorization = new PlatformAuthorizationService(db, features);
        var publisher = new CourseReleaseService(db, TimeProvider.System);
        var editor = new EducatorController(db, null!, null!, null!, null!, null!, null!, null!, authorization, null!, features, publisher)
            { ControllerContext = Context(owner) };
        var reader = new ReleasesController(db, authorization, null!, features, TimeProvider.System) { ControllerContext = Context(learner) };
        async Task<bool> Legacy(Learner? viewer) => Enabled(await new CoursesController(db, null!, null!, null!, authorization, null!, features, null!)
            { ControllerContext = viewer == null ? new ControllerContext { HttpContext = new DefaultHttpContext() } : Context(viewer) }.GetCourseById(course.Id));

        Assert.False(await Legacy(owner));
        Assert.IsType<OkObjectResult>(await editor.UpdateBranding(course.Id, new() { ContentProtectionEnabled = true }, default));
        Assert.IsType<OkObjectResult>(await editor.UpdateBranding(course.Id, new() { Language = "English" }, default));
        Assert.True(await db.Courses.AsNoTracking().Select(c => c.ContentProtectionEnabled).SingleAsync());
        var protectedRelease = await publisher.PublishAsync(course.Id, owner.Id);
        Assert.False(Enabled(await reader.GetMyCourseRelease(course.Id, default)));
        Assert.False(await Legacy(learner));
        if (visibility != "Private") Assert.False(await Legacy(null)); // Metadata-only public preview.

        enrollment.ReleaseId = null;
        await db.SaveChangesAsync();
        Assert.True(await Legacy(learner));
        enrollment.ReleaseId = protectedRelease.Id;
        await db.SaveChangesAsync();
        Assert.IsType<OkObjectResult>(await editor.UnpublishCourse(course.Id, default));
        Assert.IsType<OkObjectResult>(await editor.UpdateBranding(course.Id, new() { ContentProtectionEnabled = false, Visibility = "Public" }, default));
        await publisher.PublishAsync(course.Id, owner.Id);
        Assert.False(await Legacy(owner));
        Assert.True(Enabled(await reader.GetMyCourseRelease(course.Id, default)));
        Assert.True(await Legacy(learner));
    }

    private static ControllerContext Context(Learner user) => new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
        new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Role, user.Role)], "test")) } };

    private static bool Enabled(IActionResult response) => JsonSerializer.SerializeToElement(
        Assert.IsType<OkObjectResult>(response).Value, JsonSerializerOptions.Web).GetProperty("contentProtectionEnabled").GetBoolean();
}
