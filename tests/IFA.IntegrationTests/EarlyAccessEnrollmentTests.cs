using IFA.API.Controllers;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class EarlyAccessEnrollmentTests
{
    [Fact]
    public async Task DeferredPaymentsNeverStartCheckoutOrMakeExistingPaidCoursesFree()
    {
        var payments = new PaymentsController(null!, null!, null!, null!, Options.Create(new FeatureOptions()), TimeProvider.System);
        Assert.IsType<NotFoundResult>(await payments.Initialize(new(), default));

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var learner = new Learner { Email = "learner@example.test" };
        var free = new Course { Title = "Free", Visibility = "Public", IsPublic = true, IsPublished = true };
        var paid = new Course { Title = "Previously paid", Visibility = "Public", IsPublic = true, IsPublished = true, IsPaid = true, PriceAmount = 25 };
        db.AddRange(learner, free, paid);
        await db.SaveChangesAsync();

        var refusal = await Assert.ThrowsAsync<CourseAccessException>(() => CourseAccess.EnrollAsync(db, paid.Id, learner.Id));
        Assert.Equal(409, refusal.StatusCode);
        Assert.Empty(await db.CourseEnrollments.ToListAsync());
        Assert.Equal("Active", (await CourseAccess.EnrollAsync(db, free.Id, learner.Id)).Status);
        db.CourseEnrollments.Add(new CourseEnrollment { CourseId = paid.Id, LearnerId = learner.Id, Status = "Active" });
        await db.SaveChangesAsync();
        Assert.True((await CourseAccess.GetAsync(db, paid.Id, learner.Id)).HasContentAccess);
    }
}
