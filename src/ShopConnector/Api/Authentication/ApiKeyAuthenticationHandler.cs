using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace ShopConnector.Api.Authentication;

/// <summary>Settings of the <see cref="ApiKeyAuthenticationHandler"/> scheme.</summary>
internal sealed class ApiKeyAuthenticationOptions : AuthenticationSchemeOptions
{
    /// <summary>The configured keys, each kept only as the SHA-256 hash of the key.</summary>
    public IReadOnlyList<(byte[] Hash, ConnectorKey Key)> Keys { get; private set; } = [];

    public void SetKeys(IEnumerable<ConnectorKey> keys) => Keys = [.. keys.Select(key => (Hash(key.Key), key))];

    public static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}

/// <summary>
/// API keys sent as <c>Authorization: Bearer &lt;key&gt;</c>, through the standard ASP.NET Core authentication
/// pipeline (research R9). The principal is named after the key and carries one <c>scope</c> claim per scope; the
/// authorization policies named after the scopes decide what it may call. Failures stay 401 with
/// <c>WWW-Authenticate: Bearer</c>. Moving to tokens later (JWT bearer with the same scope claim) replaces this
/// scheme's registration and nothing else.
/// </summary>
internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyAuthenticationOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<ApiKeyAuthenticationOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";

    /// <summary>The claim type of each scope a key holds.</summary>
    public const string ScopeClaim = "scope";

    private const string BearerPrefix = "Bearer ";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (header is null || !header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // No credentials for this scheme; the authorization policy answers 401.
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var key = Find(ApiKeyAuthenticationOptions.Hash(header[BearerPrefix.Length..].Trim()));
        if (key is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, key.Name), .. key.Scopes.Select(scope => new Claim(ScopeClaim, scope))], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties) =>
        await Problems.WriteUnauthorizedAsync(Context);

    // The policies carry the scopes' names, so the endpoint's policy says which scope was missing.
    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        var scope = Context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(data => data.Policy)
            .LastOrDefault(policy => policy is not null && Authentication.Scopes.All.Contains(policy));
        await Problems.WriteForbiddenAsync(Context, scope);
    }

    // Hashes have the same length, and every configured key is compared, so the time taken tells nothing about the keys.
    private ConnectorKey? Find(byte[] given)
    {
        ConnectorKey? found = null;
        foreach (var (hash, key) in Options.Keys)
        {
            if (CryptographicOperations.FixedTimeEquals(given, hash))
            {
                found = key;
            }
        }
        return found;
    }
}
