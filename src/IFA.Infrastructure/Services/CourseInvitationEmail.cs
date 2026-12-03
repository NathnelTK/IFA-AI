using System.Net;
using System.Net.Mail;
using System.Text.Json;
using IFA.Application.Common.Interfaces;
using IFA.Domain.Entities;
using IFA.Infrastructure.Configuration;
using Microsoft.EntityFrameworkCore;

namespace IFA.Infrastructure.Services;

internal static class CourseInvitationEmail
{
    internal const string MessageType = "course.invitation.email";

    internal static string? DeliveryOrigin(EmailOptions mail, AuthOptions auth)
    {
        var host = auth.AppHosts.FirstOrDefault();
        if (!string.Equals(mail.DeliveryMode, "Resend", StringComparison.OrdinalIgnoreCase) ||
            mail.ApiKey.Trim().Length < 16 || !MailAddress.TryCreate(mail.From, out _) ||
            !Uri.TryCreate(mail.ApiUrl, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https" ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            Uri.CheckHostName(host) != UriHostNameType.Dns ||
            !Convert.TryFromBase64String(auth.DataProtectionKey, stackalloc byte[32], out var keySize) || keySize != 32)
            return null;
        // AuthBaseUrl may be an auth-only host. Never build a credential link from the request Host.
        return $"https://{host}";
    }

    internal static async Task DeliverAsync(IApplicationDbContext db, OutboxMessage message, ITransactionalEmailService mail,
        IApplicationSecretProtector protector, EmailOptions emailOptions, AuthOptions authOptions, CancellationToken ct)
    {
        var invite = await db.CourseShareInvites.AsNoTracking().Include(i => i.Course)
            .SingleOrDefaultAsync(i => i.Id == message.AggregateId, ct);
        if (invite?.Course == null || invite.RecipientEmail == null || invite.IsAccepted || !invite.Course.IsPublished ||
            invite.Course.IsArchived || invite.CreatedAt.AddDays(7) <= DateTime.UtcNow ||
            !await CourseAccess.CanIssueInvitationAsync(db, invite.Course, invite.SenderLearnerId, ct)) return;

        var origin = DeliveryOrigin(emailOptions, authOptions) ?? throw new InvalidOperationException("Secure course invitation email is not configured.");
        var token = protector.Unprotect(JsonSerializer.Deserialize<string>(message.PayloadJson)
            ?? throw new InvalidOperationException("Missing protected invitation."));
        if (CourseSharingService.Digest(token) != invite.ShareCode) throw new InvalidOperationException("Invalid protected invitation.");
        var link = origin + CourseSharingService.InvitePath(token);
        var instructions = $"Sign in with this verified email address to view the course and redeem your invitation by {invite.CreatedAt.AddDays(7):u}.";
        await mail.SendAsync(new TransactionalEmail(invite.RecipientEmail, "Your private course invitation on Witforge",
            $"{instructions}\n\n{link}", $"<p>{instructions}</p><p><a href=\"{WebUtility.HtmlEncode(link)}\">View your invitation</a></p>",
            message.DeduplicationKey), ct);
    }
}
