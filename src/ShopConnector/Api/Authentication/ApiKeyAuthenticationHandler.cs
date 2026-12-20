using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace ShopConnector.Api.Authentication;

/// <summary>Settings of the <see cref="ApiKeyAuthenticationHandler"/> scheme.</summary>
internal sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>The key consumers send as a bearer token.</summary>
    public string ApiKey { get; set; } = "";
}

/// <summary>
/// One shared API key, sent as <c>Authorization: Bearer &lt;key&gt;</c>, through the standard ASP.NET Core
/// authentication pipeline (research R4). Moving to tokens later (JWT bearer) replaces this scheme's registration and
/// nothing else: endpoints rely only on the fallback authorization policy, and failures stay 401 with
/// <c>WWW-Authenticate: Bearer</c>.
/// </summary>
internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    /// <summary>The one identity behind the shared key; per-consumer keys would give each consumer its own.</summary>
    private const string ConsumerName = "connector-consumer";

    private const string BearerPrefix = "Bearer ";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // No credentials for this scheme; the authorization policy answers 401.
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (!KeysMatch(header[BearerPrefix.Length..].Trim(), Options.ApiKey))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, ConsumerName)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties) =>
        await Problems.WriteUnauthorizedAsync(Context);

    // Hashing first gives both sides the same length, so the comparison time tells nothing about the key.
    private static bool KeysMatch(string given, string expected) =>
        expected.Length > 0
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
