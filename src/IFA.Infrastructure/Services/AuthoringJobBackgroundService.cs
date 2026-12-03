using System.Text.Json;
using IFA.Application.Common.Exceptions;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Data;
using IFA.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IFA.Infrastructure.Services
{
    public sealed class AuthoringJobBackgroundService : BackgroundService
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly WorkerIdentity _identity;
        private readonly WorkerOptions _options;
        private readonly FeatureOptions _features;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<AuthoringJobBackgroundService> _logger;

        public AuthoringJobBackgroundService(
            IServiceScopeFactory scopeFactory,
            WorkerIdentity identity,
            IOptions<WorkerOptions> options,
            IOptions<FeatureOptions> features,
            TimeProvider timeProvider,
            ILogger<AuthoringJobBackgroundService> logger)
        {
            _scopeFactory = scopeFactory;
            _identity = identity;
            _options = options.Value;
            _features = features.Value;
            _timeProvider = timeProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Authoring.Enabled || !_features.UnifiedAuthoring)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var leases = await ClaimAsync(stoppingToken);
                    if (leases.Count > 0)
                    {
                        await Task.WhenAll(leases.Select(lease => ProcessAsync(lease, stoppingToken)));
                        continue;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Authoring job polling failed.");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_options.Authoring.PollSeconds), _timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        internal async Task<List<AuthoringLease>> ClaimAsync(CancellationToken cancellationToken)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var token = Guid.NewGuid();
            // An interrupted last attempt otherwise remains Running forever and cannot be retried from Studio.
            var expiredAt = UtcNow();
            var exhausted = await db.AuthoringJobs.AsNoTracking().Where(job => (job.Kind == "AnalyzeSources" || job.Kind == StudioMaterials.OutlineJob) && job.State == AuthoringJobState.Running
                    && job.LeaseExpiresAt < expiredAt && job.LeaseToken.HasValue && job.AttemptCount >= job.MaxAttempts)
                .Select(job => new { job.Id, Token = job.LeaseToken!.Value }).Take(_options.Authoring.MaxInFlight).ToListAsync(cancellationToken);
            foreach (var item in exhausted)
                await FailAsync(new(item.Id, item.Token), new TimeoutException(), cancellationToken, expiredAt);
            if (db.Database.IsNpgsql())
            {
                var jobs = await db.AuthoringJobs.FromSqlInterpolated($"""
                    WITH candidates AS (
                        SELECT "Id"
                        FROM "AuthoringJobs"
                        WHERE ((
                            "State" = 'Queued' AND "AvailableAt" <= CURRENT_TIMESTAMP
                        ) OR (
                            "State" = 'Running' AND "LeaseExpiresAt" < CURRENT_TIMESTAMP
                        ))
                        AND "AttemptCount" < "MaxAttempts"
                        ORDER BY "AvailableAt", "CreatedAt", "Id"
                        FOR UPDATE SKIP LOCKED
                        LIMIT {_options.Authoring.MaxInFlight}
                    )
                    UPDATE "AuthoringJobs" AS job
                    SET "State" = 'Running',
                        "AttemptCount" = job."AttemptCount" + 1,
                        "LeaseOwner" = {_identity.Value},
                        "LeaseToken" = {token},
                        "LeaseExpiresAt" = CURRENT_TIMESTAMP + ({_options.Authoring.LeaseSeconds} * INTERVAL '1 second'),
                        "UpdatedAt" = CURRENT_TIMESTAMP,
                        "ErrorCode" = NULL,
                        "ErrorDetail" = NULL
                    FROM candidates
                    WHERE job."Id" = candidates."Id"
                    RETURNING job.*
                    """)
                    .AsNoTracking()
                    .ToListAsync(cancellationToken);
                return jobs.Select(job => new AuthoringLease(job.Id, token)).ToList();
            }

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = UtcNow();
            var fallback = await db.AuthoringJobs
                .Where(job => (job.State == AuthoringJobState.Queued && job.AvailableAt <= now)
                    || (job.State == AuthoringJobState.Running && job.LeaseExpiresAt < now))
                .Where(job => job.AttemptCount < job.MaxAttempts)
                .OrderBy(job => job.AvailableAt)
                .Take(_options.Authoring.MaxInFlight)
                .ToListAsync(cancellationToken);
            foreach (var job in fallback)
            {
                job.State = AuthoringJobState.Running;
                job.AttemptCount++;
                job.LeaseOwner = _identity.Value;
                job.LeaseToken = token;
                job.LeaseExpiresAt = now.AddSeconds(_options.Authoring.LeaseSeconds);
                job.UpdatedAt = now;
                job.ErrorCode = null;
                job.ErrorDetail = null;
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return fallback.Select(job => new AuthoringLease(job.Id, token)).ToList();
        }

        internal async Task ProcessAsync(AuthoringLease lease, CancellationToken stoppingToken)
        {
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var heartbeat = HeartbeatAsync(lease, execution);
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var job = await db.AuthoringJobs.SingleOrDefaultAsync(candidate =>
                    candidate.Id == lease.JobId
                    && candidate.State == AuthoringJobState.Running
                    && candidate.LeaseToken == lease.Token,
                    execution.Token) ?? throw new InvalidOperationException("The authoring lease is no longer owned by this worker.");

                switch (job.Kind)
                {
                    case "GenerateCourseDraft":
                        await GenerateCourseDraftAsync(scope.ServiceProvider, db, job, lease, execution.Token);
                        break;
                    case "AnalyzeSources":
                    case StudioMaterials.OutlineJob:
                        await AnalyzeSourcesAsync(scope.ServiceProvider, db, job, lease, execution.Token);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported authoring job kind '{job.Kind}'.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await ReleaseAsync(lease, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Authoring job {JobId} failed.", lease.JobId);
                await FailAsync(lease, ex, CancellationToken.None);
            }
            finally
            {
                execution.Cancel();
                try { await heartbeat; } catch (OperationCanceledException) { }
            }
        }

        private async Task GenerateCourseDraftAsync(
            IServiceProvider services,
            ApplicationDbContext db,
            AuthoringJob job,
            AuthoringLease lease,
            CancellationToken cancellationToken)
        {
            var project = await db.AuthoringProjects.SingleAsync(candidate => candidate.Id == job.AuthoringProjectId, cancellationToken);
            var request = await db.CourseGenerationRequests.SingleAsync(candidate => candidate.AuthoringProjectId == project.Id, cancellationToken);
            var course = await db.Courses.Include(candidate => candidate.Modules)
                .SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            var objectives = JsonSerializer.Deserialize<List<string>>(request.LearningObjectivesJson, JsonOptions) ?? [];
            var generation = services.GetRequiredService<ICourseGenerationService>();
            var proposal = await generation.GenerateCoursePipelineProposalAsync(new CourseGenerationPrompt
            {
                Goal = request.Prompt,
                Subject = course.Title,
                CurrentLevel = course.Level,
                WeeklyStudyHours = 5,
                Category = request.Category,
                TargetAudience = request.TargetAudience,
                LearningObjectives = objectives
            }, researchPackage: null, cancellationToken, ParseMaterials(course.ExternalMaterials));

            await db.Entry(job).ReloadAsync(cancellationToken);
            if (job.LeaseToken != lease.Token || job.State != AuthoringJobState.Running)
            {
                throw new InvalidOperationException("The authoring lease expired before the draft could be saved.");
            }
            if (course.Modules.Count > 0)
            {
                throw new InvalidOperationException("The course outline changed while generation was running.");
            }

            course.Title = proposal.CourseTitle.Trim();
            course.Description = proposal.TargetGoal.Trim();
            course.Category = request.Category;
            course.TargetAudience = request.TargetAudience;
            course.LearningObjectives = objectives;
            course.UpdatedByAccountId = job.ActorAccountId;
            course.UpdatedAt = UtcNow();
            foreach (var moduleProposal in proposal.Modules.OrderBy(module => module.ModuleNumber))
            {
                course.Modules.Add(new Module
                {
                    CourseId = course.Id,
                    ModuleNumber = moduleProposal.ModuleNumber,
                    Title = moduleProposal.Title.Trim(),
                    Summary = moduleProposal.Summary.Trim(),
                    EstimatedHours = moduleProposal.EstimatedHours,
                    GenerationStatus = ModuleGenerationStatus.Blueprint
                });
            }
            await MarkSucceededAsync(db, project, job, AuthoringProjectState.AwaitingApproval, cancellationToken);
        }

        private async Task AnalyzeSourcesAsync(
            IServiceProvider services,
            ApplicationDbContext db,
            AuthoringJob job,
            AuthoringLease lease,
            CancellationToken cancellationToken)
        {
            var project = await db.AuthoringProjects.SingleAsync(candidate => candidate.Id == job.AuthoringProjectId, cancellationToken);
            var legacyProjectId = project.LegacyEducatorProjectId ?? project.Id;
            var legacy = await db.EducatorProjects
                .Include(candidate => candidate.Sources)
                .SingleAsync(candidate => candidate.Id == legacyProjectId, cancellationToken);
            var course = await db.Courses
                .SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            var building = job.Kind == StudioMaterials.OutlineJob;
            if (!job.ActorAccountId.HasValue || !await services.GetRequiredService<IPlatformAuthorizationService>().CanManageCourseAsync(job.ActorAccountId.Value, course.Id, cancellationToken))
                throw new InvalidOperationException("An active course manager must retry this material job.");
            if (project.Mode != AuthoringMode.Materials || course.IsPublished || course.IsArchived || course.WorkspaceId != project.WorkspaceId
                || legacy.CourseId != course.Id || legacy.WorkspaceId != project.WorkspaceId
                || project.State != (building ? AuthoringProjectState.BuildingOutline : AuthoringProjectState.Analyzing)
                || await db.Modules.AnyAsync(module => module.CourseId == course.Id, cancellationToken))
                throw new InvalidOperationException("Only an unpublished material draft without an outline can be analyzed.");
            if (building && (!job.ParentJobId.HasValue || !await db.AuthoringJobs.AnyAsync(parent => parent.Id == job.ParentJobId && parent.AuthoringProjectId == project.Id
                    && parent.Kind == "AnalyzeSources" && parent.State == AuthoringJobState.Succeeded, cancellationToken)))
                throw new InvalidOperationException("A reviewed analysis is required before building an outline.");
            var hasFindings = await db.SourceConflicts.AnyAsync(c => c.ProjectId == legacy.Id && c.ResolvedAt == null, cancellationToken);
            if (building && hasFindings) throw new InvalidOperationException("Every source finding must be reviewed before building the outline.");

            var selected = await db.AuthoringSources.Where(source => source.AuthoringProjectId == project.Id)
                .OrderBy(source => source.CreatedAt).ThenBy(source => source.Id).ToListAsync(cancellationToken);
            if (selected.Count is 0 or > 20) throw new InvalidOperationException("Select 1 to 20 material sources before analysis.");
            var assetIds = selected.Where(source => source.AssetId.HasValue).Select(source => source.AssetId!.Value).ToArray();
            var assets = await db.Assets.Where(asset => assetIds.Contains(asset.Id) && asset.WorkspaceId == project.WorkspaceId
                    && asset.Purpose == "CourseMaterial" && asset.Status == AssetStatus.Clean && asset.CleanStorageKey != null && asset.CleanStorageKey != "")
                .ToDictionaryAsync(asset => asset.Id, cancellationToken);
            var derivatives = await db.AssetDerivatives.Where(item => assetIds.Contains(item.AssetId) && item.Kind == "ExtractedText")
                .ToDictionaryAsync(item => item.AssetId, cancellationToken);
            var now = UtcNow();
            var extracting = await db.AssetProcessingJobs.Where(item => assetIds.Contains(item.AssetId) && item.Kind == "Extract"
                    && (item.State == "Queued" && item.AttemptCount < item.MaxAttempts
                        || item.State == "Running" && (item.AttemptCount < item.MaxAttempts || item.LeaseExpiresAt > now)))
                .Select(item => item.AssetId).ToListAsync(cancellationToken);
            var courseAssets = await db.AssetReferences.Where(item => item.EntityType == nameof(Course) && item.EntityId == course.Id)
                .Select(item => item.AssetId).ToListAsync(cancellationToken);
            var materials = new List<StudioMaterials.Source>();
            string? error = null;
            var waiting = false;
            foreach (var source in selected)
            {
                var material = legacy.Sources.SingleOrDefault(item => item.Id == source.LegacyProjectSourceId);
                if (material is { Included: false } && material.Status != "ReferenceOnly") continue;
                if (building || hasFindings)
                {
                    // Use exactly the snapshot the educator reviewed, even if a newer derivative is available.
                    if (material == null || !(material.Included && material.Status == "Extracted" && !string.IsNullOrWhiteSpace(material.ExtractedContent)
                          || !material.Included && material.Status == "ReferenceOnly") || source.Kind == AuthoringSourceKind.Asset
                          && (!_features.AssetUploads || !source.AssetId.HasValue || !assets.ContainsKey(source.AssetId.Value)))
                        throw new InvalidOperationException("A reviewed source is no longer available in this workspace. No outline was created.");
                    materials.Add(new(source, material));
                    continue;
                }
                if (source.Kind == AuthoringSourceKind.Asset)
                {
                    if (!_features.AssetUploads || source.AssetId is not Guid assetId || !assets.TryGetValue(assetId, out var asset))
                    {
                        source.Status = "Failed";
                        source.ErrorCode = "asset_unavailable";
                        source.UpdatedAt = now;
                        error ??= "A selected course material is no longer a clean upload in this workspace.";
                        continue;
                    }
                    var derivative = derivatives.GetValueOrDefault(assetId);
                    var document = AssetContentExtractor.IsTextDocument(asset.ContentType);
                    if (derivative == null && extracting.Contains(assetId) && (document || asset.ContentType.StartsWith("image/", StringComparison.Ordinal)))
                    {
                        waiting = true;
                        continue;
                    }
                    if (material == null)
                    {
                        material = new ProjectSource { Id = source.Id, ProjectId = legacy.Id, CreatedAt = source.CreatedAt };
                        db.ProjectSources.Add(material);
                        source.LegacyProjectSourceId = material.Id;
                    }
                    material.Url = $"/api/assets/{assetId}/download";
                    material.Type = AssetProcessingBackgroundService.LegacySourceType(asset.ContentType);
                    material.Title = asset.OriginalFileName;
                    if (derivative != null && (document || material.Type == "Image"))
                    {
                        if (material.Status != "Extracted" || string.IsNullOrWhiteSpace(material.ExtractedContent) || source.ExtractedTextReference != derivative.StorageKey)
                        {
                            var storage = services.GetRequiredService<IObjectStorageService>();
                            await using var stream = await storage.OpenReadAsync(derivative.StorageKey, cancellationToken);
                            using var reader = new StreamReader(stream);
                            var buffer = new char[12_000];
                            var count = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken);
                            material.ExtractedContent = new string(buffer, 0, count).Trim();
                        }
                        source.ExtractedTextReference = derivative.StorageKey;
                        material.Status = string.IsNullOrWhiteSpace(material.ExtractedContent) ? "Failed" : "Extracted";
                    }
                    else material.Status = document ? "Failed" : "ReferenceOnly";
                    material.FailureReason = material.Status == "Failed" ? "No text derivative is available for this document. Check extraction and retry." : null;
                    // Older Studio attachments only referenced the project; enrolled readers use course references.
                    if (!courseAssets.Contains(assetId))
                    {
                        db.AssetReferences.Add(new AssetReference { EntityId = course.Id, EntityType = nameof(Course), AssetId = assetId,
                            Purpose = $"Material:{assetId}", CreatedByAccountId = job.ActorAccountId ?? legacy.EducatorLearnerId, CreatedAt = now });
                        courseAssets.Add(assetId);
                    }
                }
                else if (source.Kind == AuthoringSourceKind.Url && material != null)
                {
                    try
                    {
                        var uri = SourceIngestionService.ValidateSourceUri(material.Url);
                        if (material.Status != "ReferenceOnly") material.Type = StudioMaterials.UrlType(uri);
                        if (StudioMaterials.IsReferenceUrl(uri)) material.Status = "ReferenceOnly";
                        else if (material.Status != "ReferenceOnly" && (material.Status != "Extracted" || string.IsNullOrWhiteSpace(material.ExtractedContent)))
                        {
                            await services.GetRequiredService<ISourceIngestionService>().IngestAsync(material, cancellationToken, allowMediaReference: true);
                            if (material.Status == "Failed" && SourceIngestionService.ExtractYouTubeId(uri) != null) material.Status = "ReferenceOnly";
                        }
                    }
                    catch (InvalidOperationException ex)
                    {
                        material.Status = "Failed";
                        material.FailureReason = ex.Message;
                        material.ExtractedContent = null;
                    }
                }
                else throw new InvalidOperationException("A selected source is missing its material record.");

                material.Included = material.Status != "ReferenceOnly";
                if (!material.Included) { material.ExtractedContent = null; material.FailureReason = null; }
                source.Status = material.Status;
                source.ErrorCode = source.Status == "Failed" ? "source_extraction_failed" : null;
                source.UpdatedAt = now;
                if (source.Status == "Failed") error ??= $"{material.Title}: {material.FailureReason}";
                materials.Add(new(source, material));
            }
            await db.Entry(job).ReloadAsync(cancellationToken);
            if (job.LeaseToken != lease.Token || job.State != AuthoringJobState.Running) return;
            if (waiting && error == null)
            {
                job.State = AuthoringJobState.Queued;
                job.AttemptCount = Math.Max(0, job.AttemptCount - 1);
                job.AvailableAt = UtcNow().AddSeconds(10);
                job.UpdatedAt = UtcNow();
                ClearLease(job);
            }
            await db.SaveChangesAsync(cancellationToken);
            if (error != null) throw new InvalidOperationException(error);
            if (waiting) return;
            if (materials.Count == 0) throw new InvalidOperationException("The draft has no included material.");

            var evidence = new EducatorProject { Id = legacy.Id, Title = course.Title, Description = course.Description,
                Sources = materials.Where(item => item.Material.Included).Select(item => item.Material).ToList() };
            var review = !building && (evidence.Sources.Count > 0 || hasFindings);
            // An interrupted older worker may already have persisted real findings. Never clear them on retry.
            var findings = review && !hasFindings ? await services.GetRequiredService<ISourceAnalysisService>().InspectAsync(evidence, cancellationToken) : [];
            var blueprint = building && evidence.Sources.Count > 0 ? await services.GetRequiredService<IBlueprintService>().ProposeAsync(evidence, cancellationToken) : null;

            // Lock the still-owned job only for the checkpoint write, never during a provider call.
            await using var checkpoint = await db.Database.BeginTransactionAsync(cancellationToken);
            if (await db.AuthoringJobs.Where(item => item.Id == job.Id && item.State == AuthoringJobState.Running && item.LeaseToken == lease.Token)
                    .ExecuteUpdateAsync(update => update.SetProperty(item => item.UpdatedAt, UtcNow()), cancellationToken) != 1) return;
            if (await db.Modules.AnyAsync(module => module.CourseId == course.Id, cancellationToken))
                throw new InvalidOperationException("The course outline changed while source analysis was running.");
            if (review)
            {
                db.SourceConflicts.AddRange(findings);
                await MarkSucceededAsync(db, project, job, AuthoringProjectState.AwaitingSourceReview, cancellationToken);
                await checkpoint.CommitAsync(cancellationToken);
                return;
            }
            if (blueprint != null) await BlueprintService.StageAsync(db, legacy.Id, blueprint, cancellationToken);
            var constraints = await db.CourseGenerationRequests.Where(request => request.AuthoringProjectId == project.Id)
                .Select(request => request.ConstraintsJson).SingleOrDefaultAsync(cancellationToken) ?? "{}";
            var plans = new List<StudioMaterials.ModulePlan>();
            foreach (var outline in StudioMaterials.BuildOutline(constraints, materials, blueprint))
            {
                var referenceOnly = outline.Sources.All(item => !item.Material.Included);
                var module = new Module { CourseId = course.Id, ModuleNumber = plans.Count + 1, Title = outline.Title, Summary = outline.Summary,
                    EstimatedHours = outline.Hours, GenerationStatus = referenceOnly ? ModuleGenerationStatus.Ready : ModuleGenerationStatus.Blueprint,
                    GeneratedAt = referenceOnly ? UtcNow() : null };
                if (referenceOnly)
                    foreach (var item in outline.Sources) module.Lessons.Add(StudioMaterials.ResourceLesson(item.Material, module.Id, module.Lessons.Count + 1, UtcNow()));
                db.Modules.Add(module);
                plans.Add(new(module.Id, outline.Sources.Select(item => item.Material.Id).ToArray(), outline.Topics));
            }
            if (string.IsNullOrWhiteSpace(course.Title) && blueprint != null) course.Title = blueprint.Title;
            if (string.IsNullOrWhiteSpace(course.Description) && blueprint != null) course.Description = blueprint.Description;
            course.UpdatedAt = UtcNow();
            job.ResultJson = JsonSerializer.Serialize(new StudioMaterials.AnalysisResult(project.Id, course.Id, plans), JsonOptions);
            await MarkSucceededAsync(db, project, job, blueprint == null ? AuthoringProjectState.Reviewing : AuthoringProjectState.AwaitingApproval, cancellationToken);
            await checkpoint.CommitAsync(cancellationToken);
        }

        private async Task MarkSucceededAsync(
            ApplicationDbContext db,
            AuthoringProject project,
            AuthoringJob job,
            AuthoringProjectState state,
            CancellationToken cancellationToken)
        {
            var now = UtcNow();
            job.State = AuthoringJobState.Succeeded;
            job.ProgressPercent = 100;
            if (job.Kind is not ("AnalyzeSources" or StudioMaterials.OutlineJob)) job.ResultJson = JsonSerializer.Serialize(new { projectId = project.Id, courseId = project.CourseId }, JsonOptions);
            job.CompletedAt = now;
            job.UpdatedAt = now;
            ClearLease(job);
            project.State = state;
            project.FailureCode = null;
            project.FailureDetail = null;
            project.UpdatedAt = now;
            project.Version++;
            if (project.LegacyEducatorProjectId.HasValue)
            {
                var legacy = await db.EducatorProjects.SingleAsync(
                    candidate => candidate.Id == project.LegacyEducatorProjectId.Value,
                    cancellationToken);
                legacy.Status = state switch { AuthoringProjectState.AwaitingApproval => "BlueprintReady", AuthoringProjectState.AwaitingSourceReview => "AwaitingResolution", _ => "ReadyForReview" };
                legacy.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        private async Task HeartbeatAsync(AuthoringLease lease, CancellationTokenSource execution)
        {
            while (!execution.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_options.Authoring.HeartbeatSeconds), _timeProvider, execution.Token);
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE "AuthoringJobs"
                        SET "LeaseExpiresAt" = CURRENT_TIMESTAMP + ({_options.Authoring.LeaseSeconds} * INTERVAL '1 second'),
                            "UpdatedAt" = CURRENT_TIMESTAMP
                        WHERE "Id" = {lease.JobId}
                          AND "State" = 'Running'
                          AND "LeaseToken" = {lease.Token}
                        """, execution.Token);
                    if (updated == 0) execution.Cancel();
                }
                catch (OperationCanceledException) when (execution.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Authoring heartbeat failed for {JobId}.", lease.JobId);
                    execution.Cancel();
                }
            }
        }

        private async Task FailAsync(AuthoringLease lease, Exception exception, CancellationToken cancellationToken, DateTime? expiredAt = null)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var job = await db.AuthoringJobs.SingleOrDefaultAsync(candidate =>
                candidate.Id == lease.JobId
                && candidate.State == AuthoringJobState.Running
                && candidate.LeaseToken == lease.Token && (!expiredAt.HasValue || candidate.LeaseExpiresAt < expiredAt),
                cancellationToken);
            if (job == null) return;
            var permanent = exception is InvalidOperationException && exception is not AiUnavailableException;
            var terminal = permanent || job.AttemptCount >= job.MaxAttempts;
            var now = UtcNow();
            job.State = terminal ? AuthoringJobState.Failed : AuthoringJobState.Queued;
            job.AvailableAt = terminal ? now : now.AddSeconds(Math.Min(300, Math.Pow(2, job.AttemptCount) * 5));
            job.ErrorCode = permanent ? "authoring_invalid_state" : terminal ? "authoring_attempts_exhausted" : "authoring_transient_failure";
            job.ErrorDetail = permanent ? Truncate(exception.Message, 1000) : "The provider operation failed and may be retried.";
            job.CompletedAt = terminal ? now : null;
            job.UpdatedAt = now;
            ClearLease(job);
            var project = await db.AuthoringProjects.SingleAsync(candidate => candidate.Id == job.AuthoringProjectId, cancellationToken);
            if (terminal && (job.Kind switch { "AnalyzeSources" => project.State == AuthoringProjectState.Analyzing,
                    StudioMaterials.OutlineJob => project.State == AuthoringProjectState.BuildingOutline, _ => true }))
            {
                project.State = AuthoringProjectState.Failed;
                project.FailureCode = job.ErrorCode;
                project.FailureDetail = job.ErrorDetail;
                project.UpdatedAt = now;
                project.Version++;
                if (job.Kind is ("AnalyzeSources" or StudioMaterials.OutlineJob) && project.LegacyEducatorProjectId is Guid legacyId)
                {
                    var legacy = await db.EducatorProjects.SingleOrDefaultAsync(item => item.Id == legacyId, cancellationToken);
                    if (legacy != null) { legacy.Status = "GenerationFailed"; legacy.UpdatedAt = now; }
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        private async Task ReleaseAsync(AuthoringLease lease, CancellationToken cancellationToken)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var job = await db.AuthoringJobs.SingleOrDefaultAsync(candidate =>
                candidate.Id == lease.JobId && candidate.LeaseToken == lease.Token,
                cancellationToken);
            if (job == null) return;
            job.State = AuthoringJobState.Queued;
            job.AttemptCount = Math.Max(0, job.AttemptCount - 1);
            job.AvailableAt = UtcNow();
            job.UpdatedAt = UtcNow();
            ClearLease(job);
            await db.SaveChangesAsync(cancellationToken);
        }

        private static void ClearLease(AuthoringJob job)
        {
            job.LeaseOwner = null;
            job.LeaseToken = null;
            job.LeaseExpiresAt = null;
        }

        private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

        private static IReadOnlyList<string> ParseMaterials(string? value) =>
            string.IsNullOrWhiteSpace(value)
                ? []
                : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

        internal sealed record AuthoringLease(Guid JobId, Guid Token);
    }
}
