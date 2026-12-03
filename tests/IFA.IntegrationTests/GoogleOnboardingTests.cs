using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.API.Authentication;
using IFA.API.Controllers;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace IFA.IntegrationTests;

public sealed class GoogleOnboardingTests : IAsyncLifetime
{
    private const string Client = "test.apps.googleusercontent.com";
    private const string Callback = "https://app.example.test/auth/google/callback";
    private readonly ApplicationDbContext _db = new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite("Data Source=:memory:").Options);
    private readonly IOptions<FeatureOptions> _features = Options.Create(new FeatureOptions { OpaqueSessions = true, Workspaces = true, UnifiedAuthoring = true });
    private readonly IOptions<AuthOptions> _options = Options.Create(new AuthOptions { DataProtectionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), AppHosts = ["app.example.test"] });
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly Clock _time = new();
    private readonly TestEnvironment _env = new();
    private readonly IConfiguration _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["Auth:Google:ClientId"] = Client, ["Auth:Google:ClientSecret"] = "test-only", ["Auth:Google:RedirectUri"] = Callback }).Build();
    private GoogleSignIn _google = null!;
    private FakeExchange _exchange = null!;

    public async Task InitializeAsync()
    {
        await _db.Database.OpenConnectionAsync();
        await _db.Database.EnsureCreatedAsync();
        _exchange = new FakeExchange(_rsa);
        _google = Service(_config);
    }

    private GoogleSignIn Service(IConfiguration config)
    {
        var metadata = new OpenIdConnectConfiguration();
        metadata.SigningKeys.Add(new RsaSecurityKey(_rsa.ExportParameters(false)) { KeyId = "test" });
        return new GoogleSignIn(new HttpClient(_exchange), config, _env, new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata), new ApplicationSecretProtector(_options), _time);
    }

    public async Task DisposeAsync() { _rsa.Dispose(); _exchange.Dispose(); await _db.DisposeAsync(); }

    private AuthController Auth(Guid? accountId = null)
    {
        var controller = new AuthController(_db, null!, new OpaqueSessionService(_db, _options, _time), new AccountTokenService(_db, _time),
            new ApplicationSecretProtector(_options), new HostPolicyService(_options, _env, _db, _features), _features, _env, _config, _time) { ControllerContext = Context(accountId) };
        controller.HttpContext.Items[OpaqueBffAuthenticationHandler.VerifiedBffItem] = true;
        controller.Request.Headers[OpaqueBffAuthenticationHandler.HostHeader] = "app.example.test";
        controller.Request.Headers[OpaqueBffAuthenticationHandler.SiteHeader] = "App";
        return controller;
    }

    private static ControllerContext Context(Guid? id) => new() { HttpContext = new DefaultHttpContext { User = id.HasValue
        ? new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString()!)], "test")) : new ClaimsPrincipal() } };
    private WorkspacesController Workspaces(Guid id, Guid? sessionId = null)
    {
        var controller = new WorkspacesController(_db, new PlatformAuthorizationService(_db, _features), _time, new ApplicationSecretProtector(_options), _options) { ControllerContext = Context(id) };
        if (sessionId.HasValue) ((ClaimsIdentity)controller.User.Identity!).AddClaim(new Claim("session_id", sessionId.Value.ToString()));
        return controller;
    }
    private StudioCoursesController Studio(Guid id) => new(_db, new PlatformAuthorizationService(_db, _features), new AuthoringWorkspaceService(_db, _features), _features, _time, null!, null!) { ControllerContext = Context(id) };
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web) { ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles };
    private static JsonElement Body(IActionResult result) => JsonSerializer.SerializeToElement(Assert.IsAssignableFrom<ObjectResult>(result).Value, WireJson);

    private AuthController.GoogleFinishRequest Start(string intent)
    {
        var start = Assert.IsType<GoogleSignIn.StartResult>(Assert.IsType<OkObjectResult>(Auth().StartGoogle(new() { Intent = intent }, _google)).Value);
        var query = QueryHelpers.ParseQuery(new Uri(start.AuthorizeUrl).Query);
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.Equal(Callback, query["redirect_uri"].ToString());
        _exchange.Challenge = query["code_challenge"].ToString();
        _exchange.Nonce = query["nonce"].ToString();
        _exchange.Code = Guid.NewGuid().ToString("N");
        return new() { Ticket = start.Ticket, State = query["state"].ToString(), Code = _exchange.Code };
    }

    [Theory]
    [InlineData("state")][InlineData("ticket")][InlineData("timeout")][InlineData("nonce")][InlineData("audience")]
    [InlineData("issuer")][InlineData("expired")][InlineData("signature")][InlineData("email")][InlineData("azp")][InlineData("future-issued")]
    public async Task InvalidGoogleProofNeverIssuesAnAccountOrSession(string invalid)
    {
        var request = Start("Educator");
        if (invalid == "state") request.State = new string('x', 43);
        if (invalid == "ticket") request.Ticket = "not-a-ticket";
        if (invalid == "timeout") _time.Now = _time.Now.AddMinutes(11);
        _exchange.Invalid = invalid;
        Assert.IsType<UnauthorizedObjectResult>(await Auth().FinishGoogle(request, _google, default));
        Assert.False(await _db.Learners.AnyAsync()); Assert.False(await _db.AuthSessions.AnyAsync());
        if (invalid is "state" or "ticket" or "timeout") Assert.Equal(0, _exchange.Calls);
    }

    [Fact]
    public async Task MissingConfigOrUnsignedOrWrongHostDisablesGoogle()
    {
        var auth = Auth();
        Assert.IsType<NotFoundResult>(auth.StartGoogle(new() { Intent = "Educator" }, Service(new ConfigurationBuilder().Build())));
        auth.Request.Headers[OpaqueBffAuthenticationHandler.HostHeader] = "other.example.test";
        Assert.IsType<NotFoundResult>(auth.StartGoogle(new() { Intent = "Educator" }, _google));
        auth.Request.Headers[OpaqueBffAuthenticationHandler.HostHeader] = "app.example.test";
        auth.HttpContext.Items.Clear();
        Assert.Equal(JsonValueKind.Null, Body(auth.Providers(_google)).GetProperty("googleOrigin").ValueKind);
        Assert.IsType<NotFoundResult>(await auth.FinishGoogle(new(), _google, default));
        Assert.Equal(0, _exchange.Calls);
    }

    [Fact]
    public async Task EmailCollisionIsNeverLinkedAndReturningSubjectCannotUpgradeRoleSkipMfaOrDisablement()
    {
        var local = new Learner { Name = "Original", Email = "LOCAL@EXAMPLE.TEST", PasswordHash = "preserve" };
        _db.Add(local); await _db.SaveChangesAsync();
        _exchange.Email = "local@example.test";
        Assert.IsType<ConflictObjectResult>(await Auth().FinishGoogle(Start("Educator"), _google, default));
        Assert.Null(local.GoogleSubject); Assert.Equal("preserve", local.PasswordHash);
        _exchange.Email = "valid@gmail.com";
        Assert.IsType<NotFoundObjectResult>(await Auth().FinishGoogle(Start("SignIn"), _google, default));
        var request = Start("Learner");
        Assert.IsType<OkObjectResult>(await Auth().FinishGoogle(request, _google, default));
        Assert.IsType<UnauthorizedObjectResult>(await Auth().FinishGoogle(request, _google, default));
        var account = await _db.Learners.SingleAsync(x => x.GoogleSubject != null);
        Assert.Null(account.PasswordHash); Assert.False(account.EducatorOnboardingPending);
        _db.Add(new AccountMfaCredential { AccountId = account.Id, VerifiedAt = DateTime.UtcNow }); await _db.SaveChangesAsync();
        var mfa = Body(await Auth().FinishGoogle(Start("Educator"), _google, default));
        Assert.True(mfa.GetProperty("mfaRequired").GetBoolean()); Assert.False(mfa.TryGetProperty("sessionToken", out _));
        Assert.Equal("Learner", account.RegistrationIntent);
        account.DisabledAt = DateTime.UtcNow; await _db.SaveChangesAsync();
        Assert.IsType<UnauthorizedObjectResult>(await Auth().FinishGoogle(Start("SignIn"), _google, default));
        Assert.Equal(1, await _db.AuthSessions.CountAsync());
    }

    [Fact]
    public async Task ThirdPartyMailboxMustVerifyBeforeReceivingSessionOrPrivateAccess()
    {
        _exchange.Email = "someone@external.example";
        Assert.Equal("email_verification_required", Body(await Auth().FinishGoogle(Start("Educator"), _google, default)).GetProperty("code").GetString());
        var account = await _db.Learners.SingleAsync(); Assert.Null(account.EmailVerifiedAt);
        Assert.False(await _db.AuthSessions.AnyAsync()); Assert.Single(await _db.OutboxMessages.ToListAsync());
        Assert.IsType<ForbidResult>(await Workspaces(account.Id).Onboard(new() { Type = "Individual" }, _features, default));
    }

    [Theory]
    [InlineData("Individual")][InlineData("Organization")]
    public async Task OnboardOnceAllowsOnlyOwnPrivateDraftsAndNeverGrantsVerifiedRole(string type)
    {
        _exchange.Email = "educator@gmail.com";
        var login = Body(await Auth().FinishGoogle(Start("Educator"), _google, default));
        var owner = await _db.Learners.SingleAsync();
        var other = new Learner { Name = "Another person", Email = "other@example.test" };
        var existing = new EducatorWorkspace { Type = EducatorWorkspaceType.Organization, Status = EducatorWorkspaceStatus.Verified, Name = "Field Lab", Slug = "field-lab" };
        _db.AddRange(other, existing); await _db.SaveChangesAsync();
        Assert.True(Body(await Auth(owner.Id).GetMe(default)).GetProperty("educatorOnboardingRequired").GetBoolean());
        var setup = new WorkspacesController.OnboardRequest { Type = type, DisplayName = "Field Lab" };
        var created = Body(await Workspaces(owner.Id).Onboard(setup, _features, default));
        var workspaceId = created.GetProperty("workspaceId").GetGuid();
        Assert.NotEqual(existing.Id, workspaceId); Assert.NotEqual(existing.Slug, created.GetProperty("slug").GetString());
        Assert.IsType<ForbidResult>(await Workspaces(owner.Id).Onboard(setup, _features, default));
        Assert.IsType<ForbidResult>(await Workspaces(other.Id).Onboard(setup, _features, default));
        var me = Body(await Auth(owner.Id).GetMe(default));
        Assert.False(me.GetProperty("educatorOnboardingRequired").GetBoolean()); Assert.Equal(workspaceId, me.GetProperty("earlyAccessWorkspaceId").GetGuid());
        Assert.NotNull(await new OpaqueSessionService(_db, _options, _time).ValidateAsync(login.GetProperty("sessionToken").GetString()!, "app.example.test", AuthSiteScope.App, null, false));
        Assert.False(await _db.AccountRoleGrants.AnyAsync(g => g.Role == AccountRoleKind.Educator));
        Assert.IsType<ForbidResult>(await Studio(owner.Id).Create(new() { Mode = "Manual", WorkspaceId = existing.Id }, default));
        var privateRequest = new StudioCoursesController.PrivateDraftRequest { Title = "Unreleased", ClientRequestId = Guid.NewGuid() };
        var id = Body(await Studio(owner.Id).CreatePrivateDraft(privateRequest, default)).GetProperty("id").GetGuid();
        Assert.Equal(id, Body(await Studio(owner.Id).CreatePrivateDraft(privateRequest, default)).GetProperty("id").GetGuid());
        Assert.IsType<NotFoundResult>(await Studio(other.Id).UpdatePrivateDraft(id, privateRequest, default));
        privateRequest.Description = "Only the author can save this";
        Assert.IsType<NoContentResult>(await Studio(owner.Id).UpdatePrivateDraft(id, privateRequest, default));
        var course = await _db.Courses.SingleAsync(); Assert.Equal("Private", course.Visibility); Assert.False(course.IsPublished); Assert.False(course.IsPaid);
        Assert.Empty(await _db.AuthoringJobs.ToListAsync()); Assert.Empty(await _db.CourseReleases.ToListAsync());
        Assert.Single(Body(await Studio(owner.Id).PrivateDrafts(default)).EnumerateArray());
        var workspace = await _db.EducatorWorkspaces.SingleAsync(w => w.Id == workspaceId);
        workspace.Status = EducatorWorkspaceStatus.Suspended; await _db.SaveChangesAsync();
        Assert.IsType<ForbidResult>(await Studio(owner.Id).CreatePrivateDraft(privateRequest, default));
        Assert.IsType<ForbidResult>(await Workspaces(owner.Id).SubmitApplication(created.GetProperty("id").GetGuid(), default));
        Assert.Equal(JsonValueKind.Null, Body(await Auth(owner.Id).GetMe(default)).GetProperty("earlyAccessWorkspaceId").ValueKind);
    }

    [Fact]
    public async Task PasswordSignupRequiresMailboxProofAndOnlyTeachIntentGetsSetup()
    {
        foreach (var type in new[] { "Educator", "Learner" })
        {
            var email = $"{type.ToLowerInvariant()}@example.test";
            var auth = Auth();
            var registered = Body(await auth.Register(new() { Email = email, Name = type, Password = "local-test-password", AccountType = type }, default));
            Assert.True(registered.GetProperty("verificationRequired").GetBoolean());
            var credentials = new AuthController.LoginRequest { Email = email, Password = "local-test-password" };
            Assert.Equal("email_verification_required", Body(await auth.Login(credentials, default)).GetProperty("code").GetString());
            Assert.IsType<NoContentResult>(await auth.VerifyEmail(new() { Token = registered.GetProperty("developmentVerificationToken").GetString()! }, default));
            Assert.IsType<OkObjectResult>(await auth.Login(credentials, default));
            var id = (await _db.Learners.SingleAsync(a => a.Email == email)).Id;
            var me = Body(await Auth(id).GetMe(default));
            Assert.Equal(type == "Educator", me.GetProperty("educatorOnboardingRequired").GetBoolean());
            Assert.DoesNotContain("passwordHash", me.GetRawText()); Assert.DoesNotContain("securityStamp", me.GetRawText());
        }
    }

    [Theory]
    [InlineData("Individual")][InlineData("Organization")]
    public async Task AdvanceDecisionGrantsOnlyNewWorkspaceAndNormalAuthoringToCurrentVerifiedIdentity(string type)
    {
        _exchange.Email = "pilot@gmail.com";
        _options.Value.PreapprovedEducators.Add(new() { Email = " PILOT@GMAIL.COM ", WorkspaceType = type, OrganizationName = type == "Organization" ? "Vetted Teaching Lab" : null });
        var login = Body(await Auth().FinishGoogle(Start("Educator"), _google, default));
        var owner = await _db.Learners.SingleAsync();
        var sessionId = (await _db.AuthSessions.SingleAsync()).Id;
        var sessions = new OpaqueSessionService(_db, _options, _time);
        var old = await sessions.IssueAsync(owner.Id, "app.example.test", AuthSiteScope.App, 0, null, null);
        var controller = Workspaces(owner.Id, sessionId);
        var setup = new WorkspacesController.OnboardRequest { Type = type };
        var result = Body(await controller.Onboard(setup, _features, default));
        var workspace = await _db.EducatorWorkspaces.SingleAsync();
        Assert.Equal("Approved", result.GetProperty("status").GetString()); Assert.Equal(EducatorWorkspaceStatus.Verified, workspace.Status);
        if (type == "Organization") Assert.Equal("Vetted Teaching Lab", workspace.Name);
        var current = await sessions.ValidateAsync(login.GetProperty("sessionToken").GetString()!, "app.example.test", AuthSiteScope.App, null, false);
        Assert.NotNull(current); Assert.Contains(AccountRoleKind.Educator, current.Roles); Assert.DoesNotContain(AccountRoleKind.PlatformAdmin, current.Roles);
        Assert.Equal(workspace.Id, Assert.Single(current.WorkspaceIds)); Assert.Null(await sessions.ValidateAsync(old.SessionToken, "app.example.test", AuthSiteScope.App, null, false));
        Assert.Contains("Auth:PreapprovedEducators", (await _db.AuditEvents.SingleAsync(a => a.Action == "educator_application.preapproved")).MetadataJson);
        Assert.IsType<ForbidResult>(await controller.Onboard(setup, _features, default));
        Assert.Null(owner.EarlyAccessWorkspaceId); Assert.False(owner.EducatorOnboardingPending);
        foreach (var mode in new[] { "Manual", "Prompt", "Materials" })
        {
            Assert.IsType<CreatedAtActionResult>(await Studio(owner.Id).Create(new() { Mode = mode, WorkspaceId = workspace.Id,
                Title = "First draft", Prompt = "Course brief", SourceUrls = mode == "Materials" ? ["https://example.org/reading"] : [] }, default));
        }
        Assert.Equal(3, await _db.Courses.CountAsync(c => c.WorkspaceId == workspace.Id && !c.IsPublished));
    }

    [Theory]
    [InlineData("wildcard")][InlineData("different-email")][InlineData("synthetic-stamp")][InlineData("wrong-org")][InlineData("existing-org")][InlineData("missing-session")]
    public async Task AdvanceDecisionDoesNotApproveOtherMailboxesUnprovenStampsOrUnreviewedOrganizations(string denied)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var account = new Learner { Email = "pilot@example.test", Name = "Pilot", RegistrationIntent = "Educator", EducatorOnboardingPending = true,
            CreatedAt = now.AddDays(-1), EmailVerifiedAt = denied == "synthetic-stamp" ? now.AddDays(-1) : now };
        _db.AddRange(account, new AccountRoleGrant { AccountId = account.Id, Role = AccountRoleKind.Learner });
        if (denied == "existing-org") _db.Add(new EducatorWorkspace { Name = "Approved Org", Slug = "existing-org", Type = EducatorWorkspaceType.Organization, Status = EducatorWorkspaceStatus.Verified });
        await _db.SaveChangesAsync();
        _options.Value.PreapprovedEducators.Add(new() { Email = denied switch { "wildcard" => "*@example.test", "different-email" => "other@example.test", _ => account.Email },
            WorkspaceType = "Organization", OrganizationName = "Approved Org" });
        var session = await new OpaqueSessionService(_db, _options, _time).IssueAsync(account.Id, "app.example.test", AuthSiteScope.App, 0, null, null);
        var result = Body(await Workspaces(account.Id, denied == "missing-session" ? null : session.SessionId).Onboard(new() { Type = "Organization",
            DisplayName = denied == "wrong-org" ? "Different Org" : "Approved Org" }, _features, default));
        Assert.Equal("Draft", result.GetProperty("status").GetString()); Assert.Equal("Learner", account.Role);
        Assert.NotNull(account.EarlyAccessWorkspaceId); Assert.False(await _db.AccountRoleGrants.AnyAsync(g => g.Role == AccountRoleKind.Educator));
        Assert.False(await _db.AuditEvents.AnyAsync(a => a.Action == "educator_application.preapproved"));
    }

    [Fact]
    public async Task StaleOrganizationInviteCannotRestoreSuspendedMembershipOrRevokedEducatorGrant()
    {
        var inviter = new Learner { Email = "owner@example.test" };
        var recipient = new Learner { Email = "invited@gmail.com", GoogleSubject = "recipient", EmailVerifiedAt = DateTime.UtcNow };
        var workspace = new EducatorWorkspace { Type = EducatorWorkspaceType.Organization, Status = EducatorWorkspaceStatus.Verified, Slug = "verified-org" };
        var member = new WorkspaceMembership { WorkspaceId = workspace.Id, AccountId = recipient.Id, Role = WorkspaceMembershipRole.Admin, State = WorkspaceMembershipState.Suspended };
        var token = RandomNumberGenerator.GetBytes(32);
        var invitation = new WorkspaceInvitation { Email = recipient.Email, InvitedByAccountId = inviter.Id, WorkspaceId = workspace.Id,
            TokenHash = SHA256.HashData(token), CreatedAt = DateTime.UtcNow.AddHours(-1), ExpiresAt = DateTime.UtcNow.AddDays(1) };
        _db.AddRange(inviter, recipient, workspace, member, invitation, new AccountRoleGrant { AccountId = inviter.Id, Role = AccountRoleKind.Educator },
            new WorkspaceMembership { WorkspaceId = workspace.Id, AccountId = inviter.Id, Role = WorkspaceMembershipRole.Owner });
        await _db.SaveChangesAsync();
        var request = new WorkspacesController.AcceptInvitationRequest { Token = WebEncoders.Base64UrlEncode(token) };
        Assert.IsType<ForbidResult>(await Workspaces(recipient.Id).AcceptInvitation(request, default));
        member.State = WorkspaceMembershipState.Invited;
        var revoked = new AccountRoleGrant { AccountId = recipient.Id, Role = AccountRoleKind.Educator, IsActive = false, RevokedAt = DateTime.UtcNow };
        _db.Add(revoked); await _db.SaveChangesAsync();
        Assert.IsType<ForbidResult>(await Workspaces(recipient.Id).AcceptInvitation(request, default));
        Assert.False(revoked.IsActive); Assert.Null(invitation.AcceptedAt); Assert.Equal("Learner", recipient.Role);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeExchange(RSA key) : HttpMessageHandler
    {
        public string Challenge = "", Code = "", Nonce = "", Invalid = "", Email = "signed@gmail.com";
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri!.AbsoluteUri);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal(Client, form["client_id"].ToString()); Assert.Equal("test-only", form["client_secret"].ToString());
            Assert.Equal(Callback, form["redirect_uri"].ToString()); Assert.Equal("authorization_code", form["grant_type"].ToString());
            Assert.Equal(Challenge, WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))));
            if (form["code"].ToString() != Code) return new(HttpStatusCode.BadRequest);
            Code = "consumed";
            using var other = Invalid == "signature" ? RSA.Create(2048) : null;
            var jwt = new JwtSecurityToken(Invalid == "issuer" ? "https://untrusted.example" : GoogleSignIn.Issuer, Invalid == "audience" ? "other-client" : Client,
                [new("sub", "provider-subject"), new("email", Email), new("name", "Educator"), new("nonce", Invalid == "nonce" ? "wrong" : Nonce),
                    new("iat", DateTimeOffset.UtcNow.AddMinutes(Invalid == "future-issued" ? 10 : 0).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64),
                    new("email_verified", Invalid == "email" ? "false" : "true", ClaimValueTypes.Boolean), new("azp", Invalid == "azp" ? "other" : Client)],
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(Invalid == "expired" ? -5 : 5), new SigningCredentials(new RsaSecurityKey(other ?? key) { KeyId = "test" }, SecurityAlgorithms.RsaSha256));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id_token = new JwtSecurityTokenHandler().WriteToken(jwt), access_token = "must-not-be-retained" }) };
        }
    }
}
