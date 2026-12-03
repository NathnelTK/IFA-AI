using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.API.Controllers;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class PublicPresenceTests : IAsyncLifetime
{
    private readonly ApplicationDbContext _db = new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite("Data Source=:memory:").Options);
    private readonly IOptions<FeatureOptions> _features = Options.Create(new FeatureOptions { Workspaces = true, PublicPresence = true, CustomDomains = true });
    private readonly Learner _owner = new() { Name = "Solo educator", Email = "owner@example.test" };
    private readonly EducatorWorkspace _solo = new() { Slug = "solo", Type = EducatorWorkspaceType.Individual, Status = EducatorWorkspaceStatus.Verified };
    private readonly EducatorWorkspace _org = new() { Slug = "org", Type = EducatorWorkspaceType.Organization, Status = EducatorWorkspaceStatus.Verified };

    public async Task InitializeAsync()
    {
        await _db.Database.OpenConnectionAsync();
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(_owner, _solo, _org, new AccountRoleGrant { AccountId = _owner.Id, Role = AccountRoleKind.Educator },
            new WorkspaceMembership { AccountId = _owner.Id, WorkspaceId = _solo.Id, Role = WorkspaceMembershipRole.Owner },
            new WorkspaceMembership { AccountId = _owner.Id, WorkspaceId = _org.Id, Role = WorkspaceMembershipRole.Admin });
        await _db.SaveChangesAsync();
    }

    public Task DisposeAsync() => _db.DisposeAsync().AsTask();

    private SiteManagementController Manager(Guid accountId, IOptions<FeatureOptions>? features = null) => new(_db, new PlatformAuthorizationService(_db, features ?? _features), features ?? _features, Options.Create(new CustomDomainOptions()), TimeProvider.System)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, accountId.ToString())], "test")) } }
    };

    private static JsonElement Body(IActionResult response) => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(response).Value, JsonSerializerOptions.Web);

    [Fact]
    public async Task SoloProfileIsPrivateUntilPublishedAndUnpublishingAlsoRetiresPublicAliasAccess()
    {
        var manager = Manager(_owner.Id);
        var reader = new PublicSitesController(_db, _features);
        var fields = new SiteManagementController.EducatorProfileRequest {
            Slug = "Field Notes", DisplayName = "Ada", Bio = "Teaching with field observations.",
            LinksJson = """[{"label":"Atlas","url":"https://example.org/atlas"}]""", ExpertiseJson = """["Geology"]"""
        };
        Assert.Equal("Educator", Body(await manager.GetPresence(_solo.Id, default)).GetProperty("kind").GetString());
        Assert.IsType<OkObjectResult>(await manager.SaveEducatorProfile(_solo.Id, fields, default));
        Assert.IsType<NotFoundResult>(await reader.GetEducator("field-notes", default));

        var courses = new[] { "Open", "Archived", "Private", "Unlisted", "Draft", "No release", "Other workspace" }
            .Select(title => new Course { Title = title, WorkspaceId = title == "Other workspace" ? _org.Id : _solo.Id, IsPublished = title != "Draft",
                IsPublic = title != "Private", IsArchived = title == "Archived", Visibility = title is "Private" or "Unlisted" ? title : "Public" }).ToList();
        _db.AddRange(courses);
        var releases = courses.Where(course => course.Title != "No release").Select(course => new CourseRelease { CourseId = course.Id, Title = course.Title, Version = 1, PublishedByAccountId = _owner.Id }).ToList();
        _db.AddRange(releases);
        await _db.SaveChangesAsync();
        foreach (var release in releases) courses.Single(course => course.Id == release.CourseId).ActiveReleaseId = release.Id;
        await _db.SaveChangesAsync();

        Assert.IsType<NoContentResult>(await manager.PublishEducatorProfile(_solo.Id, default));
        var live = Body(await reader.GetEducator("field-notes", default));
        Assert.Equal(fields.Bio, live.GetProperty("bio").GetString());
        Assert.Equal("Atlas", Assert.Single(live.GetProperty("links").EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal("Open", Assert.Single(live.GetProperty("courses").EnumerateArray()).GetProperty("title").GetString());

        fields.Slug = "Atlas Studio";
        fields.ThemeJson = """{"showCourses":false,"showExpertise":false}""";
        Assert.IsType<OkObjectResult>(await manager.SaveEducatorProfile(_solo.Id, fields, default));
        Assert.Equal("/e/atlas-studio", Assert.IsType<RedirectResult>(await reader.GetEducator("field-notes", default)).Url);
        var updated = Body(await reader.GetEducator("atlas-studio", default));
        Assert.Empty(updated.GetProperty("courses").EnumerateArray());
        Assert.Empty(updated.GetProperty("expertise").EnumerateArray());
        Assert.IsType<NoContentResult>(await manager.UnpublishEducatorProfile(_solo.Id, default));
        Assert.IsType<NotFoundResult>(await reader.GetEducator("field-notes", default));
        Assert.IsType<NotFoundResult>(await reader.GetEducator("atlas-studio", default));
        Assert.Equal(fields.Bio, Body(await manager.GetPresence(_solo.Id, default)).GetProperty("profile").GetProperty("bio").GetString());
    }

    [Fact]
    public async Task ManagementRequiresCorrectWorkspaceTypeMembershipAndVerification()
    {
        var manager = Manager(_owner.Id);
        var fields = new SiteManagementController.EducatorProfileRequest { Slug = "ada", DisplayName = "Ada", Bio = "About Ada" };
        Assert.IsType<ConflictObjectResult>(await manager.SaveEducatorProfile(_org.Id, fields, default));
        Assert.IsType<ConflictObjectResult>(await manager.PublishEducatorProfile(_org.Id, default));
        Assert.IsType<ConflictObjectResult>(await manager.SaveOrganizationSite(_solo.Id, new(), default));
        Assert.IsType<ConflictObjectResult>(await manager.SaveOrganizationPage(_solo.Id, new(), default));
        Assert.IsType<ConflictObjectResult>(await manager.PublishOrganizationSite(_solo.Id, default));
        Assert.IsType<ConflictObjectResult>(await manager.AddDomain(_solo.Id, new(), default));
        fields.LinksJson = """[{"label":"Unsupported","url":"ftp://example.org/notes"}]""";
        Assert.IsType<BadRequestObjectResult>(await manager.SaveEducatorProfile(_solo.Id, fields, default));
        fields.LinksJson = "[]";

        var instructor = new Learner { Name = "Instructor", Email = "instructor@example.test" };
        _db.AddRange(instructor, new AccountRoleGrant { AccountId = instructor.Id, Role = AccountRoleKind.Educator },
            new WorkspaceMembership { AccountId = instructor.Id, WorkspaceId = _org.Id, Role = WorkspaceMembershipRole.Instructor });
        await _db.SaveChangesAsync();
        var other = Manager(instructor.Id);
        Assert.IsType<ForbidResult>(await other.GetPresence(_org.Id, default));
        Assert.IsType<ForbidResult>(await other.SaveEducatorProfile(_solo.Id, fields, default));
        Assert.IsType<OkObjectResult>(await manager.SaveEducatorProfile(_solo.Id, fields, default));
        Assert.IsType<NoContentResult>(await manager.PublishEducatorProfile(_solo.Id, default));
        _solo.Status = EducatorWorkspaceStatus.Suspended;
        await _db.SaveChangesAsync();
        Assert.IsType<ForbidResult>(await manager.SaveEducatorProfile(_solo.Id, fields, default));
        Assert.IsType<NotFoundResult>(await new PublicSitesController(_db, _features).GetEducator("ada", default));
    }

    [Fact]
    public async Task OrganizationPagesStillPublishAndExposeNavigableNamedPageTypes()
    {
        var manager = Manager(_owner.Id);
        var reader = new PublicSitesController(_db, _features);
        Assert.IsType<OkObjectResult>(await manager.SaveOrganizationSite(_org.Id, new() { Slug = "field-lab", Name = "Field Lab" }, default));
        Assert.IsType<ConflictObjectResult>(await manager.PublishOrganizationSite(_org.Id, default));
        var types = new[] { "Home", "About", "Courses", "Instructors", "Events", "Faq", "Privacy", "Terms" };
        foreach (var type in types)
            Assert.IsType<OkObjectResult>(await manager.SaveOrganizationPage(_org.Id, new() { PageType = type, NavigationOrder = Array.IndexOf(types, type), Title = type, SchemaJson = """{"sections":[{"type":"hero"}]}""" }, default));
        Assert.IsType<NoContentResult>(await manager.PublishOrganizationSite(_org.Id, default));
        foreach (var type in types)
        {
            var page = Body(await reader.GetOrganization("field-lab", type == "Home" ? null : type.ToLowerInvariant(), default));
            Assert.Equal(type, page.GetProperty("page").GetProperty("pageType").GetString());
            Assert.Equal(types, page.GetProperty("navigation").EnumerateArray().Select(item => item.GetProperty("pageType").GetString()));
        }
    }

    [Theory]
    [InlineData(EducatorWorkspaceType.Organization)]
    [InlineData(EducatorWorkspaceType.Individual)]
    public async Task OnboardingOwnerCanOnlySaveTheirPrivateDraftAtItsWorkspaceSlug(EducatorWorkspaceType type)
    {
        var creator = new Learner { Name = "New educator", Email = "new@example.test", EmailVerifiedAt = DateTime.UtcNow, RegistrationIntent = "Educator" };
        _db.Add(creator);
        await _db.SaveChangesAsync();
        var workspace = new EducatorWorkspace { CreatedByAccountId = creator.Id, Slug = "new-school-8f029eef", Type = type, Status = EducatorWorkspaceStatus.Draft };
        var membership = new WorkspaceMembership { WorkspaceId = workspace.Id, AccountId = creator.Id, Role = WorkspaceMembershipRole.Owner };
        _db.AddRange(workspace, membership, new EducatorApplication { WorkspaceId = workspace.Id, ApplicantAccountId = creator.Id });
        creator.EarlyAccessWorkspaceId = workspace.Id;
        await _db.SaveChangesAsync();
        var manager = Manager(creator.Id);
        var reader = new PublicSitesController(_db, _features);
        Assert.IsType<OkObjectResult>(await manager.GetPresence(workspace.Id, default));
        Assert.IsType<ForbidResult>(await manager.GetPresence(_org.Id, default));
        Assert.IsType<ForbidResult>(await Manager(_owner.Id).GetPresence(workspace.Id, default));
        Assert.IsType<ForbidResult>(await manager.AddDomain(workspace.Id, new() { Host = "school.example.test" }, default));

        if (type == EducatorWorkspaceType.Organization)
        {
            var fields = new SiteManagementController.OrganizationSiteRequest { Slug = "reserved-name", Name = "New school" };
            Assert.IsType<ForbidResult>(await manager.SaveOrganizationSite(workspace.Id, fields, default));
            fields.Slug = workspace.Slug;
            fields.LogoAssetId = Guid.NewGuid();
            Assert.IsType<ForbidResult>(await manager.SaveOrganizationSite(workspace.Id, fields, default));
            fields.LogoAssetId = null;
            Assert.IsType<OkObjectResult>(await manager.SaveOrganizationSite(workspace.Id, fields, default));
            foreach (var pageType in new[] { "Home", "Courses", "About" })
                Assert.IsType<OkObjectResult>(await manager.SaveOrganizationPage(workspace.Id, new() { PageType = pageType, Title = pageType,
                    SchemaJson = """{"sections":[{"type":"richText","body":"Private working copy."}]}""" }, default));
            Assert.IsType<ForbidResult>(await manager.PublishOrganizationSite(workspace.Id, default));
            Assert.IsType<NotFoundResult>(await reader.GetOrganization(workspace.Slug, "about", default));
            var site = await _db.OrganizationSites.SingleAsync(s => s.WorkspaceId == workspace.Id);
            site.IsPublished = true;
            await _db.SaveChangesAsync();
            Assert.IsType<ForbidResult>(await manager.SaveOrganizationSite(workspace.Id, fields, default));
            Assert.IsType<NotFoundResult>(await reader.GetOrganization(workspace.Slug, "about", default));
            Assert.IsType<NotFoundResult>(await reader.GetIntegrationLinks(workspace.Slug, default));
        }
        else
        {
            var fields = new SiteManagementController.EducatorProfileRequest { Slug = "reserved-name", DisplayName = "New educator", Bio = "Private introduction." };
            Assert.IsType<ForbidResult>(await manager.SaveEducatorProfile(workspace.Id, fields, default));
            fields.Slug = workspace.Slug;
            Assert.IsType<OkObjectResult>(await manager.SaveEducatorProfile(workspace.Id, fields, default));
            fields.Bio = "Revised introduction.";
            Assert.IsType<OkObjectResult>(await manager.SaveEducatorProfile(workspace.Id, fields, default));
            Assert.Equal(1, await _db.EducatorPublicProfiles.CountAsync(p => p.WorkspaceId == workspace.Id));
            Assert.IsType<ForbidResult>(await manager.PublishEducatorProfile(workspace.Id, default));
            Assert.IsType<NotFoundResult>(await reader.GetEducator(workspace.Slug, default));
        }
        membership.State = WorkspaceMembershipState.Revoked;
        await _db.SaveChangesAsync();
        Assert.IsType<ForbidResult>(await manager.GetPresence(workspace.Id, default));
    }

    [Fact]
    public async Task PublicInstructorDirectoryExposesOnlyVisibleActiveTeachersOfThisOrganization()
    {
        var site = new OrganizationSite { WorkspaceId = _org.Id, Slug = "field-lab", Name = "Field lab", IsPublished = true };
        _db.AddRange(site, new OrganizationSitePage { OrganizationSiteId = site.Id, PageType = OrganizationPageType.Instructors, Title = "Teaching team",
            SchemaJson = """{"sections":[{"type":"instructorGrid"}]}""" });
        var course = new Course { WorkspaceId = _org.Id, Title = "Field notes", IsPublic = true, IsPublished = true };
        var release = new CourseRelease { CourseId = course.Id, Title = course.Title, Version = 1, PublishedByAccountId = _owner.Id };
        _db.AddRange(course, release);
        foreach (var name in new[] { "Instructor", "Teaching owner", "Manager", "Invited", "Revoked", "Suspended", "Disabled", "Hidden", "Other workspace" })
        {
            var account = new Learner { Email = $"{name.Replace(' ', '-')}@example.test", Name = name, DisabledAt = name == "Disabled" ? DateTime.UtcNow : null };
            var member = new WorkspaceMembership { WorkspaceId = name == "Other workspace" ? _solo.Id : _org.Id, AccountId = account.Id,
                Role = name switch { "Teaching owner" => WorkspaceMembershipRole.Owner, "Manager" => WorkspaceMembershipRole.Admin, _ => WorkspaceMembershipRole.Instructor },
                State = name == "Invited" ? WorkspaceMembershipState.Invited : WorkspaceMembershipState.Active,
                RevokedAt = name == "Revoked" ? DateTime.UtcNow : null, SuspendedAt = name == "Suspended" ? DateTime.UtcNow : null };
            _db.AddRange(account, member, new WorkspaceInstructorProfile { MembershipId = member.Id, DisplayName = name, Title = "Fieldwork teacher", Bio = "Public teaching bio.", IsVisible = name != "Hidden" });
            if (name == "Teaching owner") _db.Add(new CourseInstructorAssignment { CourseId = course.Id, MembershipId = member.Id });
        }
        await _db.SaveChangesAsync();
        course.ActiveReleaseId = release.Id;
        await _db.SaveChangesAsync();

        var reader = new PublicSitesController(_db, _features);
        var roster = Body(await reader.GetOrganization(site.Slug, "instructors", default)).GetProperty("instructors").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Instructor", "Teaching owner" }, roster.Select(p => p.GetProperty("displayName").GetString()));
        Assert.All(roster, p => Assert.Equal(new[] { "displayName", "title", "bio" }, p.EnumerateObject().Select(property => property.Name)));
        _org.Status = EducatorWorkspaceStatus.Suspended;
        await _db.SaveChangesAsync();
        Assert.IsType<NotFoundResult>(await reader.GetOrganization(site.Slug, "instructors", default));
    }

    [Fact]
    public async Task DomainFlagBlocksRegistrationResolutionRedirectAndCustomHostSignInWithoutAlteringRecords()
    {
        var site = new OrganizationSite { WorkspaceId = _org.Id, Slug = "field-lab", Name = "Field lab", IsPublished = true };
        var domain = new CustomDomain { WorkspaceId = _org.Id, Host = "courses.school.test", Status = "Verified" };
        var external = new VerifiedExternalWebsite { WorkspaceId = _org.Id, Url = "https://school.test", Host = "school.test", Status = "Verified" };
        _db.AddRange(site, domain, external, new OrganizationSitePage { OrganizationSiteId = site.Id, PageType = OrganizationPageType.Home, Title = "Home", SchemaJson = """{"sections":[]}""" });
        await _db.SaveChangesAsync();
        var enabled = new PublicSitesController(_db, _features);
        Assert.IsType<OkObjectResult>(await enabled.ResolveHost(domain.Host));
        Assert.Equal(external.Url, Assert.IsType<RedirectResult>(await enabled.RedirectToExternalWebsite(site.Slug, default)).Url);

        var off = Options.Create(new FeatureOptions { Workspaces = true, PublicPresence = true });
        var manager = Manager(_owner.Id, off);
        var reader = new PublicSitesController(_db, off);
        Assert.IsType<NotFoundResult>(await manager.AddDomain(_org.Id, new() { Host = "new.school.test" }, default));
        Assert.IsType<NotFoundResult>(await manager.AddExternalWebsite(_org.Id, new() { Url = "https://another.test" }, default));
        Assert.IsType<NotFoundResult>(await reader.ResolveHost(domain.Host));
        Assert.IsType<NotFoundResult>(await reader.RedirectToExternalWebsite(site.Slug, default));
        Assert.IsType<OkObjectResult>(await reader.GetOrganization(site.Slug, null, default));
        Assert.IsType<OkObjectResult>(await reader.GetIntegrationLinks(site.Slug, default));
        var auth = Options.Create(new AuthOptions());
        var environment = new HostingEnvironment { EnvironmentName = "Production" };
        Assert.True(await new HostPolicyService(auth, environment, _db, _features).IsAllowedAsync(domain.Host, AuthSiteScope.Public));
        var hosts = new HostPolicyService(auth, environment, _db, off);
        Assert.False(await hosts.IsAllowedAsync(domain.Host, AuthSiteScope.Public));
        Assert.True(await hosts.IsAllowedAsync("witforge.com", AuthSiteScope.Public));
        var keptDomain = await _db.CustomDomains.SingleAsync();
        Assert.Equal((domain.Id, "Verified", (DateTime?)null), (keptDomain.Id, keptDomain.Status, keptDomain.DisabledAt));
        var kept = await _db.VerifiedExternalWebsites.SingleAsync();
        Assert.Equal((external.Id, "Verified"), (kept.Id, kept.Status));
    }

    [Fact]
    public async Task DomainFlagIsRecheckedBeforeExchangingAnAlreadyIssuedSsoCode()
    {
        const string host = "courses.school.test", callback = "https://courses.school.test/auth/callback", clientId = "school-site";
        _db.Add(new CustomDomain { WorkspaceId = _org.Id, Host = host, Status = "Verified" });
        await _db.SaveChangesAsync();
        var auth = Options.Create(new AuthOptions { Clients = [new SsoClientOptions { ClientId = clientId, TargetHost = host, TargetSite = "Public", RedirectUris = [callback] }] });
        var environment = new HostingEnvironment { EnvironmentName = "Production" };
        var sessions = new OpaqueSessionService(_db, auth, TimeProvider.System);
        var session = await sessions.IssueAsync(_owner.Id, "auth.witforge.com", AuthSiteScope.Auth, 0, null, null);
        var context = Manager(_owner.Id).ControllerContext;
        ((ClaimsIdentity)context.HttpContext.User.Identity!).AddClaim(new Claim("session_id", session.SessionId.ToString()));
        SsoController Controller(IOptions<FeatureOptions> features) => new(_db, sessions, new HostPolicyService(auth, environment, _db, features), auth, TimeProvider.System) { ControllerContext = context };
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var result = Body(await Controller(_features).AuthorizeClient(new() { ClientId = clientId, RedirectUri = callback, CodeChallenge = challenge, State = "test-state" }, default));
        var code = QueryHelpers.ParseQuery(new Uri(result.GetProperty("redirectUrl").GetString()!).Query)["code"].ToString();
        var off = Options.Create(new FeatureOptions { Workspaces = true, PublicPresence = true });
        Assert.IsType<BadRequestObjectResult>(await Controller(off).ExchangeCode(new() { ClientId = clientId, RedirectUri = callback, Code = code, CodeVerifier = verifier }, default));
        Assert.Null((await _db.OAuthAuthorizationCodes.SingleAsync()).ConsumedAt);
        Assert.False(await _db.AuthSessions.AnyAsync(s => s.HostScope == host));
    }
}
