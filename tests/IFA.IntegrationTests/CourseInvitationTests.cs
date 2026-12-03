using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using IFA.API.Controllers;
using IFA.Application.Common.Interfaces;
using IFA.Application.Courses.Commands;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using IFA.Infrastructure.Workers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class CourseInvitationTests : IAsyncLifetime
{
    private readonly DbContextOptions<ApplicationDbContext> _options = new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseSqlite($"Data Source=invite-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False").Options;
    private readonly Learner _owner = new() { Email = "owner@example.test" };
    private readonly Learner _recipient = new() { Email = "Recipient@example.test", CreatedAt = DateTime.UtcNow.AddMonths(-1) };
    private readonly Learner _other = new() { Email = "other@example.test", CreatedAt = DateTime.UtcNow.AddDays(-3), EmailVerifiedAt = DateTime.UtcNow };
    private readonly Course _course = new() { Title = "Confidential course title", Description = "Confidential summary", Visibility = "Private", IsPublished = true, ShareCode = "permanent-course-code" };
    private readonly AuthOptions _auth = new() { AppHosts = ["app.example.test"], DataProtectionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
    private readonly EmailOptions _mail = new();
    private readonly WorkerOptions _workers = new();
    private ApplicationDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _db = new(_options);
        await _db.Database.OpenConnectionAsync();
        await _db.Database.EnsureCreatedAsync();
        _course.CreatorLearnerId = _owner.Id;
        _db.AddRange(_owner, _recipient, _other, _course);
        await _db.SaveChangesAsync();
    }

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private CoursesController Api(Guid? accountId = null)
    {
        var features = Options.Create(new FeatureOptions());
        var service = new CourseSharingService(_db, new ApplicationSecretProtector(Options.Create(_auth)), Options.Create(_mail),
            Options.Create(_auth), features, Options.Create(_workers));
        return new(_db, null!, service, new ActivityService(_db), null!, null!, features, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = accountId.HasValue
                ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, accountId.ToString()!)], "test")) : new ClaimsPrincipal() } }
        };
    }

    private async Task<ShareCourseResult> ShareAsync(Guid? sender = null, string? email = " RECIPIENT@example.test ") =>
        Assert.IsType<ShareCourseResult>(Assert.IsType<OkObjectResult>(await Api(sender ?? _owner.Id)
            .ShareCourse(_course.Id, new() { RecipientEmail = email })).Value);

    private static CoursesController.InvitationRequest Request(ShareCourseResult share) => new() { Token = share.ShareUrl!.Split('#')[1] };

    private async Task Denied(int status, Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<CourseAccessException>(action);
        Assert.Equal(status, ex.StatusCode);
        Assert.DoesNotContain(_course.Title, ex.Message);
        Assert.DoesNotContain(_recipient.Email.ToLowerInvariant(), ex.Message.ToLowerInvariant());
    }

    [Theory]
    [InlineData("Private", "Open")]
    [InlineData("Public", "InviteOnly")]
    public async Task PreviewAndRedemptionRequireTheMatchingVerifiedAccount(string visibility, string mode)
    {
        _course.Visibility = visibility; _course.EnrollmentMode = mode;
        await _db.SaveChangesAsync();
        var share = await ShareAsync();
        var request = Request(share);
        var invite = await _db.CourseShareInvites.AsNoTracking().SingleAsync();
        Assert.False(share.EmailQueued);
        Assert.Null(share.ShareCode);
        Assert.StartsWith("/courses/join/invitation#", share.ShareUrl);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", request.Token);
        Assert.Equal(CourseSharingService.Digest(request.Token), invite.ShareCode);
        Assert.Equal("recipient@example.test", invite.RecipientEmail);
        Assert.Equal(invite.CreatedAt.AddDays(7), share.ExpiresAt);
        Assert.Empty(await _db.OutboxMessages.ToListAsync());
        Assert.DoesNotContain(request.Token, JsonSerializer.Serialize(await _db.Activities.AsNoTracking().Select(a => new { a.Title, a.Description, a.MetadataJson }).ToListAsync()));

        await Denied(401, () => Api().PreviewInvitation(request));
        await Denied(401, () => Api().RedeemInvitation(request));
        await Denied(401, () => Api().PreviewJoinCourse(request.Token));
        await Denied(404, () => Api().PreviewJoinCourse(_course.ShareCode));
        await Denied(404, () => Api(_recipient.Id).PreviewInvitation(new() { Token = invite.ShareCode }));
        await Denied(403, () => Api(_other.Id).PreviewInvitation(request));
        await Denied(403, () => Api(_other.Id).RedeemInvitation(request));
        await Denied(403, () => Api(_recipient.Id).PreviewInvitation(request));
        await Denied(403, () => CourseAccess.EnrollAsync(_db, _course.Id, _recipient.Id, invite.Id));
        _recipient.EmailVerifiedAt = _recipient.CreatedAt;
        await _db.SaveChangesAsync();
        await Denied(403, () => Api(_recipient.Id).RedeemInvitation(request));
        Assert.False(await _db.CourseShareInvites.Select(i => i.IsAccepted).SingleAsync());

        _recipient.EmailVerifiedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        var preview = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await Api(_recipient.Id).PreviewInvitation(request)).Value, JsonSerializerOptions.Web);
        Assert.Equal(_course.Title, preview.GetProperty("title").GetString());
        Assert.False(preview.TryGetProperty("recipientEmail", out _));
        Assert.IsType<OkObjectResult>(await Api(_recipient.Id).RedeemInvitation(request));
        await Denied(404, () => Api(_recipient.Id).RedeemInvitation(request));
        await Denied(404, () => Api(_recipient.Id).PreviewInvitation(request));
        Assert.Equal("Active", (await _db.CourseEnrollments.SingleAsync()).Status);
        Assert.Equal("Learner", _recipient.Role);
        Assert.Empty(await _db.AccountRoleGrants.ToListAsync());
        Assert.Empty(await _db.WorkspaceMemberships.ToListAsync());
    }

    [Fact]
    public async Task OnlyCurrentManagersOfPublishedCoursesCanIssueInvitations()
    {
        foreach (var invalid in new string?[] { null, " ", "not-an-email", "A <a@example.test>", "a@example.test\r\nb@example.test", "a@example.test,b@example.test" })
            await Denied(400, () => ShareAsync(email: invalid));
        _course.IsPublished = false;
        await _db.SaveChangesAsync();
        await Denied(409, () => ShareAsync());
        _course.IsPublished = true;
        var workspace = new EducatorWorkspace { Slug = "invitations", Type = EducatorWorkspaceType.Organization, Status = EducatorWorkspaceStatus.Verified };
        var member = new WorkspaceMembership { WorkspaceId = workspace.Id, AccountId = _other.Id, Role = WorkspaceMembershipRole.Instructor };
        var assignment = new CourseInstructorAssignment { MembershipId = member.Id, CourseId = _course.Id };
        _course.WorkspaceId = workspace.Id;
        _db.AddRange(workspace, member, assignment, new AccountRoleGrant { AccountId = _other.Id, Role = AccountRoleKind.Educator },
            new CourseEnrollment { LearnerId = _recipient.Id, CourseId = _course.Id, Status = "Active" });
        await _db.SaveChangesAsync();
        await Denied(403, () => ShareAsync(_recipient.Id));
        await Denied(403, () => ShareAsync(_owner.Id)); // creator without an active membership
        var request = Request(await ShareAsync(_other.Id));
        assignment.IsActive = false;
        await _db.SaveChangesAsync();
        await Denied(404, () => Api(_recipient.Id).PreviewInvitation(request));
        await Denied(404, () => Api(_recipient.Id).RedeemInvitation(request));
        await Denied(403, () => ShareAsync(_other.Id));
        Assert.Single(await _db.CourseShareInvites.ToListAsync());
    }

    [Fact]
    public async Task LegacyAndNewOrdinarySharesStillWorkButCannotBecomePrivateBearerInvites()
    {
        _course.Visibility = "Unlisted";
        var legacy = new CourseShareInvite { CourseId = _course.Id, SenderLearnerId = _owner.Id, ShareCode = "old-link" };
        _db.Add(legacy);
        await _db.SaveChangesAsync();
        var fresh = await ShareAsync(email: null);
        Assert.NotEqual(fresh.ShareCode, (await ShareAsync(email: null)).ShareCode);
        Assert.IsType<OkObjectResult>(await Api().PreviewJoinCourse(legacy.ShareCode));
        Assert.IsType<OkObjectResult>(await Api().PreviewJoinCourse(_course.ShareCode));
        Assert.IsType<OkObjectResult>(await Api().PreviewJoinCourse(fresh.ShareCode!));
        Assert.IsType<OkObjectResult>(await Api(_other.Id).JoinCourse(legacy.ShareCode));
        _course.Visibility = "Private";
        await _db.SaveChangesAsync();
        await Denied(404, () => Api().PreviewJoinCourse(_course.ShareCode));
        await Denied(404, () => Api(_recipient.Id).PreviewInvitation(Request(fresh)));
        await Denied(404, () => Api(_recipient.Id).JoinCourse(fresh.ShareCode!));
        await Denied(403, () => CourseAccess.EnrollAsync(_db, _course.Id, _recipient.Id));
    }

    [Fact]
    public async Task ExpiryAndEnrollmentErrorsDoNotConsumeOrPromoteAnEnrollment()
    {
        _recipient.EmailVerifiedAt = DateTime.UtcNow;
        _course.EnrollmentLimit = 0;
        await _db.SaveChangesAsync();
        var request = Request(await ShareAsync());
        await Denied(409, () => Api(_recipient.Id).RedeemInvitation(request));
        Assert.False(await _db.CourseShareInvites.Select(i => i.IsAccepted).SingleAsync());
        Assert.Empty(await _db.CourseEnrollments.ToListAsync());
        var pending = new CourseEnrollment { CourseId = _course.Id, LearnerId = _recipient.Id, Status = "PendingApproval" };
        _db.Add(pending);
        await _db.SaveChangesAsync();
        Assert.IsType<OkObjectResult>(await Api(_recipient.Id).RedeemInvitation(request));
        Assert.Equal("PendingApproval", (await _db.CourseEnrollments.AsNoTracking().SingleAsync()).Status);
        var second = Request(await ShareAsync());
        await _db.CourseShareInvites.Where(i => !i.IsAccepted).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, DateTime.UtcNow.AddDays(-8)));
        await Denied(404, () => Api(_recipient.Id).RedeemInvitation(second));
        await Denied(404, () => Api(_recipient.Id).PreviewInvitation(second));
    }

    [Fact]
    public async Task ConcurrentAttemptsWithTheSameVerifiedAccountHaveExactlyOneWinner()
    {
        _recipient.EmailVerifiedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        var token = Request(await ShareAsync()).Token;
        using var barrier = new Barrier(2);
        async Task<bool> Redeem()
        {
            await using var db = new ApplicationDbContext(_options);
            var (course, invite) = await CourseAccess.ResolveShareAsync(db, token, recipientId: _recipient.Id);
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
            try { await CourseAccess.EnrollAsync(db, course.Id, _recipient.Id, invite!.Id); return true; }
            catch (CourseAccessException ex) when (ex.StatusCode is 404 or 409) { return false; }
        }
        var results = await Task.WhenAll(Task.Run(Redeem), Task.Run(Redeem));
        Assert.Single(results, success => success);
        Assert.Single(await _db.CourseEnrollments.ToListAsync());
        Assert.Single(await _db.ProductActivityEvents.ToListAsync());
        Assert.True(await _db.CourseShareInvites.Select(i => i.IsAccepted).SingleAsync());
    }

    [Fact]
    public async Task SecureProviderQueuesOnlyAnEncryptedCredentialAndDeliversToTheBoundMailbox()
    {
        _mail.DeliveryMode = "Resend"; _mail.ApiKey = new string('x', 32); _mail.From = "Courses <courses@example.test>";
        var result = await ShareAsync();
        Assert.True(result.EmailQueued);
        Assert.Null(result.ShareUrl); Assert.Null(result.ShareCode);
        var queued = await _db.OutboxMessages.SingleAsync();
        var invite = await _db.CourseShareInvites.SingleAsync();
        Assert.Equal(CourseInvitationEmail.MessageType, queued.Type);
        Assert.Null(queued.ProcessedAt);
        var protector = new ApplicationSecretProtector(Options.Create(_auth));
        var fake = new RecordingMail();
        await CourseInvitationEmail.DeliverAsync(_db, queued, fake, protector, _mail, _auth, default);
        var email = Assert.Single(fake.Messages);
        Assert.Equal(invite.RecipientEmail, email.To);
        Assert.Equal(queued.DeduplicationKey, email.IdempotencyKey);
        var link = new Uri(email.TextBody.Split('\n')[^1]);
        Assert.Equal("https://app.example.test/courses/join/invitation", link.GetLeftPart(UriPartial.Path));
        var token = link.Fragment[1..];
        Assert.Equal(CourseSharingService.Digest(token), invite.ShareCode);
        Assert.DoesNotContain(token, JsonSerializer.Serialize(queued));
        Assert.DoesNotContain(_course.Title, email.TextBody);
        _course.IsPublished = false;
        await _db.SaveChangesAsync();
        await CourseInvitationEmail.DeliverAsync(_db, queued, fake, protector, _mail, _auth, default);
        Assert.Single(fake.Messages);
    }

    [Fact]
    public async Task InsecureOrDisabledDeliveryYieldsManualLinksNotQueuedEmail()
    {
        _mail.DeliveryMode = "Resend"; _mail.ApiKey = new string('x', 32); _mail.From = "courses@example.test";
        _workers.Outbox.Enabled = false;
        Assert.False((await ShareAsync()).EmailQueued);
        _workers.Outbox.Enabled = true;
        _mail.ApiUrl = "http://api.example.test/emails";
        Assert.False((await ShareAsync()).EmailQueued);
        _mail.ApiUrl = "https://api.example.test/emails";
        _auth.DataProtectionKey = "invalid";
        var manual = await ShareAsync();
        Assert.False(manual.EmailQueued); Assert.NotNull(manual.ShareUrl);
        Assert.Empty(await _db.OutboxMessages.ToListAsync());
    }

    [Fact]
    public async Task GrandfatheredAccountCanVerifyItsMailboxAndOpenTheInvitation()
    {
        _recipient.Email = _recipient.Email.ToLowerInvariant();
        _recipient.EmailVerifiedAt = _recipient.CreatedAt;
        await _db.SaveChangesAsync();
        var invitation = Request(await ShareAsync());
        await Denied(403, () => Api(_recipient.Id).PreviewInvitation(invitation));

        var protector = new ApplicationSecretProtector(Options.Create(_auth));
        var auth = new AuthController(_db, null!, null!, new AccountTokenService(_db, TimeProvider.System), protector,
            null!, Options.Create(new FeatureOptions { OpaqueSessions = true }), null!, null!, TimeProvider.System)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<AcceptedResult>(await auth.ResendVerification(new() { Email = _recipient.Email }, default));
        var message = await _db.OutboxMessages.SingleAsync(m => m.Type == "auth.email");
        var fake = new RecordingMail();
        using var services = new ServiceCollection().AddSingleton<ITransactionalEmailService>(fake)
            .AddSingleton<IApplicationSecretProtector>(protector).AddSingleton(Options.Create(_mail)).BuildServiceProvider();
        await OutboxDispatcherBackgroundService.DeliverAuthEmailAsync(services, message, default);
        var email = Assert.Single(fake.Messages);
        Assert.Equal(_recipient.Email, email.To);
        var token = System.Text.RegularExpressions.Regex.Match(email.TextBody, @"/verify-email\?token=([A-Za-z0-9_-]+)").Groups[1].Value;
        Assert.NotEmpty(token);
        Assert.DoesNotContain(token, message.PayloadJson);
        Assert.IsType<NoContentResult>(await auth.VerifyEmail(new() { Token = token }, default));
        Assert.IsType<OkObjectResult>(await Api(_recipient.Id).PreviewInvitation(invitation));
    }

    private sealed class RecordingMail : ITransactionalEmailService
    {
        public List<TransactionalEmail> Messages { get; } = [];
        public Task SendAsync(TransactionalEmail email, CancellationToken cancellationToken = default) { Messages.Add(email); return Task.CompletedTask; }
    }
}
