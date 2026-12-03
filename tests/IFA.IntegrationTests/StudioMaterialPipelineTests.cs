using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using IFA.API.Controllers;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using IFA.Infrastructure.Workers;
using IFA.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class StudioMaterialPipelineTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeLlmGateway _llm = new();
    private readonly FakeCourseGenerationService _generation = new();
    private readonly SourceHttp _web = new();
    private readonly Storage _storage = new();
    private readonly Learner _owner = new() { Name = "Educator", Email = "educator@example.test" };
    private readonly EducatorWorkspace _workspace = new() { Name = "Studio", Slug = "studio", Status = EducatorWorkspaceStatus.Verified };
    private ServiceProvider _provider = null!;
    private IServiceScope _scope = null!;
    private ApplicationDbContext Db => _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    private IOptions<FeatureOptions> _features = Options.Create(new FeatureOptions { Workspaces = true, UnifiedAuthoring = true, AssetUploads = true });

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddLogging().AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<IPlatformAuthorizationService, PlatformAuthorizationService>();
        services.AddScoped<ISourceIngestionService, SourceIngestionService>();
        services.AddSingleton<IAssetContentExtractor>(new AssetContentExtractor(null!));
        services.AddScoped<ISourceAnalysisService, SourceAnalysisService>();
        services.AddScoped<IBlueprintService, BlueprintService>();
        services.AddSingleton(_features).AddSingleton(Options.Create(new WorkerOptions()));
        services.AddSingleton(new WorkerIdentity("materials-test")).AddSingleton(TimeProvider.System);
        services.AddSingleton<IHttpClientFactory>(_web).AddSingleton<IObjectStorageService>(_storage);
        services.AddSingleton<ILlmGateway>(_llm).AddSingleton<ICourseGenerationService>(_generation);
        services.AddSingleton<AuthoringJobBackgroundService>().AddSingleton<ModuleGenerationBackgroundService>();
        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        await Db.Database.EnsureCreatedAsync();
        Db.AddRange(_owner, _workspace, new AccountRoleGrant { AccountId = _owner.Id, Role = AccountRoleKind.Educator },
            new WorkspaceMembership { AccountId = _owner.Id, WorkspaceId = _workspace.Id, Role = WorkspaceMembershipRole.Owner });
        await Db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { _scope.Dispose(); await _provider.DisposeAsync(); await _connection.DisposeAsync(); }

    private StudioCoursesController Controller(Guid? accountId = null) => new(Db, _scope.ServiceProvider.GetRequiredService<IPlatformAuthorizationService>(),
        new AuthoringWorkspaceService(Db, _features), _features, TimeProvider.System, new CourseReleaseService(Db, TimeProvider.System), _llm)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, (accountId ?? _owner.Id).ToString())], "test")) } }
    };

    private Asset Upload(string type, string name, string purpose = "CourseMaterial")
    {
        var asset = new Asset { WorkspaceId = _workspace.Id, OwnerAccountId = _owner.Id, OriginalFileName = name, ContentType = type,
            Purpose = purpose, Status = AssetStatus.Clean, CleanStorageKey = "private/" + name, QuarantineStorageKey = "quarantine/" + name };
        Db.Assets.Add(asset);
        return asset;
    }

    private static StudioCoursesController.MaterialModuleRequest Group(string name, string[]? urls = null, params Guid[] assets) =>
        new() { ModuleKey = name, Title = name, SourceUrls = urls?.ToList() ?? [], AssetIds = assets.ToList() };

    private StudioCoursesController.CreateDraftRequest Draft(params StudioCoursesController.MaterialModuleRequest[] groups) => new()
    {
        Title = "Educator title", Mode = "Materials", ClientRequestId = Guid.NewGuid(), WorkspaceId = _workspace.Id, MaterialModules = groups.ToList()
    };

    private async Task AnalyzeNextAsync()
    {
        var worker = _provider.GetRequiredService<AuthoringJobBackgroundService>();
        await worker.ProcessAsync(Assert.Single(await worker.ClaimAsync(default)), default);
        Db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task CreateIsAtomicScopedToCleanWorkspaceAssetsAndReplayable()
    {
        var video = Upload("video/mp4", "course.mp4");
        var cover = Upload("image/png", "cover.png", "CourseCover");
        var foreignWorkspace = new EducatorWorkspace { Name = "Second", Slug = "second" };
        var foreign = Upload("image/png", "other.png");
        foreign.WorkspaceId = foreignWorkspace.Id;
        Db.Add(foreignWorkspace);
        var request = Draft(Group("Watch", null, video.Id));
        request.CoverAssetId = cover.Id;
        video.Status = AssetStatus.Quarantined;
        await Db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await Controller().Create(request, default));
        video.Status = AssetStatus.Clean;
        await Db.SaveChangesAsync();
        request.MaterialModules[0].AssetIds = [foreign.Id];
        Assert.IsType<ConflictObjectResult>(await Controller().Create(request, default));
        request.MaterialModules[0].AssetIds = [cover.Id];
        Assert.IsType<ConflictObjectResult>(await Controller().Create(request, default));
        request.MaterialModules[0].AssetIds = [video.Id];
        request.SourceUrls = ["http://127.0.0.1/notes"];
        Assert.IsType<BadRequestObjectResult>(await Controller().Create(request, default));
        Assert.Empty(await Db.Courses.ToListAsync());
        Assert.Empty(await Db.AuthoringJobs.ToListAsync());
        request.SourceUrls = [];
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(request, default));
        Assert.IsType<OkObjectResult>(await Controller().Create(request, default));
        request.Title = "Different";
        Assert.IsType<ConflictObjectResult>(await Controller().Create(request, default));
        var course = Assert.Single(await Db.Courses.ToListAsync());
        Assert.Equal(cover.Id, course.CoverAssetId);
        Assert.Equal(2, await Db.AssetReferences.CountAsync(item => item.EntityId == course.Id && item.EntityType == nameof(Course)));
        Assert.Empty(await Db.AssetProcessingJobs.ToListAsync());
        var draft = await Db.AuthoringProjects.SingleAsync();
        Assert.IsType<AcceptedResult>(await Controller().Analyze(draft.Id, default));
        Assert.Single(await Db.AuthoringJobs.ToListAsync());
        await AnalyzeNextAsync();
        Assert.Equal(AuthoringProjectState.Reviewing, (await Db.AuthoringProjects.SingleAsync()).State);
        Assert.Equal($"/api/assets/{video.Id}/download", (await Db.Lessons.SingleAsync()).VideoUrl);
        Assert.Empty(_llm.Requests);
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task MixedDraftWaitsForDerivativesAndKeepsOnlyAssignedEvidenceAndMediaOnApproval()
    {
        const string url = "https://material.example.test/article";
        var text = Upload("text/plain", "notes.txt");
        var video = Upload("video/webm", "demonstration.webm");
        var image = Upload("image/png", "figure.png");
        var cached = Upload("text/markdown", "existing.md");
        var cachedLink = $"/api/assets/{cached.Id}/download";
        Db.AssetDerivatives.Add(new AssetDerivative { AssetId = cached.Id, Kind = "ExtractedText", StorageKey = "cached" });
        _storage.Text["cached"] = "previously extracted content";
        await Db.SaveChangesAsync();
        var request = Draft(Group("Documents", null, text.Id, cached.Id, video.Id), Group("Article", [url]), Group("Illustrations", null, image.Id));
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(request, default));
        var draft = await Db.AuthoringProjects.SingleAsync();
        await AnalyzeNextAsync();
        var job = await Db.AuthoringJobs.SingleAsync();
        Assert.Equal((AuthoringJobState.Queued, 0), (job.State, job.AttemptCount));
        Assert.Empty(_llm.Requests);
        var extract = await Db.AssetProcessingJobs.SingleAsync();
        Assert.Equal(text.Id, extract.AssetId);
        var token = Guid.NewGuid();
        extract.State = "Running";
        extract.LeaseToken = token;
        _storage.Text[text.CleanStorageKey!] = "text from clean file";
        await Db.SaveChangesAsync();
        var assetWorker = new AssetProcessingBackgroundService(_provider.GetRequiredService<IServiceScopeFactory>(), _storage, null!,
            new WorkerIdentity("test"), Options.Create(new WorkerOptions()), _features, TimeProvider.System, NullLogger<AssetProcessingBackgroundService>.Instance);
        await assetWorker.ProcessAsync(new(extract.Id, token), default);
        Db.ChangeTracker.Clear();
        Assert.Equal("Succeeded", (await Db.AssetProcessingJobs.SingleAsync()).State);
        (await Db.AuthoringJobs.SingleAsync()).AvailableAt = DateTime.UtcNow.AddSeconds(-1);
        await Db.SaveChangesAsync();
        var textLink = $"/api/assets/{text.Id}/download";
        var document = new CourseBlueprintDocument { Title = "Proposed", Description = "Grounded plan", Category = "Education", EstimatedDuration = "2h",
            Modules = [new BlueprintModule { Title = "Model title", Description = "Documents", Sources = [new() { Url = textLink }, new() { Url = cachedLink }],
                Chapters = [new() { Title = "Read the text", Summary = "Review both documents", SourceUrls = [textLink, cachedLink] }] },
                new BlueprintModule { Title = "Web", Description = "Article notes", Sources = [new() { Url = url }],
                    Chapters = [new() { Title = "Read article", Summary = "Use real text", SourceUrls = [url] }] }] };
        _llm.Handler = (call, _) => Task.FromResult(new LlmCompletionResult { Success = true, RawText = call.UserPrompt.StartsWith("Project title:", StringComparison.Ordinal)
            ? JsonSerializer.Serialize(document, JsonSerializerOptions.Web) : "[]" });
        await AnalyzeNextAsync();
        var reviewed = await Db.AuthoringProjects.SingleAsync();
        Assert.Equal(AuthoringProjectState.AwaitingSourceReview, reviewed.State);
        Assert.Empty(await Db.CourseBlueprints.ToListAsync());
        Assert.Empty(await Db.Modules.ToListAsync());
        Assert.Empty(await _provider.GetRequiredService<AuthoringJobBackgroundService>().ClaimAsync(default));
        Assert.IsType<AcceptedResult>(await Controller().ReviewMaterials(reviewed.Id, new(reviewed.Version, []), default));
        await AnalyzeNextAsync();
        var material = await Db.ProjectSources.ToListAsync();
        Assert.Equal(3, material.Count(source => source.Included && source.Status == "Extracted"));
        Assert.Equal(2, material.Count(source => !source.Included && source.Status == "ReferenceOnly"));
        Assert.Equal([url], _web.Requests);
        Assert.All(_llm.Requests, call => { Assert.Contains("public article content", call.UserPrompt); Assert.Contains("text from clean file", call.UserPrompt);
            Assert.DoesNotContain(video.Id.ToString(), call.UserPrompt); Assert.DoesNotContain(image.Id.ToString(), call.UserPrompt); });
        Assert.Equal(["Documents", "Article", "Illustrations"], await Db.Modules.OrderBy(module => module.ModuleNumber).Select(module => module.Title).ToListAsync());
        Assert.Equal(AuthoringProjectState.AwaitingApproval, (await Db.AuthoringProjects.SingleAsync()).State);
        Assert.IsType<AcceptedResult>(await Controller().ApproveDraft(draft.Id, default));
        var worker = _provider.GetRequiredService<ModuleGenerationBackgroundService>();
        var jobs = await worker.ClaimAsync(default);
        Assert.Equal(2, jobs.Count);
        foreach (var lease in jobs) await worker.RunJobAsync(lease, default);
        Db.ChangeTracker.Clear();
        Assert.Equal(AuthoringProjectState.Reviewing, (await Db.AuthoringProjects.SingleAsync()).State);
        var docRequest = _generation.ModuleRequests.Single(item => item.ModuleTitle == "Documents");
        Assert.Contains("text from clean file", docRequest.ResearchContext);
        Assert.Contains("previously extracted content", docRequest.ResearchContext);
        Assert.DoesNotContain("public article content", docRequest.ResearchContext);
        Assert.DoesNotContain(video.Id.ToString(), docRequest.ResearchContext);
        Assert.DoesNotContain("text from clean file", _generation.ModuleRequests.Single(item => item.ModuleTitle == "Article").ResearchContext);
        var modules = await Db.Modules.Include(module => module.Lessons).OrderBy(module => module.ModuleNumber).ToListAsync();
        Assert.Contains(modules[0].Lessons, lesson => lesson.VideoUrl == $"/api/assets/{video.Id}/download");
        Assert.Contains(modules[0].Lessons, lesson => lesson.ContentMarkdown.Contains(textLink));
        Assert.Contains(image.Id.ToString(), Assert.Single(modules[2].Lessons).ContentMarkdown);
    }

    [Fact]
    public async Task SourceReviewIsScopedAndAtomicAndOutlineRetryUsesOnlyReviewedEvidence()
    {
        _features.Value.ImmutableReleases = true;
        const string url = "https://material.example.test/current", actual = "The lab log is checked weekly.", stale = "The lab log is checked monthly.";
        var notes = Upload("text/plain", "old-policy.txt");
        Db.AssetDerivatives.Add(new AssetDerivative { AssetId = notes.Id, Kind = "ExtractedText", StorageKey = "old-text" });
        _storage.Text["old-text"] = stale;
        _web.Text[url] = actual;
        var outsider = new Learner { Name = "Other educator", Email = "other@example.test" };
        Db.Learners.Add(outsider);
        await Db.SaveChangesAsync();
        var request = Draft(Group("Compare", [url], notes.Id));
        request.Description = "Review the lab log.";
        request.LearningObjectives = ["Maintain the lab log."];
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(request, default));
        const string finding = "The notes say monthly; the current policy says weekly.";
        _llm.Handler = (_, _) => Task.FromResult(new LlmCompletionResult { Success = true, RawText = JsonSerializer.Serialize(new[] {
            new { kind = "Conflict", sourceIndexes = new[] { 0, 1 }, explanation = finding, suggestedResolutions = new[] { "Check which policy is current." } } }) });
        await AnalyzeNextAsync();
        var project = await Db.AuthoringProjects.SingleAsync();
        var version = project.Version;
        var conflict = await Db.SourceConflicts.SingleAsync();
        var noteSource = await Db.ProjectSources.SingleAsync(s => s.Url == $"/api/assets/{notes.Id}/download");
        Assert.Equal(AuthoringProjectState.AwaitingSourceReview, project.State);
        Assert.Null(conflict.ResolvedAt);
        var prompt = Assert.Single(_llm.Requests).UserPrompt;
        Assert.Contains(actual, prompt);
        Assert.Contains(stale, prompt);
        var status = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await Controller().Status(project.CourseId, default)).Value, JsonSerializerOptions.Web);
        var review = status.GetProperty("sourceReview");
        Assert.Equal(finding, review.GetProperty("conflicts")[0].GetProperty("explanation").GetString());
        Assert.Contains(review.GetProperty("sources").EnumerateArray(), s => s.GetProperty("excerpt").GetString() == stale);
        Assert.True(await StudioMaterials.PublicationBlockedAsync(Db, project.CourseId, default));
        Assert.IsType<ConflictObjectResult>(await Controller().Publish(project.Id, default));
        Assert.IsType<ConflictObjectResult>(await Controller().ApproveDraft(project.Id, default));
        Assert.IsType<ConflictObjectResult>(await Controller().Analyze(project.Id, default));
        Assert.IsType<ConflictObjectResult>(await Controller().Retry(project.Id, default));
        Assert.IsType<ConflictObjectResult>(await Controller().Restore(project.Id, default));
        var blueprint = _scope.ServiceProvider.GetRequiredService<IBlueprintService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => blueprint.GenerateAsync(new EducatorProject { Id = project.Id }));
        Assert.Single(_llm.Requests);
        Assert.Empty(await Db.CourseBlueprints.ToListAsync());
        Assert.Empty(await Db.Modules.ToListAsync());
        var correct = new StudioCoursesController.MaterialReviewRequest(version, [new(conflict.Id, "Exclude", noteSource.Id)]);
        Assert.IsType<ForbidResult>(await Controller(outsider.Id).ReviewMaterials(project.Id, correct, default));
        Assert.IsType<ForbidResult>(await Controller(outsider.Id).Status(project.Id, default));
        Assert.IsType<ConflictObjectResult>(await Controller().ReviewMaterials(project.Id, correct with { Version = version + 1 }, default));
        Assert.IsType<BadRequestObjectResult>(await Controller().ReviewMaterials(project.Id, new(version, []), default));
        Assert.IsType<BadRequestObjectResult>(await Controller().ReviewMaterials(project.Id, new(version, [new(Guid.NewGuid(), "Keep")]), default));
        Assert.IsType<BadRequestObjectResult>(await Controller().ReviewMaterials(project.Id, new(version, [new(conflict.Id, "Exclude", Guid.NewGuid())]), default));
        Assert.IsType<BadRequestObjectResult>(await Controller().ReviewMaterials(project.Id, new(version, [new(conflict.Id, "Merge")]), default));
        (await Db.Assets.SingleAsync(a => a.Id == notes.Id)).Status = AssetStatus.Rejected;
        await Db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await Controller().ReviewMaterials(project.Id, new(version, [new(conflict.Id, "Keep")]), default));
        Assert.Null((await Db.SourceConflicts.AsNoTracking().SingleAsync()).ResolvedAt);
        Assert.Single(await Db.AuthoringJobs.ToListAsync());

        Assert.IsType<AcceptedResult>(await Controller().ReviewMaterials(project.Id, correct, default));
        Assert.IsType<ConflictObjectResult>(await Controller().ReviewMaterials(project.Id, correct, default));
        Assert.False((await Db.ProjectSources.SingleAsync(s => s.Id == noteSource.Id)).Included);
        Assert.Equal("User", (await Db.SourceConflicts.SingleAsync()).ResolvedBy);
        Assert.False(await Db.AssetReferences.AnyAsync(r => r.EntityType == nameof(Course) && r.EntityId == project.CourseId && r.AssetId == notes.Id));
        var job = await Db.AuthoringJobs.SingleAsync(j => j.Kind == StudioMaterials.OutlineJob);
        job.MaxAttempts = 1;
        await Db.SaveChangesAsync();
        _llm.Handler = (_, _) => Task.FromResult(new LlmCompletionResult { Success = true, RawText = "{}" });
        await AnalyzeNextAsync();
        Assert.Equal(AuthoringProjectState.Failed, (await Db.AuthoringProjects.SingleAsync()).State);
        Assert.Empty(await Db.CourseBlueprints.ToListAsync());
        Assert.IsType<AcceptedResult>(await Controller().Retry(project.Id, default));
        var document = new CourseBlueprintDocument { Title = "Lab logs", Description = "Log review", Category = "Education", EstimatedDuration = "1h",
            Modules = [new() { Title = "Review a log", Description = "Checking records", Sources = [new() { Url = url }],
                Chapters = [new() { Title = "Check frequency", Summary = "Use the current policy", SourceUrls = [url] }] }] };
        _llm.Handler = (_, _) => Task.FromResult(new LlmCompletionResult { Success = true, RawText = JsonSerializer.Serialize(document, JsonSerializerOptions.Web) });
        await AnalyzeNextAsync();
        Assert.All(_llm.Requests.Skip(1), call => { Assert.StartsWith("Project title:", call.UserPrompt); Assert.Contains(actual, call.UserPrompt); Assert.DoesNotContain(stale, call.UserPrompt); });
        Assert.Single(await Db.SourceConflicts.ToListAsync());
        Assert.Single(_web.Requests);
        status = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(await Controller().Status(project.Id, default)).Value, JsonSerializerOptions.Web);
        Assert.Equal("Compare", status.GetProperty("outline")[0].GetProperty("title").GetString());
        Assert.Equal("Check frequency", status.GetProperty("outline")[0].GetProperty("topics")[0].GetString());
        Assert.True(await StudioMaterials.PublicationBlockedAsync(Db, project.CourseId, default));
        Assert.Empty(await Db.GenerationJobs.ToListAsync());
        Assert.IsType<AcceptedResult>(await Controller().ApproveDraft(project.Id, default));
        var worker = _provider.GetRequiredService<ModuleGenerationBackgroundService>();
        await worker.RunJobAsync(Assert.Single(await worker.ClaimAsync(default)), default);
        Db.ChangeTracker.Clear();
        Assert.DoesNotContain(stale, Assert.Single(_generation.ModuleRequests).ResearchContext);
        Assert.DoesNotContain(await Db.Lessons.ToListAsync(), l => l.ContentMarkdown.Contains(notes.Id.ToString()));
        Assert.False(await StudioMaterials.PublicationBlockedAsync(Db, project.CourseId, default));
        Assert.False((await Db.Courses.SingleAsync()).IsPublished);
        Assert.Empty(await Db.CourseReleases.ToListAsync());
        Assert.IsType<OkObjectResult>(await Controller().Publish(project.Id, default));
        Assert.True((await Db.Courses.SingleAsync()).IsPublished);
        Assert.Single(await Db.CourseReleases.ToListAsync());
    }

    [Fact]
    public async Task RetryPreservesAnInterruptedFindingAndKeepNotesReachOnlyReviewedGeneration()
    {
        const string url = "https://material.example.test/policy";
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(Draft(Group("Policy", [url])), default));
        var p = await Db.AuthoringProjects.SingleAsync();
        var source = await Db.ProjectSources.SingleAsync();
        source.Status = "Extracted";
        source.ExtractedContent = "The appendix is a historical timeline.";
        var saved = new SourceConflict { ProjectId = p.Id, Kind = "Unrelated", SourceIds = source.Id.ToString(), Explanation = "The appendix contains a timeline rather than policy instructions." };
        Db.SourceConflicts.Add(saved);
        (await Db.AuthoringJobs.SingleAsync()).State = AuthoringJobState.Failed;
        p.State = AuthoringProjectState.Failed;
        await Db.SaveChangesAsync();
        Assert.IsType<AcceptedResult>(await Controller().Retry(p.Id, default));
        await AnalyzeNextAsync();
        Assert.Empty(_web.Requests);
        Assert.Empty(_llm.Requests);
        p = await Db.AuthoringProjects.SingleAsync();
        Assert.Equal(AuthoringProjectState.AwaitingSourceReview, p.State);
        Assert.Equal(saved.Id, (await Db.SourceConflicts.SingleAsync()).Id);
        Assert.IsType<BadRequestObjectResult>(await Controller().ReviewMaterials(p.Id, new(p.Version, [new(saved.Id, "Exclude", source.Id)]), default));
        const string note = "Present the timeline as historical context.";
        Assert.IsType<AcceptedResult>(await Controller().ReviewMaterials(p.Id, new(p.Version, [new(saved.Id, "Keep", Note: note)]), default));

        // A retained finding arriving before the outline job runs must not be silently ignored, even on manual retry.
        var late = new SourceConflict { ProjectId = p.Id, Kind = "Unrelated", SourceIds = source.Id.ToString(), Explanation = "Review the appendix's relevance to the module." };
        Db.SourceConflicts.Add(late);
        await Db.SaveChangesAsync();
        await AnalyzeNextAsync();
        p = await Db.AuthoringProjects.SingleAsync();
        Assert.Equal(AuthoringProjectState.Failed, p.State);
        Assert.Empty(_llm.Requests);
        Assert.IsType<ConflictObjectResult>(await Controller().Retry(p.Id, default));
        Assert.IsType<AcceptedResult>(await Controller().ReviewMaterials(p.Id, new(p.Version, [new(late.Id, "Keep")]), default));
        var document = new CourseBlueprintDocument { Title = "Policy", Description = "Historical context", Category = "Education", EstimatedDuration = "1h",
            Modules = [new() { Title = "Policy", Description = "Read the appendix", Sources = [new() { Url = url }], Chapters = [new() { Title = "Timeline", Summary = "Read the timeline", SourceUrls = [url] }] }] };
        _llm.Handler = (_, _) => Task.FromResult(new LlmCompletionResult { Success = true, RawText = JsonSerializer.Serialize(document, JsonSerializerOptions.Web) });
        await AnalyzeNextAsync();
        Assert.Contains(note, Assert.Single(_llm.Requests).UserPrompt);
        Assert.IsType<AcceptedResult>(await Controller().ApproveDraft(p.Id, default));
        var worker = _provider.GetRequiredService<ModuleGenerationBackgroundService>();
        await worker.RunJobAsync(Assert.Single(await worker.ClaimAsync(default)), default);
        Assert.Contains(note, Assert.Single(_generation.ModuleRequests).ResearchContext);
    }

    [Fact]
    public async Task FailedUrlIsRetryableWithoutRecreatingDraftOrRefetchingSuccessfulSources()
    {
        const string good = "https://material.example.test/good", unavailable = "https://material.example.test/unavailable";
        _web.Unavailable = unavailable;
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(Draft(Group("Reading", [good, unavailable])), default));
        await AnalyzeNextAsync();
        var draft = await Db.AuthoringProjects.SingleAsync();
        Assert.Equal(AuthoringProjectState.Failed, draft.State);
        Assert.Contains("503", draft.FailureDetail);
        Assert.Equal("Extracted", (await Db.AuthoringSources.SingleAsync(source => source.Locator == good)).Status);
        Assert.Empty(_llm.Requests);
        var job = await Db.AuthoringJobs.SingleAsync();
        job.AttemptCount = job.MaxAttempts;
        await Db.SaveChangesAsync();
        Assert.IsType<AcceptedResult>(await Controller().Retry(draft.Id, default));
        Assert.Equal(0, job.AttemptCount);
        await AnalyzeNextAsync();
        Assert.Equal(1, _web.Requests.Count(url => url == good));
        Assert.Equal(2, _web.Requests.Count(url => url == unavailable));
        Assert.Single(await Db.Courses.ToListAsync());
        Assert.Single(await Db.AuthoringJobs.ToListAsync());
    }

    [Fact]
    public async Task ExistingPendingDraftCanAttachAndAnalyzeWithoutFetchingVideoBytesOrClaimingTranscript()
    {
        const string media = "https://material.example.test/stream", youtube = "https://youtu.be/QWERTYuiop1";
        var image = Upload("image/png", "screenshot.png");
        await Db.SaveChangesAsync();
        var request = Draft(Group("Watch", [media, youtube]));
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(request, default));
        var project = await Db.AuthoringProjects.SingleAsync();
        Db.Remove(await Db.AuthoringJobs.SingleAsync());
        project.State = AuthoringProjectState.Draft; // State persisted by the previous Studio create endpoint.
        await Db.SaveChangesAsync();
        Assert.IsType<AcceptedResult>(await Controller().AttachAssetSource(project.Id, image.Id, "Watch", "Watch", default));
        Assert.IsType<NoContentResult>(await Controller().AttachAssetSource(project.Id, image.Id, "Watch", "Watch", default));
        Assert.Empty(await Db.AssetProcessingJobs.ToListAsync());
        _web.Unavailable = "https://www.youtube.com/api/timedtext?lang=en&v=QWERTYuiop1";
        Assert.IsType<AcceptedResult>(await Controller().Analyze(project.Id, default));
        await AnalyzeNextAsync();
        Assert.Equal(AuthoringProjectState.Reviewing, (await Db.AuthoringProjects.SingleAsync()).State);
        var lessons = await Db.Lessons.ToListAsync();
        Assert.Equal(3, lessons.Count);
        Assert.Contains(lessons, lesson => lesson.VideoUrl == media);
        Assert.Contains(lessons, lesson => lesson.YouTubeVideoId == "QWERTYuiop1");
        Assert.Contains(lessons, lesson => lesson.ContentMarkdown.Contains($"/api/assets/{image.Id}/download"));
        Assert.Empty(_llm.Requests);
        Assert.All(await Db.ProjectSources.ToListAsync(), source => { Assert.Equal("ReferenceOnly", source.Status); Assert.Null(source.ExtractedContent); });
    }

    [Fact]
    public async Task UploadedWordAndCaptionsUseRealTextNotBinaryNames()
    {
        var extractor = new AssetContentExtractor(null!);
        using var docx = new MemoryStream();
        using (var zip = new ZipArchive(docx, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
            writer.Write("<document><t>Actual words</t><t>from the document</t></document>");
        docx.Position = 0;
        var text = await extractor.ExtractAsync(docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "notes.docx");
        Assert.Contains("Actual words", text);
        Assert.Contains("from the document", text);
        using var captions = new MemoryStream("WEBVTT\n\n00:00.000 --> 00:01.000\nSpoken words\n"u8.ToArray());
        Assert.Equal("Spoken words", await extractor.ExtractAsync(captions, "text/vtt", "captions.vtt"));
        using var empty = new MemoryStream("WEBVTT\n\n00:00.000 --> 00:01.000\n"u8.ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => extractor.ExtractAsync(empty, "text/vtt", "empty.vtt"));
        Assert.False(AssetContentExtractor.IsTextDocument("video/mp4"));
        await Assert.ThrowsAsync<NotSupportedException>(() => extractor.ExtractAsync(Stream.Null, "video/mp4", "video.pptx"));
    }

    [Fact]
    public async Task InterruptedLastAnalysisAttemptCanBeExplicitlyRetried()
    {
        Assert.IsType<CreatedAtActionResult>(await Controller().Create(Draft(Group("Files", ["https://material.example.test/image.png"])), default));
        var job = await Db.AuthoringJobs.SingleAsync();
        job.State = AuthoringJobState.Running;
        job.AttemptCount = job.MaxAttempts;
        job.LeaseToken = Guid.NewGuid();
        job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await Db.SaveChangesAsync();
        Assert.Empty(await _provider.GetRequiredService<AuthoringJobBackgroundService>().ClaimAsync(default));
        Db.ChangeTracker.Clear();
        Assert.IsType<AcceptedResult>(await Controller().Retry(job.AuthoringProjectId, default));
        await AnalyzeNextAsync();
        Assert.Equal(AuthoringProjectState.Reviewing, (await Db.AuthoringProjects.SingleAsync()).State);
        Assert.Single(await Db.Lessons.ToListAsync());
    }

    private sealed class SourceHttp : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];
        public Dictionary<string, string> Text { get; } = [];
        public string? Unavailable { get; set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(new HttpResponseMessage(url == Unavailable ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK)
                { Content = new StringContent(Text.GetValueOrDefault(url, "public article content"), Encoding.UTF8, url.EndsWith("/stream") ? "video/mp4" : "text/plain") });
        }
    }

    private sealed class Storage : IObjectStorageService
    {
        public Dictionary<string, string> Text { get; } = [];
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(Text[key])));
        public Task<SignedUploadUrl> CreateUploadUrlAsync(string key, string type, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
        public Task<StoredObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> BeginMultipartUploadAsync(string key, string type, CancellationToken ct) => throw new NotSupportedException();
        public Task<SignedUploadUrl> CreatePartUploadUrlAsync(string key, string id, int number, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
        public Task CompleteMultipartUploadAsync(string key, string id, IReadOnlyList<UploadedPart> parts, CancellationToken ct) => throw new NotSupportedException();
        public Task AbortMultipartUploadAsync(string key, string id, CancellationToken ct) => throw new NotSupportedException();
        public Task PromoteAsync(string from, string to, CancellationToken ct) => throw new NotSupportedException();
        public async Task PutAsync(string key, Stream src, string type, CancellationToken ct)
        {
            using var reader = new StreamReader(src, leaveOpen: true);
            Text[key] = await reader.ReadToEndAsync(ct);
        }
        public Task DeleteAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> CreateReadUrlAsync(string key, string? name, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
    }
}
