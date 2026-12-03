using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IFA.Application.Common.Interfaces;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace IFA.API.Authentication;

public sealed class GoogleSignIn(HttpClient http, IConfiguration configuration, IHostEnvironment environment,
    IConfigurationManager<OpenIdConnectConfiguration> metadata, IApplicationSecretProtector protector, TimeProvider time)
{
    public const string Issuer = "https://accounts.google.com";
    private readonly string? _clientId = configuration["Auth:Google:ClientId"];
    private readonly string? _clientSecret = configuration["Auth:Google:ClientSecret"];
    private readonly string? _redirectUri = configuration["Auth:Google:RedirectUri"];

    public Uri? Callback => _clientId?.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) == true && !string.IsNullOrWhiteSpace(_clientSecret)
        && Uri.TryCreate(_redirectUri, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath == "/auth/google/callback"
        && (uri.Scheme == "https" || (environment.IsDevelopment() && uri.Scheme == "http" && uri.IsLoopback)) ? uri : null;

    private sealed record Flow(string Purpose, string? Client, string? Callback, string Intent, string State, string Nonce, string Verifier, long Expires);
    public sealed record StartResult(string AuthorizeUrl, string Ticket, string RedirectUri);
    public sealed record Identity(string Subject, string Email, string Name, bool MailboxAuthoritative, string Intent);

    public StartResult Start(string intent)
    {
        if (Callback == null || intent is not ("SignIn" or "Learner" or "Educator")) throw new InvalidOperationException();
        static string RandomToken() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var flow = new Flow("google-code-v1", _clientId, _redirectUri, intent, RandomToken(), RandomToken(), RandomToken(), time.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds());
        var url = QueryHelpers.AddQueryString(Issuer + "/o/oauth2/v2/auth", new Dictionary<string, string?>
        {
            ["client_id"] = _clientId, ["redirect_uri"] = _redirectUri, ["response_type"] = "code", ["scope"] = "openid email profile",
            ["state"] = flow.State, ["nonce"] = flow.Nonce, ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(flow.Verifier)))
        });
        return new(url, protector.Protect(JsonSerializer.Serialize(flow)), _redirectUri!);
    }

    public async Task<Identity?> RedeemAsync(string ticket, string state, string code, CancellationToken ct)
    {
        if (Callback == null || state.Length != 43 || code.Length is < 1 or > 4096 || ticket.Length is < 1 or > 2048) return null;
        Flow? flow;
        try { flow = JsonSerializer.Deserialize<Flow>(protector.Unprotect(ticket)); }
        catch (Exception ex) when (ex is FormatException or JsonException or CryptographicException or ArgumentException) { return null; }
        if (flow?.Purpose != "google-code-v1" || flow.Client != _clientId || flow.Callback != _redirectUri
            || flow.Expires <= time.GetUtcNow().ToUnixTimeSeconds() || !FixedEquals(flow.State, state)) return null;

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = _clientId!, ["client_secret"] = _clientSecret!,
            ["redirect_uri"] = _redirectUri!, ["code_verifier"] = flow.Verifier, ["code"] = code
        });
        using var response = await http.PostAsync("https://oauth2.googleapis.com/token", form, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var tokens = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if (!tokens.RootElement.TryGetProperty("id_token", out var idToken) || idToken.ValueKind != JsonValueKind.String
            || idToken.GetString() is not { Length: > 0 and <= 16384 } raw) return null;

        var keys = await metadata.GetConfigurationAsync(ct);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(raw, new TokenValidationParameters
        {
            ValidIssuer = Issuer, ValidateIssuer = true, ValidAudience = _clientId, ValidateAudience = true,
            RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = keys.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256], RequireExpirationTime = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1)
        }, out var validated);
        string? Claim(string name) => principal.FindFirst(name)?.Value;
        var subject = Claim("sub");
        var email = Claim("email")?.Trim().ToLowerInvariant();
        if (validated is not JwtSecurityToken jwt || !jwt.Audiences.SequenceEqual([_clientId!])
            || jwt.IssuedAt < DateTimeOffset.FromUnixTimeSeconds(flow.Expires).AddMinutes(-11).UtcDateTime
            || jwt.IssuedAt > time.GetUtcNow().AddMinutes(1).UtcDateTime
            || (Claim("azp") is string authorizedParty && authorizedParty != _clientId)
            || !FixedEquals(flow.Nonce, Claim("nonce")) || !string.Equals(Claim("email_verified"), "true", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(subject) || subject.Length > 255 || string.IsNullOrWhiteSpace(email) || email.Length > 254
            || !new EmailAddressAttribute().IsValid(email)) return null;
        var name = string.IsNullOrWhiteSpace(Claim("name")) ? email.Split('@')[0] : Claim("name")!.Trim();
        // Google may have verified a third-party mailbox years ago. Only Gmail or a hosted Workspace
        // mailbox is authoritative today; all other new accounts must verify through our mail flow.
        var authoritative = email.EndsWith("@gmail.com", StringComparison.Ordinal) || email.EndsWith("@googlemail.com", StringComparison.Ordinal)
            || !string.IsNullOrWhiteSpace(Claim("hd"));
        return new(subject, email, name[..Math.Min(name.Length, 120)], authoritative, flow.Intent);
    }

    public void RefreshKeys() => metadata.RequestRefresh();

    private static bool FixedEquals(string expected, string? actual) => actual != null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
}
