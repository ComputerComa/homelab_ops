using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace HomelabOps.Incidents;

public sealed class AgentAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AgentTokens tokens, IServiceProvider services) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IncidentAgent";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var actor = await tokens.AuthenticateAsync(header["Bearer ".Length..], Context.RequestAborted);
        if (actor is null)
            return AuthenticateResult.Fail("Invalid agent credential.");

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, actor)], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var oauth = services.GetService<HomelabOps.OAuth.McpOAuth>();
        Response.Headers.WWWAuthenticate = oauth is null ? "Bearer" :
            $"Bearer resource_metadata=\"{new Uri(oauth.Issuer, "/.well-known/oauth-protected-resource/mcp")}\"";
        return base.HandleChallengeAsync(properties);
    }
}
