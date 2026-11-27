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

    private StudioCoursesController Controller() => new(Db, _scope.ServiceProvider.GetRequiredService<IPlatformAuthorizationService>(),
        new AuthoringWorkspaceService(Db, _features), _features, TimeProvider.System, null!, _llm)
    {
        ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, _owner.Id.ToString())], "test")) } }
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
        public string? Unavailable { get; set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            return Task.FromResult(new HttpResponseMessage(url == Unavailable ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.OK)
                { Content = new StringContent("public article content", Encoding.UTF8, url.EndsWith("/stream") ? "video/mp4" : "text/plain") });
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
