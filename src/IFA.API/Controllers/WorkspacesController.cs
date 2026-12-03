using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IFA.API.Controllers
{
    [ApiController]
    [Authorize]
    [Route("api/workspaces")]
    public sealed partial class WorkspacesController : BaseApiController
    {
        private readonly IApplicationDbContext _db;
        private readonly IPlatformAuthorizationService _authorization;
        private readonly TimeProvider _timeProvider;
        private readonly IApplicationSecretProtector _protector;
        private readonly IReadOnlyList<EducatorPreapproval> _preapprovals;

        public WorkspacesController(
            IApplicationDbContext db,
            IPlatformAuthorizationService authorization,
            TimeProvider timeProvider,
            IApplicationSecretProtector protector,
            IOptions<AuthOptions> auth)
        {
            _db = db;
            _authorization = authorization;
            _timeProvider = timeProvider;
            _protector = protector;
            _preapprovals = auth.Value.PreapprovedEducators;
        }

        public sealed class CreateApplicationRequest
        {
            [Required, StringLength(160)]
            public string DisplayName { get; set; } = string.Empty;
            [StringLength(200)]
            public string? Title { get; set; }
            [StringLength(4000)]
            public string? Bio { get; set; }
            [StringLength(20_000)]
            public string EvidenceJson { get; set; } = "[]";
        }

        public sealed class ApplicationDecisionRequest
        {
            [Required, RegularExpression("^(Approved|Rejected)$")]
            public string Decision { get; set; } = string.Empty;
            [Required, StringLength(1000)]
            public string Reason { get; set; } = string.Empty;
        }

        public sealed class InviteMemberRequest
        {
            [Required, EmailAddress, StringLength(254)]
            public string Email { get; set; } = string.Empty;
            [Required, RegularExpression("^(Admin|Instructor)$")]
            public string Role { get; set; } = "Instructor";
            [StringLength(1000)]
            public string CustomMessage { get; set; } = string.Empty;
            [MaxLength(100)]
            public List<Guid> CourseIds { get; set; } = [];
        }

        public sealed class AcceptInvitationRequest
        {
            [Required, StringLength(500)]
            public string Token { get; set; } = string.Empty;
        }

        [HttpGet("mine")]
        public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var workspaces = await _db.WorkspaceMemberships
                .Where(membership => membership.AccountId == accountId
                    && membership.State != WorkspaceMembershipState.Revoked)
                .Join(_db.EducatorWorkspaces,
                    membership => membership.WorkspaceId,
                    workspace => workspace.Id,
                    (membership, workspace) => new
                    {
                        workspace.Id,
                        workspace.Name,
                        workspace.Slug,
                        Type = workspace.Type.ToString(),
                        Status = workspace.Status.ToString(),
                        workspace.AuthorizationVersion,
                        membershipId = membership.Id,
                        Role = membership.Role.ToString(),
                        State = membership.State.ToString()
                    })
                .OrderBy(item => item.Name)
                .ToListAsync(cancellationToken);
            return Ok(workspaces);
        }

        [HttpPost("applications/individual")]
        public Task<IActionResult> CreateIndividualApplication(
            [FromBody] CreateApplicationRequest request,
            CancellationToken cancellationToken) => CreateApplicationAsync(EducatorWorkspaceType.Individual, request, false, cancellationToken);

        [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
        public sealed class OnboardRequest
        {
            [Required, RegularExpression("^(Individual|Organization)$")] public string Type { get; set; } = string.Empty;
            [StringLength(160)] public string? DisplayName { get; set; }
        }

        [HttpPost("applications/onboard")]
        [EnableRateLimiting("auth-sensitive")]
        public Task<IActionResult> Onboard([FromBody] OnboardRequest request, [FromServices] IOptions<FeatureOptions> features, CancellationToken cancellationToken)
        {
            if (!features.Value.Workspaces || !features.Value.UnifiedAuthoring) return Task.FromResult<IActionResult>(NotFound());
            if (request.Type is not ("Individual" or "Organization")) return Task.FromResult<IActionResult>(BadRequest());
            return CreateApplicationAsync(Enum.Parse<EducatorWorkspaceType>(request.Type),
                new CreateApplicationRequest { DisplayName = request.DisplayName ?? string.Empty }, true, cancellationToken);
        }

        private async Task<IActionResult> CreateApplicationAsync(EducatorWorkspaceType type, CreateApplicationRequest request, bool onboarding, CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
            var account = await _db.Learners.SingleAsync(candidate => candidate.Id == accountId, cancellationToken);
            if (account.DisabledAt.HasValue) return Forbid();
            AuthSession? approvedSession = null;
            string? approvalKey = null;
            if (onboarding)
            {
                if (!account.EducatorOnboardingPending || account.EarlyAccessWorkspaceId.HasValue || !account.EmailVerifiedAt.HasValue
                    || account.RegistrationIntent != "Educator" || account.Role != "Learner"
                    || await _db.AccountRoleGrants.AnyAsync(g => g.AccountId == accountId && (g.Role != AccountRoleKind.Learner || !g.IsActive || g.RevokedAt != null), cancellationToken)
                    || await _db.WorkspaceMemberships.AnyAsync(m => m.AccountId == accountId, cancellationToken)
                    || await _db.EducatorWorkspaces.AnyAsync(w => w.CreatedByAccountId == accountId, cancellationToken)
                    || await _db.EducatorApplications.AnyAsync(a => a.ApplicantAccountId == accountId, cancellationToken)) return Forbid();
                // A configured decision is approval for one specific new workspace, not evidence that
                // an email's domain owns an organization. Historical synthetic email stamps do not qualify.
                var matches = _preapprovals.Where(a => a.WorkspaceType == type.ToString()
                    && !string.IsNullOrWhiteSpace(a.Email) && a.Email.IndexOfAny(['*', '?']) < 0
                    && string.Equals(a.Email.Trim(), account.Email, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length == 1 && (account.GoogleSubject != null || account.EmailVerifiedAt > account.CreatedAt)
                    && await _db.AccountRoleGrants.AnyAsync(g => g.AccountId == accountId && g.Role == AccountRoleKind.Learner && g.IsActive && g.RevokedAt == null, cancellationToken)
                    && Guid.TryParse(User.FindFirstValue("session_id"), out var sessionId))
                {
                    var approvedName = matches[0].OrganizationName?.Trim();
                    if (type == EducatorWorkspaceType.Organization && approvedName is { Length: > 0 and <= 160 }
                        && string.IsNullOrWhiteSpace(request.DisplayName)) request.DisplayName = approvedName;
                    var correctWorkspace = type == EducatorWorkspaceType.Individual || (approvedName is { Length: > 0 and <= 160 }
                        && string.Equals(approvedName, request.DisplayName.Trim(), StringComparison.Ordinal)
                        && !await _db.EducatorWorkspaces.AnyAsync(w => w.Type == EducatorWorkspaceType.Organization
                            && w.Name.Trim().ToLower() == approvedName.ToLower(), cancellationToken));
                    approvalKey = "educator-preapproval:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Email.Trim().ToLowerInvariant())));
                    var nowUtc = UtcNow();
                    if (correctWorkspace && !await _db.AuditEvents.AnyAsync(a => a.CausationId == approvalKey, cancellationToken))
                        approvedSession = await _db.AuthSessions.SingleOrDefaultAsync(s => s.Id == sessionId && s.AccountId == accountId
                            && s.SiteScope == AuthSiteScope.App && s.RevokedAt == null && s.ExpiresAt > nowUtc
                            && s.AuthorizationVersionSnapshot == account.AuthorizationVersion, cancellationToken);
                }
                if (string.IsNullOrWhiteSpace(request.DisplayName)) request.DisplayName = type == EducatorWorkspaceType.Individual
                    ? account.Name : $"{account.Name[..Math.Min(account.Name.Length, 146)]}'s workspace";
            }
            if (string.IsNullOrWhiteSpace(request.DisplayName)) return BadRequest(new { message = "Workspace name is required." });
            var alreadyExists = type == EducatorWorkspaceType.Individual && await _db.WorkspaceMemberships
                .Where(membership => membership.AccountId == accountId
                    && membership.State != WorkspaceMembershipState.Revoked)
                .Join(_db.EducatorWorkspaces,
                    membership => membership.WorkspaceId,
                    workspace => workspace.Id,
                    (_, workspace) => workspace.Type)
                .AnyAsync(type => type == EducatorWorkspaceType.Individual, cancellationToken);
            if (alreadyExists)
            {
                return Conflict(new { code = "individual_workspace_exists", message = "This account already has an individual educator workspace." });
            }
            if (!ValidJsonArray(request.EvidenceJson))
            {
                return BadRequest(new { message = "Evidence must be a JSON array." });
            }

            var now = UtcNow();
            var workspace = new EducatorWorkspace
            {
                Type = type,
                Status = EducatorWorkspaceStatus.Draft,
                Name = request.DisplayName.Trim(),
                CreatedByAccountId = accountId,
                CreatedAt = now,
                UpdatedAt = now
            };
            workspace.Slug = Slug(request.DisplayName, workspace.Id);
            var membership = new WorkspaceMembership
            {
                WorkspaceId = workspace.Id,
                AccountId = accountId,
                Role = WorkspaceMembershipRole.Owner,
                State = WorkspaceMembershipState.Active,
                CreatedAt = now,
                AcceptedAt = now
            };
            var profile = new WorkspaceInstructorProfile
            {
                MembershipId = membership.Id,
                DisplayName = request.DisplayName.Trim(),
                Title = request.Title?.Trim(),
                Bio = request.Bio?.Trim(),
                UpdatedAt = now
            };
            var application = new EducatorApplication
            {
                WorkspaceId = workspace.Id,
                ApplicantAccountId = accountId,
                Status = "Draft",
                EvidenceJson = request.EvidenceJson,
                CreatedAt = now
            };
            _db.Add(workspace);
            _db.Add(membership);
            _db.Add(profile);
            _db.Add(application);
            account.RegistrationIntent = "Educator";
            account.EducatorOnboardingPending = false;
            if (approvedSession != null)
            {
                workspace.Status = EducatorWorkspaceStatus.Verified;
                application.Status = "Approved";
                application.DecidedAt = now;
                application.DecisionReason = "Advance approval by deployment administrator for this new workspace.";
                account.Role = "Educator";
                _db.Add(new AccountRoleGrant { AccountId = accountId, Role = AccountRoleKind.Educator, GrantedAt = now, Reason = application.DecisionReason });
                // Roles are read live for opaque sessions. Invalidate older sessions, keeping only the
                // authenticated session that redeemed this single-use approval on its original host.
                approvedSession.AuthorizationVersionSnapshot = ++account.AuthorizationVersion;
            }
            else if (onboarding) account.EarlyAccessWorkspaceId = workspace.Id;
            else account.AuthorizationVersion++;
            _db.Add(new AuditEvent
            {
                ActorLearnerId = accountId,
                Action = approvedSession != null ? "educator_application.preapproved" : onboarding ? "educator_workspace.private_drafts_started" : "educator_application.created",
                ResourceType = nameof(EducatorApplication),
                ResourceId = application.Id.ToString(),
                Outcome = application.Status,
                CausationId = approvedSession == null ? null : approvalKey,
                MetadataJson = approvedSession == null ? "{}" : JsonSerializer.Serialize(new { source = "Auth:PreapprovedEducators", workspaceId = workspace.Id, workspaceType = type.ToString() }),
                CorrelationId = HttpContext.TraceIdentifier,
                OccurredAt = now
            });
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return CreatedAtAction(nameof(GetApplication), new { id = application.Id }, new
            {
                application.Id,
                application.Status,
                workspaceId = workspace.Id,
                workspace.Slug
            });
        }

        [HttpGet("applications/{id:guid}")]
        public async Task<IActionResult> GetApplication(Guid id, CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var canReview = await CanReviewAsync(accountId, cancellationToken);
            var application = await _db.EducatorApplications.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            if (application == null)
            {
                return NotFound();
            }
            if (application.ApplicantAccountId != accountId && !canReview)
            {
                return Forbid();
            }
            return Ok(application);
        }

        [HttpGet("applications/mine")]
        public async Task<IActionResult> GetMyApplication(CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            var application = await _db.EducatorApplications
                .Where(candidate => candidate.ApplicantAccountId == accountId)
                .OrderByDescending(candidate => candidate.CreatedAt)
                .Join(_db.EducatorWorkspaces,
                    candidate => candidate.WorkspaceId,
                    workspace => workspace.Id,
                    (candidate, workspace) => new
                    {
                        candidate.Id,
                        candidate.Status,
                        candidate.CreatedAt,
                        candidate.SubmittedAt,
                        candidate.DecidedAt,
                        candidate.DecisionReason,
                        workspaceId = workspace.Id,
                        workspace.Name,
                         Type = workspace.Type.ToString()
                    })
                .FirstOrDefaultAsync(cancellationToken);
            return application == null ? NoContent() : Ok(application);
        }

        [HttpPost("applications/organization")]
        public Task<IActionResult> CreateOrganizationApplication(
            [FromBody] CreateApplicationRequest request,
            CancellationToken cancellationToken) => CreateApplicationAsync(EducatorWorkspaceType.Organization, request, false, cancellationToken);

        public sealed class SubmitEvidenceRequest
        {
            [StringLength(20_000)] public string EvidenceJson { get; set; } = "[]";
        }

        [HttpPost("applications/{id:guid}/submit")]
        public async Task<IActionResult> SubmitApplication(Guid id, CancellationToken cancellationToken,
            [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] SubmitEvidenceRequest? evidence = null)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
            var application = await _db.EducatorApplications.SingleOrDefaultAsync(candidate =>
                candidate.Id == id && candidate.ApplicantAccountId == accountId,
                cancellationToken);
            if (application == null)
            {
                return NotFound();
            }
            if (application.Status != "Draft")
            {
                return Conflict(new { message = "Only a draft application can be submitted." });
            }

            var now = UtcNow();
            var workspace = await _db.EducatorWorkspaces.SingleAsync(candidate => candidate.Id == application.WorkspaceId, cancellationToken);
            if (workspace.Status != EducatorWorkspaceStatus.Draft || workspace.SuspendedAt.HasValue) return Forbid();
            if (evidence != null)
            {
                if (!ValidJsonArray(evidence.EvidenceJson)) return BadRequest(new { message = "Evidence must be a JSON array." });
                application.EvidenceJson = evidence.EvidenceJson;
            }
            application.Status = "PendingReview";
            application.SubmittedAt = now;
            workspace.Status = EducatorWorkspaceStatus.PendingReview;
            workspace.UpdatedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return Ok(new { application.Id, application.Status, application.SubmittedAt });
        }

        [HttpGet("applications/review")]
        public async Task<IActionResult> ReviewQueue(CancellationToken cancellationToken)
        {
            var reviewerId = await GetCurrentLearnerIdAsync(_db);
            if (!await CanReviewAsync(reviewerId, cancellationToken))
            {
                return Forbid();
            }
            var queue = await _db.EducatorApplications
                .Where(application => application.Status == "PendingReview")
                .OrderBy(application => application.SubmittedAt)
                .ToListAsync(cancellationToken);
            return Ok(queue);
        }

        [HttpPost("applications/{id:guid}/decision")]
        public async Task<IActionResult> DecideApplication(
            Guid id,
            [FromBody] ApplicationDecisionRequest request,
            CancellationToken cancellationToken)
        {
            var reviewerId = await GetCurrentLearnerIdAsync(_db);
            if (!await CanReviewAsync(reviewerId, cancellationToken))
            {
                return Forbid();
            }

            await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
            var application = await _db.EducatorApplications.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            if (application == null)
            {
                return NotFound();
            }
            if (application.Status != "PendingReview")
            {
                return Conflict(new { message = "This application has already been decided." });
            }

            var now = UtcNow();
            var approved = request.Decision == "Approved";
            var workspace = await _db.EducatorWorkspaces.SingleAsync(candidate => candidate.Id == application.WorkspaceId, cancellationToken);
            if (workspace.Status != EducatorWorkspaceStatus.PendingReview || workspace.SuspendedAt.HasValue) return Forbid();
            application.Status = request.Decision;
            application.ReviewerAccountId = reviewerId;
            application.DecidedAt = now;
            application.DecisionReason = request.Reason.Trim();
            workspace.Status = approved ? EducatorWorkspaceStatus.Verified : EducatorWorkspaceStatus.Draft;
            workspace.UpdatedAt = now;
            workspace.AuthorizationVersion++;

            if (approved)
            {
                var grant = await _db.AccountRoleGrants.SingleOrDefaultAsync(candidate =>
                    candidate.AccountId == application.ApplicantAccountId
                    && candidate.Role == AccountRoleKind.Educator,
                    cancellationToken);
                if (grant == null)
                {
                    _db.Add(new AccountRoleGrant
                    {
                        AccountId = application.ApplicantAccountId,
                        Role = AccountRoleKind.Educator,
                        GrantedByAccountId = reviewerId,
                        GrantedAt = now
                    });
                }
                else
                {
                    grant.IsActive = true;
                    grant.RevokedAt = null;
                    grant.RevokedByAccountId = null;
                    grant.GrantedByAccountId = reviewerId;
                    grant.GrantedAt = now;
                }
                var account = await _db.Learners.SingleAsync(candidate => candidate.Id == application.ApplicantAccountId, cancellationToken);
                account.Role = "Educator";
                account.RegistrationIntent = "Educator";
                account.AuthorizationVersion++;
            }

            _db.Add(new AuditEvent
            {
                ActorLearnerId = reviewerId,
                Action = approved ? "educator_application.approved" : "educator_application.rejected",
                ResourceType = nameof(EducatorApplication),
                ResourceId = application.Id.ToString(),
                Outcome = application.Status,
                CorrelationId = HttpContext.TraceIdentifier,
                OccurredAt = now,
                MetadataJson = JsonSerializer.Serialize(new { reason = request.Reason })
            });
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return Ok(new { application.Id, application.Status, workspaceStatus = workspace.Status });
        }

        [HttpPost("{workspaceId:guid}/invitations")]
        [EnableRateLimiting("notifications")]
        public async Task<IActionResult> InviteMember(
            Guid workspaceId,
            [FromBody] InviteMemberRequest request,
            CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!await _authorization.CanManageWorkspaceAsync(accountId, workspaceId, cancellationToken))
            {
                return Forbid();
            }
            var workspace = await _db.EducatorWorkspaces.SingleOrDefaultAsync(candidate => candidate.Id == workspaceId, cancellationToken);
            if (workspace == null)
            {
                return NotFound();
            }
            if (workspace.Type != EducatorWorkspaceType.Organization)
            {
                return Conflict(new { message = "Individual workspaces cannot add team members." });
            }
            if (workspace.Status != EducatorWorkspaceStatus.Verified) return Forbid();

            var email = request.Email.Trim().ToLowerInvariant();
            var courseIds = request.Role == "Instructor" ? request.CourseIds.Distinct().ToArray() : [];
            if (request.Role == "Instructor" && courseIds.Length == 0)
                return BadRequest(new { message = "Assign at least one course to an instructor invitation." });
            if (courseIds.Length > 0)
            {
                var validCourseCount = await _db.Courses.CountAsync(course =>
                    course.WorkspaceId == workspaceId && courseIds.Contains(course.Id),
                    cancellationToken);
                if (validCourseCount != courseIds.Length)
                {
                    return BadRequest(new { message = "Every instructor assignment must belong to this organization workspace." });
                }
            }
            var existingAccountId = await _db.Learners
                .Where(account => account.Email == email)
                .Select(account => (Guid?)account.Id)
                .SingleOrDefaultAsync(cancellationToken);
            if (existingAccountId.HasValue
                && await _db.WorkspaceMemberships.AnyAsync(membership =>
                    membership.WorkspaceId == workspaceId
                    && membership.AccountId == existingAccountId.Value
                    && membership.State != WorkspaceMembershipState.Revoked,
                    cancellationToken))
            {
                return Conflict(new { message = "This account already belongs to the workspace." });
            }

            var rawToken = RandomNumberGenerator.GetBytes(32);
            var now = UtcNow();
            var invitation = new WorkspaceInvitation
            {
                WorkspaceId = workspaceId,
                Email = email,
                Role = Enum.Parse<WorkspaceMembershipRole>(request.Role),
                CustomMessage = request.CustomMessage.Trim(),
                CourseIdsJson = JsonSerializer.Serialize(courseIds),
                TokenHash = SHA256.HashData(rawToken),
                InvitedByAccountId = accountId,
                CreatedAt = now,
                ExpiresAt = now.AddDays(7)
            };
            var token = WebEncoders.Base64UrlEncode(rawToken);
            _db.Add(invitation);
            _db.Add(new OutboxMessage
            {
                Type = "workspace.invitation.email",
                AggregateType = nameof(EducatorWorkspace),
                AggregateId = workspaceId,
                DeduplicationKey = $"workspace-invite:{invitation.Id}",
                PayloadJson = JsonSerializer.Serialize(new
                {
                    invitationId = invitation.Id,
                    email,
                    workspaceName = workspace.Name,
                    protectedToken = _protector.Protect(token),
                    invitation.CustomMessage,
                    courseIds,
                    invitation.ExpiresAt
                }),
                OccurredAt = now,
                AvailableAt = now,
                ActorLearnerId = accountId,
                CorrelationId = HttpContext.TraceIdentifier
            });
            await _db.SaveChangesAsync(cancellationToken);
            return Accepted(new
            {
                invitation.Id,
                invitation.Email,
                invitation.Role,
                invitation.CustomMessage,
                courseIds,
                invitation.ExpiresAt,
                inviteUrl = $"/workspace-invitations/accept?token={Uri.EscapeDataString(token)}"
            });
        }

        [HttpGet("{workspaceId:guid}/members")]
        public async Task<IActionResult> Members(Guid workspaceId, CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!await CanManageTeamAsync(accountId, workspaceId, cancellationToken)) return Forbid();
            var members = await _db.WorkspaceMemberships
                .Where(membership => membership.WorkspaceId == workspaceId
                    && membership.State != WorkspaceMembershipState.Revoked)
                .Join(_db.Learners,
                    membership => membership.AccountId,
                    account => account.Id,
                    (membership, account) => new
                    {
                        membership.Id,
                        membership.AccountId,
                        Role = membership.Role.ToString(),
                        State = membership.State.ToString(),
                        membership.AcceptedAt,
                        account.Name,
                        account.Email,
                        account.AvatarUrl
                    })
                .OrderBy(member => member.Role)
                .ThenBy(member => member.Name)
                .ToListAsync(cancellationToken);
            var pendingInvitations = await _db.WorkspaceInvitations
                .Where(invitation => invitation.WorkspaceId == workspaceId
                    && invitation.AcceptedAt == null
                    && invitation.RevokedAt == null
                    && invitation.ExpiresAt > UtcNow())
                .Select(invitation => new
                {
                    invitation.Id,
                    invitation.Email,
                    Role = invitation.Role.ToString(),
                    invitation.CustomMessage,
                    courseIds = invitation.CourseIdsJson,
                    invitation.CreatedAt,
                    invitation.ExpiresAt
                })
                .ToListAsync(cancellationToken);
            return Ok(new { members, pendingInvitations });
        }

        [HttpGet("invitations/preview")]
        [AllowAnonymous]
        public async Task<IActionResult> PreviewInvitation([FromQuery, StringLength(500)] string token, CancellationToken cancellationToken)
        {
            if (!TryHashToken(token, out var tokenHash)) return NotFound();
            var now = UtcNow();
            var invitation = await _db.WorkspaceInvitations
                .Where(candidate => candidate.TokenHash == tokenHash
                    && candidate.AcceptedAt == null
                    && candidate.RevokedAt == null
                    && candidate.ExpiresAt > now)
                .Join(_db.EducatorWorkspaces,
                    candidate => candidate.WorkspaceId,
                    workspace => workspace.Id,
                    (candidate, workspace) => new
                    {
                        candidate.Email,
                        Role = candidate.Role.ToString(),
                        candidate.CustomMessage,
                        candidate.ExpiresAt,
                        WorkspaceName = workspace.Name
                    })
                .SingleOrDefaultAsync(cancellationToken);
            return invitation == null ? NotFound() : Ok(invitation);
        }

        [HttpPost("invitations/accept")]
        public async Task<IActionResult> AcceptInvitation(
            [FromBody] AcceptInvitationRequest request,
            CancellationToken cancellationToken)
        {
            var accountId = await GetCurrentLearnerIdAsync(_db);
            if (!TryHashToken(request.Token, out var tokenHash))
            {
                return BadRequest(new { message = "The invitation is invalid or expired." });
            }

            await using var transaction = await CourseAccess.BeginMutationAsync(_db, cancellationToken);
            var now = UtcNow();
            var invitation = await _db.WorkspaceInvitations.SingleOrDefaultAsync(candidate =>
                candidate.TokenHash == tokenHash
                && candidate.AcceptedAt == null
                && candidate.RevokedAt == null
                && candidate.ExpiresAt > now,
                cancellationToken);
            var account = await _db.Learners.SingleAsync(candidate => candidate.Id == accountId, cancellationToken);
            if (invitation == null || account.DisabledAt.HasValue || !account.EmailVerifiedAt.HasValue
                || !account.Email.Equals(invitation.Email, StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { message = "The invitation is invalid, expired, or addressed to another account." });
            }
            var workspace = await _db.EducatorWorkspaces.SingleOrDefaultAsync(candidate => candidate.Id == invitation.WorkspaceId
                && candidate.Type == EducatorWorkspaceType.Organization && candidate.Status == EducatorWorkspaceStatus.Verified && candidate.SuspendedAt == null, cancellationToken);
            if (workspace == null) return Conflict(new { message = "This organization is no longer available for invitations." });
            if (!await _authorization.CanManageWorkspaceAsync(invitation.InvitedByAccountId, workspace.Id, cancellationToken)) return Forbid();

            var membership = await _db.WorkspaceMemberships.SingleOrDefaultAsync(candidate =>
                candidate.WorkspaceId == invitation.WorkspaceId && candidate.AccountId == accountId,
                cancellationToken);
            var educatorGrant = await _db.AccountRoleGrants.SingleOrDefaultAsync(candidate =>
                candidate.AccountId == accountId && candidate.Role == AccountRoleKind.Educator, cancellationToken);
            // A stale invitation is not a platform reinstatement or a way to replace a current role.
            if (membership?.State is WorkspaceMembershipState.Active or WorkspaceMembershipState.Suspended || membership?.SuspendedAt != null
                || (membership?.State == WorkspaceMembershipState.Revoked && (membership.RevokedAt == null || membership.RevokedAt >= invitation.CreatedAt))
                || (educatorGrant != null && (!educatorGrant.IsActive || educatorGrant.RevokedAt != null))) return Forbid();
            if (membership == null)
            {
                membership = new WorkspaceMembership
                {
                    WorkspaceId = invitation.WorkspaceId,
                    AccountId = accountId,
                    Role = invitation.Role,
                    State = WorkspaceMembershipState.Active,
                    InvitedByAccountId = invitation.InvitedByAccountId,
                    CreatedAt = invitation.CreatedAt,
                    AcceptedAt = now
                };
                _db.Add(membership);
                _db.Add(new WorkspaceInstructorProfile
                {
                    MembershipId = membership.Id,
                    DisplayName = account.Name,
                    UpdatedAt = now
                });
            }
            else
            {
                membership.Role = invitation.Role;
                membership.State = WorkspaceMembershipState.Active;
                membership.AcceptedAt = now;
                membership.RevokedAt = null;
            }
            invitation.AcceptedAt = now;
            invitation.AcceptedByAccountId = accountId;
            if (invitation.Role == WorkspaceMembershipRole.Instructor)
            {
                var assignedCourseIds = JsonSerializer.Deserialize<Guid[]>(invitation.CourseIdsJson) ?? [];
                foreach (var courseId in assignedCourseIds)
                {
                    if (!await _db.CourseInstructorAssignments.AnyAsync(assignment =>
                        assignment.CourseId == courseId && assignment.MembershipId == membership.Id,
                        cancellationToken))
                    {
                        _db.Add(new CourseInstructorAssignment
                        {
                            CourseId = courseId,
                            MembershipId = membership.Id,
                            AssignmentRole = "Instructor",
                            IsActive = true,
                            AssignedAt = now,
                            AssignedByAccountId = invitation.InvitedByAccountId
                        });
                    }
                }
            }
            if (educatorGrant == null)
            {
                _db.Add(new AccountRoleGrant
                {
                    AccountId = accountId,
                    Role = AccountRoleKind.Educator,
                    GrantedByAccountId = invitation.InvitedByAccountId,
                    GrantedAt = now,
                    Reason = "Accepted an educator workspace invitation"
                });
            }
            account.Role = "Educator";
            account.RegistrationIntent = "Educator";
            account.EducatorOnboardingPending = false;
            account.AuthorizationVersion++;
            workspace.AuthorizationVersion++;
            await _db.SaveChangesAsync(cancellationToken);
            if (transaction != null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
            return Ok(new { membership.Id, membership.WorkspaceId, membership.Role, membership.State });
        }

        [HttpDelete("{workspaceId:guid}/members/{membershipId:guid}")]
        public async Task<IActionResult> RevokeMember(
            Guid workspaceId,
            Guid membershipId,
            CancellationToken cancellationToken)
        {
            var actorId = await GetCurrentLearnerIdAsync(_db);
            if (!await CanManageTeamAsync(actorId, workspaceId, cancellationToken))
            {
                return Forbid();
            }
            var membership = await _db.WorkspaceMemberships.SingleOrDefaultAsync(candidate =>
                candidate.Id == membershipId && candidate.WorkspaceId == workspaceId,
                cancellationToken);
            if (membership == null)
            {
                return NotFound();
            }
            if (membership.Role == WorkspaceMembershipRole.Owner)
            {
                return Conflict(new { message = "Transfer workspace ownership before removing its owner." });
            }

            var now = UtcNow();
            membership.State = WorkspaceMembershipState.Revoked;
            membership.RevokedAt = now;
            var assignments = await _db.CourseInstructorAssignments
                .Where(assignment => assignment.MembershipId == membership.Id && assignment.IsActive)
                .ToListAsync(cancellationToken);
            foreach (var assignment in assignments)
            {
                assignment.IsActive = false;
            }
            var account = await _db.Learners.SingleAsync(candidate => candidate.Id == membership.AccountId, cancellationToken);
            account.AuthorizationVersion++;
            var workspace = await _db.EducatorWorkspaces.SingleAsync(candidate => candidate.Id == workspaceId, cancellationToken);
            workspace.AuthorizationVersion++;
            await _db.SaveChangesAsync(cancellationToken);
            return NoContent();
        }

        [HttpPut("{workspaceId:guid}/courses/{courseId:guid}/instructors/{membershipId:guid}")]
        public async Task<IActionResult> AssignInstructor(
            Guid workspaceId,
            Guid courseId,
            Guid membershipId,
            CancellationToken cancellationToken)
        {
            var actorId = await GetCurrentLearnerIdAsync(_db);
            if (!await CanManageTeamAsync(actorId, workspaceId, cancellationToken))
            {
                return Forbid();
            }
            var courseExists = await _db.Courses.AnyAsync(course =>
                course.Id == courseId && course.WorkspaceId == workspaceId,
                cancellationToken);
            var membership = await _db.WorkspaceMemberships.SingleOrDefaultAsync(candidate =>
                candidate.Id == membershipId
                && candidate.WorkspaceId == workspaceId
                && candidate.State == WorkspaceMembershipState.Active,
                cancellationToken);
            if (!courseExists || membership == null)
            {
                return NotFound();
            }

            var assignment = await _db.CourseInstructorAssignments.SingleOrDefaultAsync(candidate =>
                candidate.CourseId == courseId && candidate.MembershipId == membershipId,
                cancellationToken);
            if (assignment == null)
            {
                assignment = new CourseInstructorAssignment
                {
                    CourseId = courseId,
                    MembershipId = membershipId,
                    AssignedByAccountId = actorId,
                    AssignedAt = UtcNow()
                };
                _db.Add(assignment);
            }
            assignment.IsActive = true;
            await _db.SaveChangesAsync(cancellationToken);
            return Ok(assignment);
        }

        private async Task<bool> CanManageTeamAsync(Guid accountId, Guid workspaceId, CancellationToken cancellationToken) =>
            await _authorization.CanManageWorkspaceAsync(accountId, workspaceId, cancellationToken)
            && await _db.EducatorWorkspaces.AnyAsync(workspace => workspace.Id == workspaceId
                && workspace.Type == EducatorWorkspaceType.Organization && workspace.Status == EducatorWorkspaceStatus.Verified, cancellationToken);

        private async Task<bool> CanReviewAsync(Guid accountId, CancellationToken cancellationToken) =>
            await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.PlatformReviewer, cancellationToken)
            || await _authorization.HasAccountRoleAsync(accountId, AccountRoleKind.PlatformAdmin, cancellationToken);

        private DateTime UtcNow() => _timeProvider.GetUtcNow().UtcDateTime;

        private static bool ValidJsonArray(string value)
        {
            try
            {
                using var json = JsonDocument.Parse(value);
                return json.RootElement.ValueKind == JsonValueKind.Array;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryHashToken(string token, out byte[] hash)
        {
            try
            {
                var raw = WebEncoders.Base64UrlDecode(token);
                if (raw.Length != 32)
                {
                    hash = [];
                    return false;
                }
                hash = SHA256.HashData(raw);
                return true;
            }
            catch (FormatException)
            {
                hash = [];
                return false;
            }
        }

        private static string Slug(string value, Guid id)
        {
            var normalized = SlugCharacters().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
            if (string.IsNullOrWhiteSpace(normalized))
            {
                normalized = "educator";
            }
            normalized = normalized[..Math.Min(normalized.Length, 80)];
            return $"{normalized}-{id:N}"[..Math.Min(normalized.Length + 9, 100)];
        }

        [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
        private static partial Regex SlugCharacters();
    }
}
