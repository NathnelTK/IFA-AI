using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.Application.Common.Interfaces;
using IFA.Application.Courses.Commands;
using IFA.Application.Courses.Services;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using IFA.Infrastructure.Workers;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace IFA.Infrastructure.Services
{
    public sealed class CourseSharingService(IApplicationDbContext context, IApplicationSecretProtector protector,
        IOptions<EmailOptions> email, IOptions<AuthOptions> auth, IOptions<FeatureOptions> features,
        IOptions<WorkerOptions> workers) : ICourseSharingService
    {
        internal const string DigestPrefix = "sha256:";
        internal static string Digest(string token) => DigestPrefix + Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        internal static string InvitePath(string token) => $"/courses/join/invitation#{token}";

        public async Task<ShareCourseResult> ShareCourseAsync(ShareCourseCommand command, CancellationToken cancellationToken = default)
        {
            var access = await CourseAccess.GetAsync(context, command.CourseId, command.SharedByLearnerId, cancellationToken);
            access.RequireContent();
            if (!access.Course.IsPublished || access.Course.IsArchived)
                throw new CourseAccessException(409, "Publish this course before creating learner invitations.");

            string? recipient = null;
            if (CourseAccess.RequiresInvitation(access.Course))
            {
                if (!access.IsOwner || !await CourseAccess.CanIssueInvitationAsync(context, access.Course, command.SharedByLearnerId, cancellationToken))
                    throw new CourseAccessException(403, "Only a course manager can invite learners to this course.");
                recipient = command.RecipientEmail?.Trim().ToLowerInvariant();
                if (recipient is not { Length: > 0 and <= 256 } || command.RecipientEmail!.Any(char.IsControl) ||
                    !MailAddress.TryCreate(recipient, out var address) || address.Address != recipient || !recipient.Contains('@'))
                    throw new CourseAccessException(400, "Enter one valid recipient email address for this invitation.");
            }
            else if (command.RecipientEmail != null)
                throw new CourseAccessException(409, "Recipient-only invitations require a private or invite-only course.");

            var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            var shareInvite = new CourseShareInvite
            {
                Id = Guid.NewGuid(),
                CourseId = command.CourseId,
                SenderLearnerId = command.SharedByLearnerId,
                ShareCode = Digest(token),
                RecipientEmail = recipient,
                IsAccepted = false,
                CreatedAt = DateTime.UtcNow
            };

            context.Add(shareInvite);
            var queueEmail = recipient != null && features.Value.DurableOutbox && workers.Value.Outbox.Enabled &&
                CourseInvitationEmail.DeliveryOrigin(email.Value, auth.Value) != null;
            if (queueEmail)
                context.Add(new OutboxMessage
                {
                    Type = CourseInvitationEmail.MessageType,
                    AggregateType = nameof(CourseShareInvite), AggregateId = shareInvite.Id,
                    DeduplicationKey = $"course-invite:{shareInvite.Id}",
                    PayloadJson = JsonSerializer.Serialize(protector.Protect(token)),
                    ActorLearnerId = command.SharedByLearnerId, OccurredAt = shareInvite.CreatedAt, AvailableAt = shareInvite.CreatedAt
                });
            await context.SaveChangesAsync(cancellationToken);

            return new ShareCourseResult
            {
                ShareUrl = queueEmail ? null : recipient != null ? InvitePath(token) : $"/courses/join/share#{token}",
                ShareCode = recipient == null ? token : null,
                EmailQueued = queueEmail,
                ExpiresAt = shareInvite.CreatedAt.AddDays(7)
            };
        }

        public async Task<bool> EnrollViaShareCodeAsync(
            string shareCode,
            Guid learnerId,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var (course, invite) = await CourseAccess.ResolveShareAsync(context, shareCode, cancellationToken, learnerId);
                await CourseAccess.EnrollAsync(context, course.Id, learnerId, invite?.Id, cancellationToken);
                return true;
            }
            catch (CourseAccessException ex) when (ex.StatusCode == 404)
            {
                return false;
            }
        }
    }
}
