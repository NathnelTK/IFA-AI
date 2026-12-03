using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using IFA.API.Authentication;
using IFA.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace IFA.API.Controllers;

public partial class AuthController
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class GoogleStartRequest
    {
        [Required, RegularExpression("^(SignIn|Learner|Educator)$")] public string Intent { get; set; } = string.Empty;
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class GoogleFinishRequest
    {
        [Required, StringLength(2048)] public string Ticket { get; set; } = string.Empty;
        [Required, StringLength(128)] public string State { get; set; } = string.Empty;
        [Required, StringLength(4096)] public string Code { get; set; } = string.Empty;
    }

    private bool GoogleAvailable(GoogleSignIn google) => _features.OpaqueSessions && google.Callback is Uri callback
        && HttpContext.Items[OpaqueBffAuthenticationHandler.VerifiedBffItem] is true
        && Request.Headers[OpaqueBffAuthenticationHandler.SiteHeader].ToString() == "App"
        && callback.Host.Equals(Request.Headers[OpaqueBffAuthenticationHandler.HostHeader].ToString(), StringComparison.OrdinalIgnoreCase)
        && _hostPolicy.IsAllowed(callback.Host, AuthSiteScope.App);

    [HttpGet("providers"), AllowAnonymous, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Providers([FromServices] GoogleSignIn google) =>
        Ok(new { googleOrigin = GoogleAvailable(google) ? google.Callback!.GetLeftPart(UriPartial.Authority) : null });

    // Only the server-side BFF can call this namespace, never the generic browser API proxy.
    [HttpPost("/api/internal/google/start"), AllowAnonymous, EnableRateLimiting("auth-sensitive"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult StartGoogle([FromBody] GoogleStartRequest request, [FromServices] GoogleSignIn google) =>
        GoogleAvailable(google) ? Ok(google.Start(request.Intent)) : NotFound();

    [HttpPost("/api/internal/google/finish"), AllowAnonymous, EnableRateLimiting("auth-sensitive"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> FinishGoogle([FromBody] GoogleFinishRequest request, [FromServices] GoogleSignIn google, CancellationToken ct)
    {
        if (!GoogleAvailable(google)) return NotFound();
        GoogleSignIn.Identity? identity;
        try { identity = await google.RedeemAsync(request.Ticket, request.State, request.Code, ct); }
        catch (SecurityTokenSignatureKeyNotFoundException) { google.RefreshKeys(); identity = null; }
        catch (Exception ex) when (ex is SecurityTokenException or JsonException or ArgumentException or HttpRequestException or InvalidOperationException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { identity = null; }
        if (identity == null) return Unauthorized(new { code = "google_sign_in_failed" });

        var account = await _context.Learners.SingleOrDefaultAsync(a => a.GoogleSubject == identity.Subject, ct);
        if (account == null)
        {
            if (await _context.Learners.AnyAsync(a => a.Email.ToLower() == identity.Email, ct)) return Conflict(new { code = "existing_sign_in_method" });
            if (identity.Intent == "SignIn") return NotFound(new { code = "register_first" });
            var now = UtcNow();
            account = new Learner
            {
                GoogleSubject = identity.Subject, Name = identity.Name, Email = identity.Email, CreatedAt = now,
                Role = "Learner", RegistrationIntent = identity.Intent, EmailVerifiedAt = identity.MailboxAuthoritative ? now : null,
                EducatorOnboardingPending = identity.Intent == "Educator" && _features.Workspaces && _features.UnifiedAuthoring
            };
            await _context.ExecuteInTransactionAsync(async () =>
            {
                AddNewAccount(account);
                await _context.SaveChangesAsync(ct);
                if (!account.EmailVerifiedAt.HasValue)
                {
                    var token = await _accountTokens.IssueAsync(account.Id, AccountSecurityTokenPurpose.EmailVerification, TimeSpan.FromHours(24), ct);
                    await QueueSecurityEmailAsync(account, "verify-email", token, ct);
                }
            }, ct);
        }
        if (account.DisabledAt.HasValue || !account.Email.Equals(identity.Email, StringComparison.Ordinal)) return Unauthorized(new { code = "google_sign_in_failed" });
        if (!account.EmailVerifiedAt.HasValue) return StatusCode(403, new { code = "email_verification_required" });
        return await FinishOpaqueLoginAsync(account, (google.Callback!.Host, AuthSiteScope.App), ct);
    }
}
