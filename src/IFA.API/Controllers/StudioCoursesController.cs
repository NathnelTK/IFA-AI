using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using IFA.Application.Common.Interfaces;
using IFA.Application.Common.Models;
using IFA.Application.Common.Services;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IFA.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/studio/courses")]
    public sealed partial class StudioCoursesController : BaseApiController
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private readonly IApplicationDbContext _db;
        private readonly IPlatformAuthorizationService _authorization;
        private readonly IAuthoringWorkspaceService _workspaces;
        private readonly FeatureOptions _features;
        private readonly TimeProvider _timeProvider;
        private readonly ICourseReleaseService _releases;
        private readonly ILlmGateway _llmGateway;

        public StudioCoursesController(
            IApplicationDbContext db,
            IPlatformAuthorizationService authorization,
            IAuthoringWorkspaceService workspaces,
            IOptions<FeatureOptions> features,
            TimeProvider timeProvider,
            ICourseReleaseService releases,
            ILlmGateway llmGateway)
        {
            _db = db;
            _authorization = authorization;
            _workspaces = workspaces;
            _features = features.Value;
            _timeProvider = timeProvider;
            _releases = releases;
            _llmGateway = llmGateway;
        }

        public sealed class CreateDraftRequest
        {
            [Required, StringLength(16)]
            public string Mode { get; set; } = "Manual";
            public Guid? WorkspaceId { get; set; }
            public Guid? ClientRequestId { get; set; }
            [StringLength(200)]
            public string Title { get; set; } = string.Empty;
            [StringLength(5000)]
            public string Description { get; set; } = string.Empty;
            [StringLength(8000)]
            public string Prompt { get; set; } = string.Empty;
            [StringLength(100)]
            public string Category { get; set; } = "General";
            [StringLength(300)]
            public string TargetAudience { get; set; } = "All Learners";
            [StringLength(32)] public string Level { get; set; } = "Beginner";
            [StringLength(16)] public string Visibility { get; set; } = "Private";
            [StringLength(2000)] public string? CoverImageUrl { get; set; }
            public Guid? CoverAssetId { get; set; }
            public bool IsPaid { get; set; }
            [Range(0, 100000000)] public decimal PriceAmount { get; set; }
            [StringLength(8)] public string Currency { get; set; } = "ETB";
            [StringLength(32)] public string DesignPreset { get; set; } = "WitforgeClassic";
            [MaxLength(30)]
            public List<string> LearningObjectives { get; set; } = [];
            [StringLength(100)]
            public string? TemplateId { get; set; }
            [MaxLength(20)]
            public List<string> SourceUrls { get; set; } = [];
            [MaxLength(30)]
            public List<MaterialModuleRequest> MaterialModules { get; set; } = [];
        }

        public sealed class MaterialModuleRequest
        {
            [Required, StringLength(64)]
            public string ModuleKey { get; set; } = string.Empty;
            [Required, StringLength(200)]
            public string Title { get; set; } = string.Empty;
            [MaxLength(20)]
            public List<string> SourceUrls { get; set; } = [];
            [MaxLength(20)]
            public List<Guid> AssetIds { get; set; } = [];
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] Guid? workspaceId, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (workspaceId.HasValue && !await _authorization.CanManageWorkspaceAsync(accountId, workspaceId.Value, cancellationToken)
                && !(await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.Educator, cancellationToken)
                    && await (from member in _db.WorkspaceMemberships
                              join workspace in _db.EducatorWorkspaces on member.WorkspaceId equals workspace.Id
                              where workspace.Id == workspaceId.Value && workspace.Type == EducatorWorkspaceType.Organization && workspace.Status == EducatorWorkspaceStatus.Verified
                                  && member.AccountId == accountId && member.Role == WorkspaceMembershipRole.Instructor && member.State == WorkspaceMembershipState.Active
                              select member.Id).AnyAsync(cancellationToken)))
            {
                return Forbid();
            }
            // Instructors see only assigned courses, even when filtering by their active workspace.
            var courseIds = await _authorization.GetManageableCourseIdsAsync(accountId, cancellationToken);
            var projects = await _db.AuthoringProjects
                .Where(project => courseIds.Contains(project.CourseId)
                    && (!workspaceId.HasValue || project.WorkspaceId == workspaceId.Value))
                .Join(_db.Courses,
                    project => project.CourseId,
                    course => course.Id,
                    (project, course) => new
                    {
                        project.Id,
                        project.WorkspaceId,
                        project.CourseId,
                        Mode = project.Mode.ToString(),
                        State = project.State.ToString(),
                        project.UpdatedAt,
                        project.Version,
                        course.Title,
                        course.Description,
                        course.Slug,
                        course.CoverImageUrl,
                        course.IsPublished,
                        course.IsArchived
                    })
                .OrderByDescending(item => item.UpdatedAt)
                .ToListAsync(cancellationToken);
            return Ok(projects);
        }

        [HttpGet("{id:guid}")]
        public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var course = await _db.Courses
                .Include(candidate => candidate.Modules.OrderBy(module => module.ModuleNumber))
                .ThenInclude(module => module.Lessons.OrderBy(lesson => lesson.LessonNumber))
                .Include(candidate => candidate.Assignments)
                .SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            var jobs = await _db.AuthoringJobs
                .Where(job => job.AuthoringProjectId == project.Id)
                .OrderByDescending(job => job.CreatedAt)
                .ToListAsync(cancellationToken);
            return Ok(new { project, course, jobs });
        }

        [HttpGet("{id:guid}/status")]
        public async Task<IActionResult> Status(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var project = await _db.AuthoringProjects.AsNoTracking().Join(_db.Courses,
                    draft => draft.CourseId, course => course.Id,
                    (draft, course) => new { draft.Id, draft.CourseId, draft.LegacyEducatorProjectId, course.Title, course.IsPublished, draft.Mode, draft.State, draft.FailureDetail, draft.Version })
                .SingleOrDefaultAsync(item => item.Id == id || item.CourseId == id, cancellationToken);
            if (project == null) return NotFound();
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var material = project.Mode == AuthoringMode.Materials;
            var legacyId = project.LegacyEducatorProjectId ?? project.Id;
            object? sourceReview = null, outline = null;
            if (material && !project.IsPublished && (project.State == AuthoringProjectState.AwaitingSourceReview ||
                (project.State is AuthoringProjectState.AwaitingApproval or AuthoringProjectState.Reviewing or AuthoringProjectState.Failed or AuthoringProjectState.Published
                    && await _db.SourceConflicts.AnyAsync(c => c.ProjectId == legacyId && c.ResolvedAt == null, cancellationToken)
                    && await _db.AuthoringJobs.AnyAsync(j => j.AuthoringProjectId == project.Id && j.Kind == "AnalyzeSources" && j.State == AuthoringJobState.Succeeded, cancellationToken))))
                sourceReview = await MaterialReviewAsync(project.Id, legacyId, await _db.Modules.AnyAsync(m => m.CourseId == project.CourseId, cancellationToken), cancellationToken);
            if (sourceReview == null && project.State == AuthoringProjectState.AwaitingApproval)
            {
                var plan = material ? (await StudioMaterials.SavedPlanAsync(_db, project.Id, cancellationToken)).ToDictionary(item => item.ModuleId) : [];
                var modules = await _db.Modules.Where(m => m.CourseId == project.CourseId).OrderBy(m => m.ModuleNumber)
                    .Select(m => new { m.Id, m.ModuleNumber, m.Title, m.Summary, lessons = m.Lessons.OrderBy(l => l.LessonNumber).Select(l => l.Title).ToList() }).ToListAsync(cancellationToken);
                outline = modules.Select(m => new { m.Id, m.ModuleNumber, m.Title, m.Summary,
                    topics = plan.GetValueOrDefault(m.Id)?.Topics ?? [], resources = m.lessons, sourceCount = plan.GetValueOrDefault(m.Id)?.SourceIds.Length });
            }
            return Ok(new { project.Id, project.CourseId, project.Title, project.IsPublished, mode = project.Mode.ToString(), state = project.State.ToString(), project.FailureDetail, project.Version, sourceReview, outline });
        }

        [HttpPost]
        [EnableRateLimiting("generation")]
        public Task<IActionResult> Create(
            [FromBody] CreateDraftRequest request,
            CancellationToken cancellationToken) => CreateAsync(request, false, cancellationToken);

        private async Task<IActionResult> CreateAsync(CreateDraftRequest request, bool privateEarlyAccess, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!privateEarlyAccess && !await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.Educator, cancellationToken))
            {
                return Forbid();
            }
            if (!Enum.TryParse<AuthoringMode>(request.Mode, true, out var mode))
            {
                return BadRequest(new { message = "Authoring mode must be Manual, Prompt, Materials, Template, or Voice." });
            }
            var objectives = request.LearningObjectives
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (objectives.Any(value => value.Length > 500))
            {
                return BadRequest(new { message = "Learning objectives must be 500 characters or fewer." });
            }
            CourseTemplateDto? template = null;
            if (mode == AuthoringMode.Template)
            {
                template = CourseTemplateCatalog.GetAll().SingleOrDefault(candidate =>
                    candidate.Id.Equals(request.TemplateId, StringComparison.OrdinalIgnoreCase));
                if (template == null) return BadRequest(new { message = "The selected template does not exist." });
            }
            if (mode is AuthoringMode.Prompt or AuthoringMode.Voice && string.IsNullOrWhiteSpace(request.Prompt))
            {
                return BadRequest(new { message = "A generation prompt is required." });
            }
            var materialModules = request.MaterialModules;
            if (materialModules.Any(module => module == null || string.IsNullOrWhiteSpace(module.ModuleKey) || string.IsNullOrWhiteSpace(module.Title)
                    || (module.SourceUrls.Count == 0 && module.AssetIds.Count == 0))
                || materialModules.Select(module => module.ModuleKey.Trim()).Distinct(StringComparer.Ordinal).Count() != materialModules.Count)
                return BadRequest(new { message = "Each material module needs a unique key, a title, and at least one source." });
            var sourceUrls = request.SourceUrls.Concat(materialModules.SelectMany(module => module.SourceUrls))
                .Select(value => value?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
            try
            {
                foreach (var url in sourceUrls) SourceIngestionService.ValidateSourceUri(url);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
            var materialIds = materialModules.SelectMany(module => module.AssetIds).Distinct().ToList();
            if (mode == AuthoringMode.Materials && sourceUrls.Count + materialIds.Count is < 1 or > 20)
                return BadRequest(new { message = "Select between 1 and 20 distinct material links or uploads." });
            if (mode != AuthoringMode.Materials && materialModules.Count > 0)
                return BadRequest(new { message = "Module materials require Materials mode." });
            if ((request.CoverAssetId.HasValue || materialIds.Count > 0) && !_features.AssetUploads) return NotFound();
            if (request.CoverAssetId.HasValue && !string.IsNullOrWhiteSpace(request.CoverImageUrl))
                return BadRequest(new { message = "Select either an uploaded cover or an external cover URL." });
            if (request.ClientRequestId == Guid.Empty) return BadRequest(new { message = "Invalid create request ID." });

            await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
            Guid? workspaceId;
            try
            {
                if (privateEarlyAccess)
                {
                    workspaceId = await EarlyAccessDrafts.Workspaces(_db, accountId).Select(w => (Guid?)w.Id).SingleOrDefaultAsync(cancellationToken);
                    if (!workspaceId.HasValue) return Forbid();
                }
                else workspaceId = await _workspaces.ResolveForCreationAsync(accountId, request.WorkspaceId, cancellationToken);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { message = ex.Message });
            }
            if (!workspaceId.HasValue)
            {
                return Conflict(new { message = "Unified authoring requires an active workspace." });
            }

            string? creationFingerprint = null;
            if (request.ClientRequestId is Guid clientRequestId)
            {
                creationFingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions)));
                var prior = await (from generation in _db.CourseGenerationRequests
                                   join draft in _db.AuthoringProjects on generation.AuthoringProjectId equals draft.Id
                                   join saved in _db.Courses on draft.CourseId equals saved.Id
                                   where generation.Id == clientRequestId
                                   select new { draft, saved.Title, saved.Slug, generation.ConstraintsJson }).SingleOrDefaultAsync(cancellationToken);
                if (prior != null)
                {
                    using var constraints = JsonDocument.Parse(prior.ConstraintsJson);
                    if (prior.draft.CreatedByAccountId != accountId || prior.draft.WorkspaceId != workspaceId
                        || !constraints.RootElement.TryGetProperty("creationFingerprint", out var fingerprint) || fingerprint.GetString() != creationFingerprint)
                        return Conflict(new { message = "This create request ID has already been used for a different draft." });
                    return Ok(new { prior.draft.Id, prior.draft.CourseId, prior.draft.WorkspaceId, mode = prior.draft.Mode.ToString(), state = prior.draft.State.ToString(), prior.Title, prior.Slug });
                }
            }
            var selectedIds = materialIds.ToList();
            if (request.CoverAssetId is Guid coverId) selectedIds.Add(coverId);
            if (selectedIds.Count > 0 && !await _authorization.CanManageWorkspaceAsync(accountId, workspaceId.Value, cancellationToken)) return Forbid();
            var assets = await _db.Assets.Where(asset => selectedIds.Contains(asset.Id) && asset.WorkspaceId == workspaceId
                    && asset.Status == AssetStatus.Clean && asset.CleanStorageKey != null && asset.CleanStorageKey != "")
                .ToDictionaryAsync(asset => asset.Id, cancellationToken);
            if (materialIds.Any(id => !assets.TryGetValue(id, out var asset) || asset.Purpose != "CourseMaterial")
                || (request.CoverAssetId is Guid selectedCover && (!assets.TryGetValue(selectedCover, out var cover) || cover.Purpose != "CourseCover")))
                return Conflict(new { message = "Only clean uploads from this workspace with the matching course material or cover purpose can be used." });

            var accountName = await _db.Learners
                .Where(account => account.Id == accountId)
                .Select(account => account.Name)
                .SingleAsync(cancellationToken);
            var courseId = Guid.NewGuid();
            var now = UtcNow();
            var title = FirstValue(request.Title, template?.Title, mode == AuthoringMode.Manual ? null : request.Prompt, "Untitled course");
            title = title[..Math.Min(title.Length, 200)];
            var description = FirstValue(request.Description, template?.Description, request.Prompt);
            description = description[..Math.Min(description.Length, 2000)];
            var category = FirstValue(request.Category, template?.Category, "General");
            var audience = FirstValue(request.TargetAudience, template?.TargetAudience, "All Learners");
            var level = new[] { "Beginner", "Intermediate", "Advanced", "All Levels" }.Contains(request.Level) ? request.Level : "Beginner";
            var visibility = new[] { "Public", "Unlisted", "Private" }.Contains(request.Visibility) ? request.Visibility : "Private";
            if (!string.IsNullOrWhiteSpace(request.CoverImageUrl)
                && (!Uri.TryCreate(request.CoverImageUrl, UriKind.Absolute, out var coverUri)
                    || coverUri.Scheme is not ("http" or "https")
                    || !string.IsNullOrEmpty(coverUri.UserInfo)))
                return BadRequest(new { message = "Cover image URL must be a public HTTP or HTTPS URL." });
            if (request.IsPaid && !_features.Payments) return Conflict(new { message = "Paid courses are not available in early access." });
            if (request.IsPaid && request.PriceAmount <= 0) return BadRequest(new { message = "Paid courses require a positive price." });
            if (objectives.Count == 0 && template != null) objectives = template.LearningObjectives.ToList();
            var course = new Course
            {
                Id = courseId,
                WorkspaceId = workspaceId,
                CreatorLearnerId = accountId,
                CreatedByAccountId = accountId,
                UpdatedByAccountId = accountId,
                Title = title,
                Slug = Slug(title, courseId),
                Description = description,
                Overview = description,
                Category = category,
                TargetAudience = audience,
                LearningObjectives = objectives,
                Level = template?.Level ?? level,
                CompletionRule = template?.CompletionRule ?? "Complete every required lesson and pass required assessments.",
                RequirePassingQuizzes = template?.RequirePassingQuizzes ?? true,
                AccentColor = template?.AccentColor ?? "#1B3D2F",
                ThemeMode = template?.ThemeMode ?? "pine",
                ProviderName = accountName,
                Visibility = visibility,
                CoverAssetId = request.CoverAssetId,
                CoverImageUrl = request.CoverAssetId.HasValue ? $"/api/assets/{request.CoverAssetId}/download" : request.CoverImageUrl?.Trim(),
                CoverImageSource = request.CoverAssetId.HasValue ? "Upload" : null,
                IsPaid = request.IsPaid,
                PriceAmount = request.IsPaid ? request.PriceAmount : 0,
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "ETB" : request.Currency.Trim().ToUpperInvariant(),
                AppearanceJson = BuiltInAppearance(request.DesignPreset),
                AppearanceVersion = request.DesignPreset == "WitforgeClassic" ? 0 : 1,
                AppearanceUpdatedAt = request.DesignPreset == "WitforgeClassic" ? null : now,
                IsPublished = false,
                IsPublic = false,
                ShareCode = Guid.NewGuid().ToString("N").ToUpperInvariant(),
                ExternalMaterials = mode != AuthoringMode.Materials && sourceUrls.Count > 0 ? string.Join(';', sourceUrls) : null,
                CreatedAt = now,
                UpdatedAt = now
            };

            if (template != null)
            {
                MaterializeTemplate(course, template, now);
            }
            else if (mode == AuthoringMode.Manual)
            {
                AddInitialManualModule(course, now);
            }

            var projectId = Guid.NewGuid();
            var initialState = mode switch
            {
                AuthoringMode.Manual or AuthoringMode.Template => AuthoringProjectState.Reviewing,
                AuthoringMode.Materials => AuthoringProjectState.Analyzing,
                _ => AuthoringProjectState.Generating
            };
            var project = new AuthoringProject
            {
                Id = projectId,
                WorkspaceId = workspaceId.Value,
                CourseId = course.Id,
                CreatedByAccountId = accountId,
                LegacyEducatorProjectId = projectId,
                Mode = mode,
                State = initialState,
                Title = course.Title,
                CreatedAt = now,
                UpdatedAt = now
            };
            var legacyProject = new EducatorProject
            {
                Id = projectId,
                EducatorLearnerId = accountId,
                WorkspaceId = workspaceId,
                CourseId = course.Id,
                Title = course.Title,
                Description = course.Description,
                Status = LegacyStatus(initialState),
                CreatedAt = now,
                UpdatedAt = now
            };
            var generationRequest = new CourseGenerationRequest
            {
                Id = request.ClientRequestId ?? Guid.NewGuid(),
                AuthoringProjectId = project.Id,
                Prompt = request.Prompt.Trim(),
                Category = category,
                TargetAudience = audience,
                LearningObjectivesJson = JsonSerializer.Serialize(objectives, JsonOptions),
                ConstraintsJson = JsonSerializer.Serialize(new
                {
                    creationFingerprint,
                    templateSnapshot = template,
                    requestedTitle = request.Title,
                    requestedDescription = request.Description,
                    materialModules = materialModules.Select(module => new
                    {
                        moduleKey = module.ModuleKey.Trim(),
                        title = module.Title.Trim(),
                        sourceUrls = module.SourceUrls.Select(value => value.Trim()),
                        module.AssetIds,
                        sourceCount = module.SourceUrls.Count + module.AssetIds.Count
                    })
                }, JsonOptions),
                TemplateId = template?.Id,
                TemplateVersion = template == null ? null : 1,
                CreatedAt = now,
                UpdatedAt = now
            };

            _db.Add(course);
            _db.Add(project);
            _db.Add(legacyProject);
            _db.Add(new LegacyProjectAlias { LegacyProjectId = legacyProject.Id, AuthoringProjectId = project.Id, CreatedAt = now });
            _db.Add(generationRequest);
            _db.Add(new ProductActivityEvent
            {
                EventType = "studio.course_draft.created",
                ActorAccountId = accountId,
                WorkspaceId = workspaceId,
                CourseId = course.Id,
                CorrelationId = HttpContext.TraceIdentifier,
                MetadataJson = JsonSerializer.Serialize(new
                {
                    Mode = mode.ToString(),
                    ProjectId = project.Id,
                    customCategory = IsStandardCategory(category) ? null : category
                }),
                OccurredAt = now
            });
            if (template != null)
            {
                var existingVersion = await _db.CourseTemplateVersions.AnyAsync(candidate =>
                    candidate.TemplateKey == template.Id && candidate.Version == 1,
                    cancellationToken);
                if (!existingVersion)
                {
                    _db.Add(new CourseTemplateVersion
                    {
                        TemplateKey = template.Id,
                        Version = 1,
                        Name = template.Title,
                        Category = template.Category,
                        DefinitionJson = JsonSerializer.Serialize(template, JsonOptions),
                        CreatedAt = now
                    });
                }
            }

            foreach (var url in sourceUrls)
            {
                var sourceId = Guid.NewGuid();
                var uri = new Uri(url);
                var type = StudioMaterials.UrlType(uri);
                var reference = StudioMaterials.IsReferenceUrl(uri);
                _db.Add(new ProjectSource
                {
                    Id = sourceId,
                    ProjectId = legacyProject.Id,
                    Url = url,
                    Type = type,
                    Title = uri.Host,
                    Status = reference ? "ReferenceOnly" : "Pending",
                    Included = !reference,
                    CreatedAt = now
                });
                _db.Add(new AuthoringSource
                {
                    Id = sourceId,
                    AuthoringProjectId = project.Id,
                    LegacyProjectSourceId = sourceId,
                    Kind = AuthoringSourceKind.Url,
                    Locator = url,
                    Status = reference ? "ReferenceOnly" : "Pending",
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            foreach (var assetId in materialIds)
                await AddAssetSourceAsync(project, assets[assetId], accountId, null, null, now, cancellationToken);
            if (request.CoverAssetId.HasValue) AddAssetReference(request.CoverAssetId.Value, course.Id, nameof(Course), "Cover", accountId, now);

            if (mode is AuthoringMode.Prompt or AuthoringMode.Voice or AuthoringMode.Materials)
            {
                _db.Add(new AuthoringJob
                {
                    AuthoringProjectId = project.Id,
                    Kind = mode == AuthoringMode.Materials ? "AnalyzeSources" : "GenerateCourseDraft",
                    State = AuthoringJobState.Queued,
                    PayloadJson = JsonSerializer.Serialize(new { generationRequestId = generationRequest.Id }, JsonOptions),
                    AvailableAt = now,
                    ActorAccountId = accountId,
                    CorrelationId = HttpContext.TraceIdentifier,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            await _db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return CreatedAtAction(nameof(Get), new { id = project.Id }, new
            {
                project.Id,
                project.CourseId,
                project.WorkspaceId,
                Mode = project.Mode.ToString(),
                State = project.State.ToString(),
                course.Title,
                course.Slug
            });
        }

        public sealed class DiscoveryMessage
        {
            [Required, RegularExpression("^(user|assistant)$")] public string Role { get; set; } = "user";
            [Required, StringLength(4000)] public string Content { get; set; } = string.Empty;
        }

        public sealed class DiscoveryRequest
        {
            [Required, StringLength(4000)] public string Message { get; set; } = string.Empty;
            [MaxLength(16)] public List<DiscoveryMessage> History { get; set; } = [];
        }

        [HttpPost("discovery")]
        [EnableRateLimiting("generation")]
        public async Task<IActionResult> Discovery([FromBody] DiscoveryRequest request, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.Educator, cancellationToken)) return Forbid();
            var transcript = string.Join("\n", request.History.Select(message => $"{message.Role}: {message.Content.Trim()}"));
            var reply = await _llmGateway.CompleteAsync(
                "You are the Witforge educator course discovery assistant. Ask one concise, targeted question at a time about audience, prior knowledge, outcomes, depth, format, assessments, source material, accessibility, and evidence. Do not generate the course yet. When enough information is available, summarize the agreed course brief and end with READY_FOR_BLUEPRINT.",
                $"Conversation so far:\n{transcript}\neducator: {request.Message.Trim()}\nRespond with the next useful question or final brief.",
                LlmRole.Model2_Architect,
                cancellationToken);
            return Ok(new { reply });
        }

        [HttpPost("{id:guid}/archive")]
        public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var course = await _db.Courses.SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            if (course.IsPublished) return Conflict(new { message = "Unpublish the course before archiving it." });
            if (project.Mode == AuthoringMode.Materials && project.State is not (AuthoringProjectState.Reviewing or AuthoringProjectState.PublishReady or AuthoringProjectState.Published or AuthoringProjectState.Failed))
                return Conflict(new { message = "Finish material review and generation before archiving this draft." });
            course.IsArchived = true;
            course.ArchivedAt = UtcNow();
            project.State = AuthoringProjectState.Archived;
            project.UpdatedAt = UtcNow();
            project.Version++;
            await _db.SaveChangesAsync(cancellationToken);
            return NoContent();
        }

        [HttpDelete("{id:guid}/archive")]
        public async Task<IActionResult> Restore(Guid id, CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var course = await _db.Courses.SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            if (!course.IsArchived || project.State != AuthoringProjectState.Archived) return Conflict(new { message = "Only an archived draft can be restored." });
            course.IsArchived = false;
            course.ArchivedAt = null;
            project.State = project.Mode == AuthoringMode.Materials && project.FailureCode != null ? AuthoringProjectState.Failed : AuthoringProjectState.Reviewing;
            project.UpdatedAt = UtcNow();
            project.Version++;
            await _db.SaveChangesAsync(cancellationToken);
            return NoContent();
        }

        [HttpPost("{id:guid}/approve")]
        [EnableRateLimiting("generation")]
        public async Task<IActionResult> ApproveDraft(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            if (project.State is not (AuthoringProjectState.AwaitingApproval or AuthoringProjectState.Reviewing))
            {
                return Conflict(new { message = "This draft is not awaiting generation approval." });
            }
            if (project.Mode == AuthoringMode.Materials && (project.State != AuthoringProjectState.AwaitingApproval ||
                await _db.SourceConflicts.AnyAsync(c => c.ProjectId == (project.LegacyEducatorProjectId ?? project.Id) && c.ResolvedAt == null, cancellationToken)))
                return Conflict(new { message = "Finish source review and preview the material outline before approving generation." });
            var course = await _db.Courses
                .Include(candidate => candidate.Modules)
                .ThenInclude(module => module.Lessons)
                .Include(candidate => candidate.Modules)
                .ThenInclude(module => module.Quizzes)
                .SingleAsync(candidate => candidate.Id == project.CourseId, cancellationToken);
            var modules = course.Modules.OrderBy(module => module.ModuleNumber).ToList();
            if (modules.Count == 0) return Conflict(new { message = "Add or generate a course outline before approval." });
            // Material-only modules already have playable/downloadable lessons. Never append
            // generated content to those (or overwrite educator edits in a mixed draft).
            if (project.Mode == AuthoringMode.Materials)
            {
                modules = modules.Where(module => !module.Lessons.Any() && !module.Quizzes.Any()).ToList();
                var plan = await StudioMaterials.SavedPlanAsync(_db, project.Id, cancellationToken);
                if (modules.Any(module => !plan.Any(item => item.ModuleId == module.Id && item.SourceIds.Length != 0)))
                    return Conflict(new { message = "Every generated module needs assigned, reviewed source material. Write unassigned modules manually." });
            }
            if (modules.Count == 0 || modules.Any(module => module.Lessons.Any() || module.Quizzes.Any()))
            {
                project.State = AuthoringProjectState.Reviewing;
                project.UpdatedAt = UtcNow();
                project.Version++;
                await _db.SaveChangesAsync(cancellationToken);
                return Ok(new { project.Id, project.State });
            }
            if (await _db.GenerationJobs.AnyAsync(job =>
                job.CourseId == course.Id && (job.Status == GenerationJob.QueuedStatus || job.Status == GenerationJob.RunningStatus),
                cancellationToken))
            {
                return Conflict(new { message = "Course generation is already active." });
            }

            var now = UtcNow();
            var parent = new AuthoringJob
            {
                AuthoringProjectId = project.Id,
                Kind = "GenerateModules",
                State = AuthoringJobState.Waiting,
                ProgressPercent = 0,
                ActorAccountId = accountId,
                CorrelationId = HttpContext.TraceIdentifier,
                CreatedAt = now,
                UpdatedAt = now
            };
            _db.Add(parent);
            var legacyProjectId = project.LegacyEducatorProjectId ?? project.Id;
            foreach (var module in modules)
            {
                _db.Add(new GenerationJob
                {
                    ProjectId = legacyProjectId,
                    AuthoringJobId = parent.Id,
                    CourseId = course.Id,
                    ModuleIndex = module.ModuleNumber - 1,
                    ModuleTitle = module.Title,
                    Kind = GenerationJob.JitModuleKind,
                    RequestJson = JsonSerializer.Serialize(new QueuedModuleGenerationPayload
                    {
                        ModuleId = module.Id,
                        LearnerId = accountId
                    }, JsonOptions),
                    Status = GenerationJob.QueuedStatus,
                    CreatedAt = now,
                    AvailableAt = now,
                    CorrelationId = HttpContext.TraceIdentifier,
                    CausationId = parent.Id.ToString(),
                    ActorLearnerId = accountId
                });
            }
            project.State = AuthoringProjectState.Generating;
            project.UpdatedAt = now;
            project.Version++;
            var legacyProject = await _db.EducatorProjects.SingleAsync(candidate => candidate.Id == legacyProjectId, cancellationToken);
            legacyProject.Status = "Generating";
            legacyProject.UpdatedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            return Accepted(new { project.Id, project.State, jobId = parent.Id, modules = modules.Count });
        }

        [HttpPost("{id:guid}/analyze")]
        [EnableRateLimiting("generation")]
        public async Task<IActionResult> Analyze(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var active = await _db.AuthoringJobs.FirstOrDefaultAsync(job =>
                job.AuthoringProjectId == project.Id
                && (job.State == AuthoringJobState.Queued || job.State == AuthoringJobState.Running || job.State == AuthoringJobState.Waiting), cancellationToken);
            if (active?.Kind == "AnalyzeSources") return Accepted(new { project.Id, state = project.State.ToString(), jobId = active.Id });
            if (active != null || project.Mode != AuthoringMode.Materials || project.State != AuthoringProjectState.Draft
                || await _db.Modules.AnyAsync(module => module.CourseId == project.CourseId, cancellationToken))
                return Conflict(new { message = "Only a material draft without an outline can start analysis. Retry a failed job instead." });
            if (!await _db.AuthoringSources.AnyAsync(source => source.AuthoringProjectId == project.Id, cancellationToken))
                return Conflict(new { message = "Attach source material before starting analysis." });

            var now = UtcNow();
            var job = new AuthoringJob
            {
                AuthoringProjectId = project.Id,
                Kind = "AnalyzeSources",
                State = AuthoringJobState.Queued,
                AvailableAt = now,
                ActorAccountId = accountId,
                CorrelationId = HttpContext.TraceIdentifier,
                CreatedAt = now,
                UpdatedAt = now
            };
            _db.Add(job);
            project.State = AuthoringProjectState.Analyzing;
            project.UpdatedAt = now;
            project.Version++;
            await _db.SaveChangesAsync(cancellationToken);
            return Accepted(new { project.Id, project.State, jobId = job.Id });
        }

        [HttpPost("{id:guid}/retry")]
        [EnableRateLimiting("generation")]
        public async Task<IActionResult> Retry(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            if (project.State != AuthoringProjectState.Failed) return Conflict(new { message = "Only failed jobs can be retried." });
            var job = await _db.AuthoringJobs
                .Where(candidate => candidate.AuthoringProjectId == project.Id && candidate.State == AuthoringJobState.Failed)
                .OrderByDescending(candidate => candidate.UpdatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (job == null) return Conflict(new { message = "There is no failed authoring job to retry." });
            if (project.Mode == AuthoringMode.Materials && job.Kind != "AnalyzeSources" && await _db.SourceConflicts.AnyAsync(c =>
                    c.ProjectId == (project.LegacyEducatorProjectId ?? project.Id) && c.ResolvedAt == null, cancellationToken))
                return Conflict(new { message = "Review outstanding source findings before retrying generation." });
            var now = UtcNow();
            job.State = AuthoringJobState.Queued;
            job.AttemptCount = 0;
            if (job.Kind is "AnalyzeSources" or StudioMaterials.OutlineJob)
            {
                if (await _db.Modules.AnyAsync(module => module.CourseId == project.CourseId, cancellationToken))
                    return Conflict(new { message = "The course already has an outline; no edits were overwritten." });
            }
            if (job.Kind == "AnalyzeSources")
            {
                var assetIds = _db.AuthoringSources.Where(source => source.AuthoringProjectId == project.Id && source.AssetId.HasValue)
                    .Select(source => source.AssetId!.Value);
                foreach (var asset in await _db.Assets.Where(asset => assetIds.Contains(asset.Id) && asset.WorkspaceId == project.WorkspaceId
                             && asset.Purpose == "CourseMaterial" && asset.Status == AssetStatus.Clean && asset.CleanStorageKey != null).ToListAsync(cancellationToken))
                    await EnsureExtractionAsync(asset, now, cancellationToken);
            }
            else if (job.Kind == "GenerateModules")
            {
                var failed = await _db.GenerationJobs.Where(child => child.AuthoringJobId == job.Id && child.Status == GenerationJob.FailedStatus).ToListAsync(cancellationToken);
                if (failed.Count == 0) return Conflict(new { message = "There are no failed modules to retry." });
                foreach (var child in failed)
                {
                    child.Status = GenerationJob.QueuedStatus;
                    child.AttemptCount = 0;
                    child.AvailableAt = now;
                    child.CompletedAt = null;
                    child.ErrorCode = null;
                    child.Error = null;
                }
                job.State = AuthoringJobState.Waiting;
            }
            job.AvailableAt = now;
            job.ErrorCode = null;
            job.ErrorDetail = null;
            job.CompletedAt = null;
            job.UpdatedAt = now;
            job.ActorAccountId = accountId;
            job.LeaseOwner = null;
            job.LeaseToken = null;
            job.LeaseExpiresAt = null;
            project.State = job.Kind switch { "AnalyzeSources" => AuthoringProjectState.Analyzing, StudioMaterials.OutlineJob => AuthoringProjectState.BuildingOutline, _ => AuthoringProjectState.Generating };
            project.FailureCode = null;
            project.FailureDetail = null;
            project.UpdatedAt = now;
            project.Version++;
            await _db.SaveChangesAsync(cancellationToken);
            return Accepted(new { project.Id, project.State, jobId = job.Id });
        }

        [HttpPost("{id:guid}/publish")]
        public async Task<IActionResult> Publish(Guid id, CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring || !_features.ImmutableReleases) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            if (project.State is not (AuthoringProjectState.Reviewing or AuthoringProjectState.PublishReady or AuthoringProjectState.Published))
            {
                return Conflict(new { message = "Finish course generation and review before publishing a release." });
            }
            try
            {
                var release = await _releases.PublishAsync(project.CourseId, accountId, cancellationToken);
                return Ok(new
                {
                    release.Id,
                    release.CourseId,
                    release.Version,
                    release.ContentHash,
                    release.PublishedAt
                });
            }
            catch (CourseReleaseValidationException ex)
            {
                return BadRequest(new { message = ex.Message, errors = ex.Errors });
            }
        }

        [HttpPost("{id:guid}/sources/assets/{assetId:guid}")]
        public async Task<IActionResult> AttachAssetSource(
            Guid id,
            Guid assetId,
            [FromQuery, StringLength(64)] string? moduleKey,
            [FromQuery, StringLength(200)] string? moduleTitle,
            CancellationToken cancellationToken)
        {
            if (!_features.UnifiedAuthoring || !_features.AssetUploads) return NotFound();
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var projectId = await ResolveProjectIdAsync(id, cancellationToken);
            if (!projectId.HasValue) return NotFound();
            var project = await _db.AuthoringProjects.SingleAsync(candidate => candidate.Id == projectId.Value, cancellationToken);
            if (!await _authorization.CanManageCourseAsync(accountId, project.CourseId, cancellationToken)) return Forbid();
            var asset = await _db.Assets.SingleOrDefaultAsync(candidate => candidate.Id == assetId, cancellationToken);
            if (asset == null
                || asset.WorkspaceId != project.WorkspaceId
                || asset.Purpose != "CourseMaterial"
                || asset.Status != AssetStatus.Clean || string.IsNullOrWhiteSpace(asset.CleanStorageKey))
            {
                return Conflict(new { message = "Only a clean course material from this workspace can be attached." });
            }
            if (asset.OwnerAccountId != accountId && !await _authorization.CanManageWorkspaceAsync(accountId, project.WorkspaceId, cancellationToken)) return Forbid();
            if (await _db.AuthoringSources.AnyAsync(source =>
                source.AuthoringProjectId == project.Id && source.AssetId == asset.Id,
                cancellationToken))
            {
                return NoContent();
            }

            if (project.Mode != AuthoringMode.Materials || project.State is not (AuthoringProjectState.Draft or AuthoringProjectState.Failed)
                || await _db.AuthoringJobs.AnyAsync(job => job.AuthoringProjectId == project.Id && job.Kind == "AnalyzeSources" && job.State == AuthoringJobState.Succeeded, cancellationToken)
                || await _db.SourceConflicts.AnyAsync(c => c.ProjectId == (project.LegacyEducatorProjectId ?? project.Id), cancellationToken)
                || await _db.Modules.AnyAsync(module => module.CourseId == project.CourseId, cancellationToken))
                return Conflict(new { message = "Sources cannot be changed after analysis starts or an outline is created." });
            if (await _db.AuthoringSources.CountAsync(source => source.AuthoringProjectId == project.Id, cancellationToken) >= 20)
                return BadRequest(new { message = "Use at most 20 material sources per draft." });
            var now = UtcNow();
            var status = await AddAssetSourceAsync(project, asset, accountId, moduleKey?.Trim(), moduleTitle?.Trim(), now, cancellationToken);
            project.UpdatedAt = now;
            project.Version++;
            await _db.SaveChangesAsync(cancellationToken);
            return Accepted(new { project.Id, assetId = asset.Id, status });
        }

        private async Task<string> AddAssetSourceAsync(AuthoringProject project, Asset asset, Guid accountId,
            string? moduleKey, string? moduleTitle, DateTime now, CancellationToken cancellationToken)
        {
            var derivative = await EnsureExtractionAsync(asset, now, cancellationToken);
            var status = derivative != null ? "Extracted" : AssetContentExtractor.IsTextDocument(asset.ContentType) ? "Pending" : "ReferenceOnly";
            var source = new AuthoringSource
            {
                AuthoringProjectId = project.Id,
                Kind = AuthoringSourceKind.Asset,
                AssetId = asset.Id,
                Locator = $"asset:{asset.Id}",
                Status = status,
                ExtractedTextReference = derivative?.StorageKey,
                MetadataJson = JsonSerializer.Serialize(new
                {
                    asset.OriginalFileName,
                    asset.ContentType,
                    asset.SizeBytes,
                    moduleKey,
                    moduleTitle
                }, JsonOptions),
                CreatedAt = now,
                UpdatedAt = now
            };
            _db.Add(source);
            AddAssetReference(asset.Id, project.Id, nameof(AuthoringProject), $"Source:{asset.Id}", accountId, now);
            if (!await _db.AssetReferences.AnyAsync(reference => reference.EntityType == nameof(Course) && reference.EntityId == project.CourseId
                    && reference.Purpose == $"Material:{asset.Id}", cancellationToken))
                AddAssetReference(asset.Id, project.CourseId, nameof(Course), $"Material:{asset.Id}", accountId, now);
            return status;
        }

        private void AddAssetReference(Guid assetId, Guid entityId, string entityType, string purpose, Guid accountId, DateTime now) =>
            _db.Add(new AssetReference
            {
                AssetId = assetId,
                EntityType = entityType,
                EntityId = entityId,
                Purpose = purpose,
                CreatedByAccountId = accountId,
                CreatedAt = now
            });

        private async Task<AssetDerivative?> EnsureExtractionAsync(Asset asset, DateTime now, CancellationToken cancellationToken)
        {
            var derivative = await _db.AssetDerivatives.SingleOrDefaultAsync(candidate => candidate.AssetId == asset.Id && candidate.Kind == "ExtractedText", cancellationToken);
            if (derivative == null && AssetContentExtractor.IsTextDocument(asset.ContentType)
                && !await _db.AssetProcessingJobs.AnyAsync(job =>
                    job.AssetId == asset.Id && job.Kind == "Extract" && (job.State == "Queued" && job.AttemptCount < job.MaxAttempts
                        || job.State == "Running" && (job.AttemptCount < job.MaxAttempts || job.LeaseExpiresAt > now)),
                    cancellationToken))
            {
                _db.Add(new AssetProcessingJob
                {
                    AssetId = asset.Id,
                    Kind = "Extract",
                    State = "Queued",
                    AvailableAt = now,
                    CorrelationId = HttpContext.TraceIdentifier,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            return derivative;
        }

        private async Task<Guid?> ResolveProjectIdAsync(Guid id, CancellationToken cancellationToken)
        {
            if (await _db.AuthoringProjects.AnyAsync(project => project.Id == id, cancellationToken)) return id;
            return await _db.LegacyProjectAliases
                .Where(alias => alias.LegacyProjectId == id)
                .Select(alias => (Guid?)alias.AuthoringProjectId)
                .SingleOrDefaultAsync(cancellationToken);
        }

        private static void MaterializeTemplate(Course course, CourseTemplateDto template, DateTime now)
        {
            var moduleNumber = 1;
            foreach (var moduleTemplate in template.Modules)
            {
                var module = new Module
                {
                    CourseId = course.Id,
                    ModuleNumber = moduleNumber++,
                    Title = moduleTemplate.Title,
                    Summary = moduleTemplate.Summary,
                    EstimatedHours = moduleTemplate.EstimatedHours,
                    GenerationStatus = ModuleGenerationStatus.Ready,
                    GeneratedAt = now
                };
                var lessonNumber = 1;
                foreach (var lessonTemplate in moduleTemplate.Lessons)
                {
                    module.Lessons.Add(new Lesson
                    {
                        ModuleId = module.Id,
                        LessonNumber = lessonNumber++,
                        Title = lessonTemplate.Title,
                        Summary = lessonTemplate.Summary,
                        ContentMarkdown = lessonTemplate.ContentMarkdown,
                        ReadingTimeMinutes = lessonTemplate.ReadingTimeMinutes,
                        CreatedAt = now
                    });
                }
                course.Modules.Add(module);
            }
            if (!string.IsNullOrWhiteSpace(template.SampleAssignmentTitle))
            {
                course.Assignments.Add(new Assignment
                {
                    CourseId = course.Id,
                    Title = template.SampleAssignmentTitle,
                    InstructionsMarkdown = template.SampleAssignmentInstructions,
                    CreatedAt = now
                });
            }
        }

        private static void AddInitialManualModule(Course course, DateTime now)
        {
            var module = new Module
            {
                CourseId = course.Id,
                ModuleNumber = 1,
                Title = "Introduction",
                Summary = "Introduce the course goals and learning path.",
                EstimatedHours = 1,
                GenerationStatus = ModuleGenerationStatus.Ready,
                GeneratedAt = now
            };
            module.Lessons.Add(new Lesson
            {
                ModuleId = module.Id,
                LessonNumber = 1,
                Title = "Welcome and course objectives",
                ContentMarkdown = string.Empty,
                ReadingTimeMinutes = 10,
                CreatedAt = now
            });
            course.Modules.Add(module);
        }

        private static string FirstValue(params string?[] values) =>
            values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

        private static string Slug(string title, Guid id)
        {
            var value = SlugCharacters().Replace(title.Trim().ToLowerInvariant(), "-").Trim('-');
            if (string.IsNullOrWhiteSpace(value)) value = "course";
            value = value[..Math.Min(value.Length, 100)];
            return $"{value}-{id:N}"[..Math.Min(value.Length + 9, 120)];
        }

        private static string LegacyStatus(AuthoringProjectState state) => state switch
        {
            AuthoringProjectState.Analyzing => "Analyzing",
            AuthoringProjectState.Generating => "Generating",
            AuthoringProjectState.AwaitingApproval => "BlueprintReady",
            AuthoringProjectState.Reviewing or AuthoringProjectState.PublishReady => "ReadyForReview",
            AuthoringProjectState.Published => "Published",
            AuthoringProjectState.Archived => "Archived",
            AuthoringProjectState.Failed => "GenerationFailed",
            _ => "Draft"
        };

        private static bool IsStandardCategory(string value) => new[]
        {
            "Business", "Technology", "Design", "Education", "Health", "Science", "Humanities", "Personal Development", "Languages", "General"
        }.Contains(value, StringComparer.OrdinalIgnoreCase);

        private static string? BuiltInAppearance(string? preset)
        {
            if (string.IsNullOrWhiteSpace(preset) || preset == "WitforgeClassic") return null;
            var layout = preset switch
            {
                "EditorialForest" => "Editorial",
                "SidebarStudio" => "Sidebar",
                "PresentationBold" => "Presentation",
                _ => "Classic"
            };
            var colors = preset switch
            {
                "PresentationBold" => new { primary = "#3D63DD", secondary = "#FF735D", background = "#F4F1E8", surface = "#FFFFFF", text = "#17221C" },
                "SidebarStudio" => new { primary = "#1D3557", secondary = "#A8DADC", background = "#F1FAEE", surface = "#FFFFFF", text = "#17212B" },
                _ => new { primary = "#176B4A", secondary = "#C7F464", background = "#F7F5EF", surface = "#FFFFFF", text = "#252525" }
            };
            return JsonSerializer.Serialize(new
            {
                themeMode = "Auto",
                canvasLayout = layout,
                primaryColor = colors.primary,
                secondaryColor = colors.secondary,
                backgroundColor = colors.background,
                surfaceColor = colors.surface,
                textColor = colors.text,
                darkPrimaryColor = "#7EE2B8",
                darkSecondaryColor = "#C7F464",
                darkBackgroundColor = "#101511",
                darkSurfaceColor = "#18211B",
                darkTextColor = "#F3F0E8",
                headingFont = preset == "EditorialForest" ? "Merriweather" : "Manrope",
                bodyFont = preset == "EditorialForest" ? "SourceSerif" : "Inter",
                contentWidth = preset == "PresentationBold" ? "Wide" : preset == "EditorialForest" ? "Narrow" : "Standard",
                spacing = preset == "SidebarStudio" ? "Compact" : "Comfortable",
                cardStyle = preset == "PresentationBold" ? "Flat" : "Rounded",
                buttonStyle = preset == "SidebarStudio" ? "Outline" : "Solid",
                borderStyle = "Subtle"
            }, JsonOptions);
        }

        private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

        [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
        private static partial Regex SlugCharacters();
    }
}
