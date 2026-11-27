using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IFA.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/analytics")]
    public sealed class AnalyticsController : BaseApiController
    {
        private readonly IApplicationDbContext _db;
        private readonly IPlatformAuthorizationService _authorization;
        private readonly TimeProvider _timeProvider;

        public AnalyticsController(
            IApplicationDbContext db,
            IPlatformAuthorizationService authorization,
            TimeProvider timeProvider)
        {
            _db = db;
            _authorization = authorization;
            _timeProvider = timeProvider;
        }

        [HttpGet("workspaces/{workspaceId:guid}/overview")]
        public async Task<IActionResult> WorkspaceOverview(
            Guid workspaceId,
            [FromQuery] DateTime? from,
            [FromQuery] DateTime? to,
            CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var managesWorkspace = await _authorization.CanManageWorkspaceAsync(accountId, workspaceId, cancellationToken);
            var manageableCourseIds = managesWorkspace
                ? null
                : await _authorization.GetManageableCourseIdsAsync(accountId, cancellationToken);
            var end = to?.ToUniversalTime() ?? _timeProvider.GetUtcNow().UtcDateTime;
            var start = from?.ToUniversalTime() ?? end.AddDays(-30);
            if (start >= end || end - start > TimeSpan.FromDays(366))
                return BadRequest(new { message = "Choose an analytics window of up to 366 days." });

            var courseIds = await _db.Courses
                .Where(course => course.WorkspaceId == workspaceId
                    && (managesWorkspace || manageableCourseIds!.Contains(course.Id)))
                .Select(course => course.Id)
                .ToListAsync(cancellationToken);
            if (!managesWorkspace && courseIds.Count == 0) return Forbid();
            var enrollments = _db.CourseEnrollments.Where(enrollment =>
                courseIds.Contains(enrollment.CourseId)
                && enrollment.EnrolledAt >= start
                && enrollment.EnrolledAt < end);
            var payments = _db.Payments.Where(payment =>
                courseIds.Contains(payment.CourseId)
                && payment.Status == "Completed"
                && payment.CompletedAt >= start
                && payment.CompletedAt < end);
            var enrollmentCount = await enrollments.CountAsync(cancellationToken);
            var completionCount = await enrollments.CountAsync(enrollment => enrollment.CompletedAt != null, cancellationToken);
            var revenue = await payments.SumAsync(payment => (decimal?)payment.Amount, cancellationToken) ?? 0;
            var reviews = await _db.CourseReviews
                .Where(review => courseIds.Contains(review.CourseId) && review.Status == "Published")
                .Select(review => review.Rating)
                .ToListAsync(cancellationToken);
            var enrollmentTrend = await enrollments
                .GroupBy(enrollment => enrollment.EnrolledAt.Date)
                .Select(group => new { date = group.Key, count = group.Count() })
                .OrderBy(item => item.date)
                .ToListAsync(cancellationToken);
            var revenueTrend = await payments
                .GroupBy(payment => payment.CompletedAt!.Value.Date)
                .Select(group => new { date = group.Key, amount = group.Sum(payment => payment.Amount) })
                .OrderBy(item => item.date)
                .ToListAsync(cancellationToken);
            var funnel = await _db.ProductActivityEvents
                .Where(activity => activity.WorkspaceId == workspaceId
                    && activity.OccurredAt >= start
                    && activity.OccurredAt < end)
                .GroupBy(activity => activity.EventType)
                .Select(group => new { eventType = group.Key, count = group.Count() })
                .ToListAsync(cancellationToken);
            var coursePerformance = await _db.Courses
                .Where(course => courseIds.Contains(course.Id))
                .OrderByDescending(course => course.UpdatedAt)
                .Select(course => new
                {
                    course.Id,
                    course.Title,
                    course.IsPublished,
                    course.IsArchived,
                    enrollments = _db.CourseEnrollments.Count(enrollment => enrollment.CourseId == course.Id),
                    activeLearners = _db.CourseEnrollments.Count(enrollment => enrollment.CourseId == course.Id && enrollment.Status == "Active"),
                    completions = _db.CourseEnrollments.Count(enrollment => enrollment.CourseId == course.Id && enrollment.CompletedAt != null),
                    averageProgress = _db.CourseEnrollments.Where(enrollment => enrollment.CourseId == course.Id).Select(enrollment => (double?)enrollment.ProgressPercentage).Average() ?? 0,
                    lessonCompletions = _db.LessonProgress.Count(progress => progress.IsCompleted && progress.Lesson!.Module!.CourseId == course.Id),
                    reviews = _db.CourseReviews.Count(review => review.CourseId == course.Id && review.Status == "Published")
                })
                .ToListAsync(cancellationToken);

            return Ok(new
            {
                window = new { start, end },
                courses = courseIds.Count,
                publishedReleases = await _db.CourseReleases.CountAsync(release =>
                    courseIds.Contains(release.CourseId) && release.PublishedAt >= start && release.PublishedAt < end,
                    cancellationToken),
                enrollments = enrollmentCount,
                activeLearners = await enrollments.Where(enrollment => enrollment.Status == "Active").Select(enrollment => enrollment.LearnerId).Distinct().CountAsync(cancellationToken),
                completions = completionCount,
                averageProgress = enrollmentCount == 0 ? 0 : Math.Round(await enrollments.AverageAsync(enrollment => (double)enrollment.ProgressPercentage, cancellationToken), 1),
                lessonCompletions = await _db.LessonProgress.CountAsync(progress => progress.IsCompleted
                    && progress.CompletedAt >= start
                    && progress.CompletedAt < end
                    && courseIds.Contains(progress.Lesson!.Module!.CourseId), cancellationToken),
                completionRate = enrollmentCount == 0 ? 0 : Math.Round(completionCount * 100d / enrollmentCount, 1),
                revenue,
                currency = "ETB",
                rating = reviews.Count == 0 ? 0 : Math.Round(reviews.Average(), 1),
                reviewCount = reviews.Count,
                followers = await _db.WorkspaceFollows.CountAsync(follow => follow.WorkspaceId == workspaceId, cancellationToken),
                enrollmentTrend,
                revenueTrend,
                funnel,
                coursePerformance
            });
        }

        [HttpGet("platform/operations")]
        public async Task<IActionResult> PlatformOperations(CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.PlatformAdmin, cancellationToken)
                || !int.TryParse(User.FindFirst("mfa_level")?.Value, out var mfaLevel)
                || mfaLevel < 1) return Forbid();
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            return Ok(new
            {
                generatedAt = now,
                queues = new
                {
                    authoring = await _db.AuthoringJobs.GroupBy(job => job.State).Select(group => new { state = group.Key, count = group.Count() }).ToListAsync(cancellationToken),
                    modules = await _db.GenerationJobs.GroupBy(job => job.Status).Select(group => new { state = group.Key, count = group.Count() }).ToListAsync(cancellationToken),
                    assets = await _db.AssetProcessingJobs.GroupBy(job => job.State).Select(group => new { state = group.Key, count = group.Count() }).ToListAsync(cancellationToken),
                    certificates = await _db.CertificateRenderJobs.GroupBy(job => job.State).Select(group => new { state = group.Key, count = group.Count() }).ToListAsync(cancellationToken),
                    outbox = new
                    {
                        pending = await _db.OutboxMessages.CountAsync(message => message.ProcessedAt == null && message.DeadLetteredAt == null, cancellationToken),
                        deadLettered = await _db.OutboxMessages.CountAsync(message => message.DeadLetteredAt != null, cancellationToken)
                    }
                },
                pendingDomains = await _db.CustomDomains.CountAsync(domain => domain.Status != "Verified" && domain.DisabledAt == null, cancellationToken),
                pendingPayments = await _db.Payments.CountAsync(payment => payment.Status == "Pending" || payment.Status == "Initializing", cancellationToken),
                openModerationCases = await _db.ModerationCases.CountAsync(moderation => moderation.Status == "Open", cancellationToken)
            });
        }
    }
}
