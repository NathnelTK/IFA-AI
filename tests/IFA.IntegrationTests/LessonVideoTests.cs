using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.API.Controllers;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Services;
using IFA.Infrastructure.Workers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IFA.IntegrationTests;

public sealed class LessonVideoTests : IAsyncLifetime
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly Learner _owner = new() { Name = "Owner", Email = "video-owner@example.test" };
    private readonly Learner _student = new() { Name = "Student", Email = "video-student@example.test" };
    private readonly EducatorWorkspace _ws = new() { Name = "Video studio", Slug = "video-studio", Status = EducatorWorkspaceStatus.Verified };
    private readonly Course _course = new() { Title = "Studio", Description = "Workshop", LearningObjectives = ["Demonstrate a skill"] };
    private readonly Module _module = new() { Title = "Introduction", ModuleNumber = 1, GenerationStatus = ModuleGenerationStatus.Ready };
    private readonly Lesson _lesson = new() { Title = "Educator's title", ContentMarkdown = "Practice", LessonNumber = 1, TranscriptText = "My own transcript" };
    private readonly IOptions<FeatureOptions> _features = Options.Create(new FeatureOptions { Workspaces = true, AssetUploads = true, ImmutableReleases = true });
    private readonly IOptions<LocalWhisperOptions> _whisper = Options.Create(new LocalWhisperOptions { Enabled = true, TimeoutSeconds = 5 });
    private readonly Storage _storage = new();
    private readonly Speech _speech = new();
    private ServiceProvider _services = null!;
    private IServiceScope _scope = null!;
    private ApplicationDbContext Db => _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    private Asset _video = null!, _ownVtt = null!;

    public async Task InitializeAsync()
    {
        await _conn.OpenAsync();
        _services = new ServiceCollection().AddDbContext<ApplicationDbContext>(b => b.UseSqlite(_conn)).AddSingleton(_whisper)
            .AddSingleton<ILocalVideoTranscriber>(_speech).BuildServiceProvider();
        _scope = _services.CreateScope();
        await Db.Database.EnsureCreatedAsync();
        _course.WorkspaceId = _ws.Id; _course.CreatorLearnerId = _owner.Id; _module.CourseId = _course.Id; _lesson.ModuleId = _module.Id;
        Db.AddRange(_owner, _student, _ws, _course, _module, _lesson, new AccountRoleGrant { AccountId = _owner.Id, Role = AccountRoleKind.Educator },
            new WorkspaceMembership { AccountId = _owner.Id, WorkspaceId = _ws.Id, Role = WorkspaceMembershipRole.Owner });
        _video = Asset("demo.mp4", "video/mp4", [0, 0, 0, 24, .. "ftypisom"u8.ToArray()]);
        _ownVtt = Asset("own.vtt", "text/vtt", "WEBVTT\n\n00:00:00.000 --> 00:00:01.000\nMy captions\n"u8.ToArray());
        await Db.SaveChangesAsync();
    }

    public async Task DisposeAsync() { _scope.Dispose(); await _services.DisposeAsync(); await _conn.DisposeAsync(); }
    private Asset Asset(string name, string type, byte[] content)
    {
        var digest = Convert.ToHexString(SHA256.HashData(content));
        var asset = new Asset { WorkspaceId = _ws.Id, OwnerAccountId = _owner.Id, Purpose = "CourseMaterial", OriginalFileName = name, ContentType = type,
            Status = AssetStatus.Clean, ScannedAt = DateTime.UtcNow, SizeBytes = content.Length, VerifiedSha256 = digest, ExpectedSha256 = digest,
            QuarantineStorageKey = $"quarantine/{name}", CleanStorageKey = $"private/{name}" };
        Db.Add(asset); _storage.Files[asset.CleanStorageKey] = (content, type); return asset;
    }
    private ControllerContext Actor(Guid id) => new() { HttpContext = new DefaultHttpContext { RequestServices = _scope.ServiceProvider,
        User = new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Role, "Educator")], "test")) } };
    private EducatorController Editor(Guid? actor = null) => new(Db, null!, null!, null!, null!, null!, null!, null!, new PlatformAuthorizationService(Db, _features), null!, _features, null!) { ControllerContext = Actor(actor ?? _owner.Id) };
    private AssetsController Assets(Guid actor) => new(Db, new PlatformAuthorizationService(Db, _features), _storage, _features, Options.Create(new ObjectStorageOptions()), TimeProvider.System) { ControllerContext = Actor(actor) };
    private Task<IActionResult> Generate(Guid? actor = null) => Editor(actor).GenerateVideoTranscription(_course.Id, _lesson.Id, _video.Id, _whisper, default);
    private Task<IActionResult> Save(string? video, string? captions, string? transcript = null) => Editor().UpdateModule(_course.Id, _module.Id, new() { Lessons = [new() {
        Id = _lesson.Id, Title = _lesson.Title, Order = 1, Content = "Practice", VideoUrl = video, CaptionUrl = captions, TranscriptText = transcript }] }, default);
    private async Task RunWorker(string kind)
    {
        var job = await Db.AssetProcessingJobs.SingleAsync(j => j.Kind == kind);
        job.State = "Running"; job.LeaseToken = Guid.NewGuid(); job.AttemptCount++;
        await Db.SaveChangesAsync();
        var worker = new AssetProcessingBackgroundService(_services.GetRequiredService<IServiceScopeFactory>(), _storage, new Scanner(), new("video-test"),
            Options.Create(new WorkerOptions()), _features, TimeProvider.System, NullLogger<AssetProcessingBackgroundService>.Instance);
        await worker.ProcessAsync(new(job.Id, job.LeaseToken.Value), default);
        Db.ChangeTracker.Clear();
    }
    private static JsonElement Body(IActionResult response) => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(response).Value, JsonSerializerOptions.Web);

    [Fact]
    public async Task ScanUsesImmutableCopyAndNeverRequestsTranscription()
    {
        _storage.Files[_video.QuarantineStorageKey] = _storage.Files[_video.CleanStorageKey!];
        _video.CleanStorageKey = null; _video.ScannedAt = null; _video.VerifiedSha256 = null; _video.Status = AssetStatus.Quarantined;
        _storage.ReplacePresignedSourceAfterCopy = true;
        Db.Add(new AssetProcessingJob { AssetId = _video.Id, Kind = "Scan" });
        await Db.SaveChangesAsync();
        await RunWorker("Scan");
        var video = await Db.Assets.SingleAsync(a => a.Id == _video.Id);
        Assert.True(LocalVideoTranscriber.IsScannedVideo(video));
        Assert.Equal(video.VerifiedSha256, Convert.ToHexString(SHA256.HashData(_storage.Files[video.CleanStorageKey!].Bytes)));
        Assert.Single(await Db.AssetProcessingJobs.ToListAsync());
        Assert.Empty(await Db.AssetDerivatives.ToListAsync());
        Assert.Equal(0, _speech.Calls);
        await RunWorker("Scan"); // Replay after the private object has already been promoted.
        Assert.Equal("Succeeded", (await Db.AssetProcessingJobs.SingleAsync()).State);
        Assert.Equal(AssetStatus.Clean, (await Db.Assets.SingleAsync(a => a.Id == _video.Id)).Status);
    }

    [Fact]
    public async Task ExplicitPreviewDoesNotChangeOwnMediaAndOnlyAcceptedSavedCaptionsReachPinnedLearner()
    {
        var video = LocalVideoTranscriber.DownloadUrl(_video.Id); var own = LocalVideoTranscriber.DownloadUrl(_ownVtt.Id);
        Assert.IsType<OkObjectResult>(await Save(video, own));
        Assert.Empty(await Db.AssetProcessingJobs.ToListAsync());
        Assert.Equal("NotRequested", Body(await Editor().GetVideoTranscription(_course.Id, _lesson.Id, _video.Id, _storage, default)).GetProperty("state").GetString());
        Assert.IsType<ForbidResult>(await Generate(_student.Id));
        Assert.IsType<ForbidResult>(await Editor(_student.Id).GetVideoTranscription(_course.Id, _lesson.Id, _video.Id, _storage, default));
        Assert.IsType<AcceptedResult>(await Generate()); Assert.IsType<AcceptedResult>(await Generate());
        await RunWorker(LocalVideoTranscriber.JobKind);
        var preview = Body(await Editor().GetVideoTranscription(_course.Id, _lesson.Id, _video.Id, _storage, default));
        Assert.Equal("Ready", preview.GetProperty("state").GetString());
        Assert.Contains("00:00:01.230 --> 00:00:02.450", preview.GetProperty("webVtt").GetString());
        var lesson = await Db.Lessons.SingleAsync();
        Assert.Equal(("Educator's title", "My own transcript", own), (lesson.Title, lesson.TranscriptText, lesson.CaptionUrl));
        var derivative = await Db.AssetDerivatives.SingleAsync();
        Assert.IsType<ForbidResult>(await Assets(_owner.Id).DownloadCaptions(_video.Id, derivative.Id, default));
        var releases = new CourseReleaseService(Db, TimeProvider.System);
        var first = await releases.PublishAsync(_course.Id, _owner.Id);
        var enrollment = new CourseEnrollment { CourseId = _course.Id, LearnerId = _student.Id, ReleaseId = first.Id, Status = "Active" };
        Db.Add(enrollment); await Db.SaveChangesAsync();
        Assert.IsType<RedirectResult>(await Assets(_student.Id).Download(_ownVtt.Id, default));
        (await Db.Courses.SingleAsync()).IsPublished = false; await Db.SaveChangesAsync();
        var accepted = preview.GetProperty("captionUrl").GetString();
        Assert.IsType<OkObjectResult>(await Save(video, accepted)); // Accept just captions, not generated transcript.
        var second = await releases.PublishAsync(_course.Id, _owner.Id);
        Assert.IsType<ForbidResult>(await Assets(_student.Id).DownloadCaptions(_video.Id, derivative.Id, default));
        Assert.IsType<RedirectResult>(await Assets(_student.Id).Download(_ownVtt.Id, default)); // Old release retained its own track.
        enrollment.ReleaseId = second.Id; await Db.SaveChangesAsync();
        Assert.IsType<RedirectResult>(await Assets(_student.Id).Download(_video.Id, default));
        Assert.IsType<RedirectResult>(await Assets(_student.Id).DownloadCaptions(_video.Id, derivative.Id, default));
        Assert.IsType<ForbidResult>(await Assets(_student.Id).Download(_ownVtt.Id, default));
        var released = await Db.ReleaseLessons.SingleAsync(l => l.CaptionUrl == accepted);
        Assert.Equal(("Educator's title", video, "My own transcript"), (released.Title, released.VideoUrl, released.TranscriptText));
        Assert.Equal(_video.Id, Assert.Single(JsonSerializer.Deserialize<Guid[]>(released.AssetReferencesJson) ?? []));
        Assert.Equal(1, _speech.Calls);
    }

    [Fact]
    public async Task OldReleasePinCannotDownloadNewCourseAttachmentsButKeepsItsPublishedResources()
    {
        var pdf = Asset("workbook.pdf", "application/pdf", [1]);
        var image = Asset("diagram.png", "image/png", [2]);
        var later = Asset("advanced.txt", "text/plain", [3]); later.OwnerAccountId = _student.Id; // An uploader may no longer manage a course.
        var decoy = Asset("unused.png", "image/png", [4]);
        var cover = Asset("cover.png", "image/png", [5]); cover.Purpose = "CourseCover";
        var instructor = new Learner { Name = "Assigned", Email = "assigned@example.test" };
        var member = new WorkspaceMembership { AccountId = instructor.Id, WorkspaceId = _ws.Id, Role = WorkspaceMembershipRole.Instructor };
        Db.AddRange(instructor, member, new AccountRoleGrant { AccountId = instructor.Id, Role = AccountRoleKind.Educator },
            new CourseInstructorAssignment { CourseId = _course.Id, MembershipId = member.Id });
        await Db.SaveChangesAsync();
        var owner = Assets(_owner.Id); var student = Assets(_student.Id);
        foreach (var a in new[] { pdf, image, decoy, cover }) Assert.IsType<NoContentResult>(await owner.AttachToCourse(a.Id, _course.Id, default));
        string Link(Asset a) => LocalVideoTranscriber.DownloadUrl(a.Id);
        string Resource(Asset a, string type) => StudioMaterials.ResourceLesson(new ProjectSource { Type = type, Title = a.OriginalFileName, Url = Link(a) }, _module.Id, 1, DateTime.UtcNow).ContentMarkdown;
        var misleading = $"[external](https://example.invalid{Link(decoy)})\n\n[query]({Link(decoy)}?x)\n\n<a href=\"{Link(decoy)}\">ignored</a>\n\n```md\n\n[code]({Link(decoy)})\n\n```";
        _lesson.ContentMarkdown = $"{Resource(pdf, "Pdf")}\n\n{Resource(image, "Image")}\n\n[Not yet attached]({Link(later)})\n\n{misleading}";
        await Db.SaveChangesAsync();
        var releases = new CourseReleaseService(Db, TimeProvider.System);
        var first = await releases.PublishAsync(_course.Id, _owner.Id);
        var oldLesson = await Db.ReleaseLessons.SingleAsync();
        Assert.Equal(new[] { pdf.Id, image.Id }.Order(), JsonSerializer.Deserialize<Guid[]>(oldLesson.AssetReferencesJson)!.Order());
        var pin = new CourseEnrollment { CourseId = _course.Id, LearnerId = _student.Id, Status = "Active", ReleaseId = first.Id };
        Db.Add(pin); await Db.SaveChangesAsync();
        Assert.IsType<RedirectResult>(await student.Download(pdf.Id, default));
        Assert.IsType<RedirectResult>(await student.Download(cover.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(decoy.Id, default));

        _course.IsPublished = false; await Db.SaveChangesAsync();
        foreach (var a in new[] { _video, later }) Assert.IsType<NoContentResult>(await owner.AttachToCourse(a.Id, _course.Id, default));
        (await Db.AssetReferences.SingleAsync(r => r.AssetId == later.Id)).CreatedAt = first.PublishedAt.AddSeconds(1);
        Assert.IsType<RedirectResult>(await Assets(instructor.Id).Download(later.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(later.Id, default));
        _lesson.VideoUrl = Link(_video); _lesson.ContentMarkdown = $"Read [the new lesson]({Link(later)}) before class.\n\n{misleading}";
        await Db.SaveChangesAsync(); await releases.PublishAsync(_course.Id, _owner.Id);
        Assert.IsType<ForbidResult>(await student.Download(_video.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(later.Id, default));
        Assert.IsType<RedirectResult>(await student.Download(image.Id, default));
        oldLesson.AssetReferencesJson = "[]"; await Db.SaveChangesAsync(); // A historical release with course-only material references.
        Assert.IsType<RedirectResult>(await student.Download(pdf.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(decoy.Id, default));

        pin.ReleaseId = null; await Db.SaveChangesAsync();
        Assert.IsType<RedirectResult>(await student.Download(later.Id, default));
        Assert.IsType<RedirectResult>(await student.Download(_video.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(pdf.Id, default));
        Assert.IsType<ForbidResult>(await student.Download(decoy.Id, default));
    }

    [Fact]
    public async Task RemoteUnscannedWrongWorkspaceAndUnrelatedLessonAreNotValidInputs()
    {
        Assert.IsType<OkObjectResult>(await Save("https://example.invalid/remote.mp4", ""));
        Assert.IsType<ConflictObjectResult>(await Generate());
        var video = LocalVideoTranscriber.DownloadUrl(_video.Id);
        Assert.IsType<OkObjectResult>(await Save(video, ""));
        _video.Status = AssetStatus.Quarantined; await Db.SaveChangesAsync();
        Assert.IsType<ConflictObjectResult>(await Generate());
        var foreign = new EducatorWorkspace { Name = "Other", Slug = "other" }; Db.Add(foreign);
        _video.Status = AssetStatus.Clean; _video.WorkspaceId = foreign.Id; await Db.SaveChangesAsync();
        Assert.IsType<NotFoundResult>(await Generate());
        Assert.IsType<NotFoundResult>(await Editor().GenerateVideoTranscription(_course.Id, Guid.NewGuid(), _video.Id, _whisper, default));
        Assert.Empty(await Db.AssetProcessingJobs.ToListAsync()); Assert.Empty(_storage.Reads);
    }

    [Fact]
    public async Task MissingConfigurationAndTimeoutLeaveCleanVideoAndOwnTranscriptIntact()
    {
        var real = new LocalVideoTranscriber(_storage, _whisper);
        Assert.Equal("whisper_not_configured", (await Assert.ThrowsAsync<VideoTranscriptionException>(() => real.TranscribeAsync(_video, default))).Code);
        Assert.Empty(_storage.Reads);
        Assert.IsType<OkObjectResult>(await Save(LocalVideoTranscriber.DownloadUrl(_video.Id), ""));
        Assert.Equal(503, Assert.IsType<ObjectResult>(await Editor().GenerateVideoTranscription(_course.Id, _lesson.Id, _video.Id, Options.Create(new LocalWhisperOptions()), default)).StatusCode);
        Assert.Empty(await Db.AssetProcessingJobs.ToListAsync());
        _speech.Stall = true; Assert.IsType<AcceptedResult>(await Generate());
        await RunWorker(LocalVideoTranscriber.JobKind);
        var job = await Db.AssetProcessingJobs.SingleAsync();
        Assert.Equal(("Failed", "video_timeout"), (job.State, job.ErrorCode));
        Assert.Equal(AssetStatus.Clean, (await Db.Assets.SingleAsync(a => a.Id == _video.Id)).Status);
        Assert.Equal("My own transcript", (await Db.Lessons.SingleAsync()).TranscriptText);
        Assert.IsType<AcceptedResult>(await Generate());
        Assert.Equal(0, (await Db.AssetProcessingJobs.SingleAsync()).AttemptCount);
    }

    [Fact]
    public async Task StalePreviewCannotOverwriteAnotherEditorsTranscript()
    {
        await Db.Lessons.Where(l => l.Id == _lesson.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.TranscriptText, "Revised elsewhere"));
        var error = await Assert.ThrowsAsync<CourseAccessException>(() => Editor().UpdateModule(_course.Id, _module.Id, new() { Lessons = [new() {
            Id = _lesson.Id, Title = _lesson.Title, Content = "Practice", Order = 1, TranscriptText = "Old preview",
            ExpectedMedia = new() { TranscriptText = "My own transcript" } }] }, default));
        Assert.Equal(409, error.StatusCode);
        Db.ChangeTracker.Clear();
        Assert.Equal("Revised elsewhere", (await Db.Lessons.SingleAsync()).TranscriptText);
    }

    [Fact]
    public void TimingsComeFromRecognizedSegmentsAndCueTextCannotInjectNewCues()
    {
        var draft = Speech.Draft();
        Assert.Equal("[00:01] A < B & C", draft.TranscriptText);
        Assert.Equal("WEBVTT\n\n00:00:01.230 --> 00:00:02.450\nA &lt; B &amp; C\n\n", draft.WebVtt);
        Assert.Throws<VideoTranscriptionException>(() => LocalVideoTranscriber.ParseSegments(Speech.Json, 1000));
        Assert.Throws<VideoTranscriptionException>(() => LocalVideoTranscriber.ParseSegments("{}"u8.ToArray(), 3000));
        Assert.False(AssetProcessingBackgroundService.HasMediaHeader("#EXTM3U"u8, "video/mp4"));
        Assert.False(AssetProcessingBackgroundService.HasMediaHeader("WEBVTTnotcaptions"u8, "text/vtt"));
    }

    private sealed class Speech : ILocalVideoTranscriber
    {
        public static readonly byte[] Json = """{"result":{"language":"en"},"transcription":[{"offsets":{"from":1230,"to":2450},"text":" A < B & C"}]}"""u8.ToArray();
        public int Calls; public bool Stall;
        public static VideoCaptionDraft Draft() => LocalVideoTranscriber.ParseSegments(Json, 3000);
        public async Task<VideoCaptionDraft> TranscribeAsync(Asset asset, CancellationToken ct)
        { Calls++; if (Stall) await Task.Delay(Timeout.InfiniteTimeSpan, ct); return Draft(); }
    }
    private sealed class Scanner : IMalwareScanner
    {
        public async Task<MalwareScanResult> ScanAsync(Stream content, CancellationToken ct) => new(true, Convert.ToHexString(await SHA256.HashDataAsync(content, ct)), null);
    }
    private sealed class Storage : IObjectStorageService
    {
        public Dictionary<string, (byte[] Bytes, string Type)> Files { get; } = [];
        public List<string> Reads { get; } = [];
        public bool ReplacePresignedSourceAfterCopy;
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct) { Reads.Add(key); return Task.FromResult<Stream>(new MemoryStream(Files[key].Bytes)); }
        public Task<StoredObjectMetadata?> GetMetadataAsync(string key, CancellationToken ct) => Task.FromResult<StoredObjectMetadata?>(Files.TryGetValue(key, out var v) ? new(v.Bytes.Length, v.Type, "etag") : null);
        public Task PromoteAsync(string from, string to, CancellationToken ct)
        {
            Files[to] = Files[from]; Files.Remove(from);
            if (ReplacePresignedSourceAfterCopy && to.StartsWith("quarantine/scan/")) Files[from] = ("replacement bytes"u8.ToArray(), "video/mp4");
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string key, CancellationToken ct) { Files.Remove(key); return Task.CompletedTask; }
        public async Task PutAsync(string key, Stream stream, string type, CancellationToken ct)
        { using var copy = new MemoryStream(); await stream.CopyToAsync(copy, ct); Files[key] = (copy.ToArray(), type); }
        public Task<string> CreateReadUrlAsync(string key, string? filename, TimeSpan ttl, CancellationToken ct) => Task.FromResult("/signed/" + key);
        public Task<SignedUploadUrl> CreateUploadUrlAsync(string key, string type, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> BeginMultipartUploadAsync(string key, string type, CancellationToken ct) => throw new NotSupportedException();
        public Task<SignedUploadUrl> CreatePartUploadUrlAsync(string key, string id, int number, TimeSpan ttl, CancellationToken ct) => throw new NotSupportedException();
        public Task CompleteMultipartUploadAsync(string key, string id, IReadOnlyList<UploadedPart> parts, CancellationToken ct) => throw new NotSupportedException();
        public Task AbortMultipartUploadAsync(string key, string id, CancellationToken ct) => throw new NotSupportedException();
    }
}
