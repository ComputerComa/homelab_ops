using Microsoft.AspNetCore;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using HomelabOps.Data;
using HomelabOps.Incidents;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace HomelabOps.OAuth;

public sealed class McpOAuth
{
    public const string Scheme = "McpCredential";
    private const string Scope = "mcp";

    public Uri Issuer { get; }
    public Uri Resource { get; }
    public string JunctioOrigin { get; }

    private McpOAuth(Uri issuer, string junctioOrigin)
    {
        Issuer = issuer;
        Resource = new Uri(issuer, "/mcp");
        JunctioOrigin = junctioOrigin;
    }

    public static McpOAuth? Configure(WebApplicationBuilder builder)
    {
        var configuration = builder.Configuration.GetSection("McpOAuth");
        if (string.IsNullOrWhiteSpace(configuration["Issuer"]))
            return null;

        var issuer = HttpsOrigin(configuration["Issuer"]);
        var junctio = HttpsOrigin(configuration["JunctioOrigin"]);
        var oauth = new McpOAuth(issuer, junctio.GetLeftPart(UriPartial.Authority));
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            configuration["CertificatePath"]!, configuration["CertificatePassword"],
            X509KeyStorageFlags.EphemeralKeySet);

        builder.Services.AddSingleton(oauth);
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Add(IPAddress.Parse(configuration["TrustedProxy"]!));
        });
        builder.Services.AddRateLimiter(options =>
            options.AddPolicy("OAuthRegistration", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })));
        builder.Services.AddOpenIddict()
            .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<ApplicationDbContext>())
            .AddServer(options =>
            {
                options.SetIssuer(issuer);
                options.SetAuthorizationEndpointUris("/oauth/authorize");
                options.SetTokenEndpointUris("/oauth/token");
                options.RegisterScopes(Scope);
                options.RegisterResources(oauth.Resource.AbsoluteUri);
                options.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().RequireProofKeyForCodeExchange();
                options.Configure(options => options.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                options.AddSigningCertificate(certificate).AddEncryptionCertificate(certificate);
                options.DisableAccessTokenEncryption();
                options.SetAccessTokenLifetime(TimeSpan.FromMinutes(10));
                options.SetRefreshTokenLifetime(TimeSpan.FromDays(30));
                options.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough();
                options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler =>
                    handler.UseInlineHandler(context =>
                    {
                        context.TokenEndpointAuthenticationMethods.Add("none");
                        context.Metadata["registration_endpoint"] = new Uri(issuer, "/oauth/register").AbsoluteUri;
                        return default;
                    }));
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.AddAudiences(oauth.Resource.AbsoluteUri);
                options.EnableTokenEntryValidation();
                options.UseAspNetCore();
            });
        return oauth;
    }

    public void Map(WebApplication app)
    {
        app.MapGet("/.well-known/oauth-protected-resource", Metadata);
        app.MapGet("/.well-known/oauth-protected-resource/mcp", Metadata);
        app.MapPost("/oauth/register", RegisterAsync).RequireRateLimiting("OAuthRegistration");
        app.MapMethods("/oauth/authorize", ["GET", "POST"], AuthorizeAsync);
        app.MapPost("/oauth/token", ExchangeAsync);
    }

    private IResult Metadata() => Results.Json(new
    {
        resource = Resource.AbsoluteUri,
        authorization_servers = new[] { Issuer.AbsoluteUri },
        scopes_supported = new[] { Scope }
    });

    private async Task<IResult> RegisterAsync(HttpContext context, Registration input,
        IOpenIddictApplicationManager applications)
    {
        var redirects = input.RedirectUris;
        if (!context.Request.IsHttps || redirects is not [var redirect] || !AllowedRedirect(redirect) ||
            input.TokenEndpointAuthMethod is not (null or "none") ||
            input.GrantTypes?.Any(grant => grant is not ("authorization_code" or "refresh_token")) == true ||
            input.ResponseTypes?.Any(response => response != "code") == true)
        {
            return Results.BadRequest(new { error = "invalid_client_metadata" });
        }

        var id = "junctio-" + Guid.NewGuid().ToString("N");
        var registration = new OpenIddictApplicationDescriptor
        {
            ClientId = id,
            ClientType = ClientTypes.Public,
            DisplayName = "Junctio",
            RedirectUris = { new Uri(redirect) },
            Permissions =
            {
                Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + Scope,
                Permissions.Prefixes.Resource + Resource.AbsoluteUri
            }
        };
        await applications.CreateAsync(registration, context.RequestAborted);
        return Results.Json(new
        {
            client_id = id, redirect_uris = redirects, client_name = "Junctio",
            token_endpoint_auth_method = "none", grant_types = new[] { "authorization_code", "refresh_token" },
            response_types = new[] { "code" }
        }, statusCode: StatusCodes.Status201Created);
    }

    private bool AllowedRedirect(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.GetLeftPart(UriPartial.Authority) == JunctioOrigin &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
        uri.AbsolutePath.StartsWith("/oauth/upstream/callback/", StringComparison.Ordinal) &&
        Guid.TryParseExact(uri.AbsolutePath["/oauth/upstream/callback/".Length..], "D", out _);

    private async Task<IResult> AuthorizeAsync(HttpContext context, IAntiforgery antiforgery,
        UserManager<ApplicationUser> users)
    {
        var request = context.GetOpenIddictServerRequest()!;
        var identitySession = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var user = identitySession.Principal is { } session ? await users.GetUserAsync(session) : null;
        if (user is null)
        {
            if (!HttpMethods.IsGet(context.Request.Method))
                return Reject(Errors.AccessDenied);
            return Results.Challenge(new AuthenticationProperties
            {
                RedirectUri = context.Request.PathBase + context.Request.Path + context.Request.QueryString
            }, [IdentityConstants.ApplicationScheme]);
        }

        if (HttpMethods.IsGet(context.Request.Method))
        {
            var csrf = antiforgery.GetAndStoreTokens(context);
            var fields = context.Request.Query.SelectMany(values => values.Value.Select(value =>
                Hidden(values.Key, value ?? "")));
            return Results.Content(
                "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Authorize Junctio</title>" +
                "<main><h1>Allow Junctio to access LabOps?</h1>" +
                "<p>Junctio can use the LabOps MCP tools under your account and renew its access.</p>" +
                "<form method=\"post\" action=\"/oauth/authorize\">" + string.Concat(fields) +
                Hidden(csrf.FormFieldName, csrf.RequestToken!) +
                "<button name=\"decision\" value=\"grant\">Allow</button> " +
                "<button name=\"decision\" value=\"deny\">Deny</button></form></main></html>",
                "text/html; charset=utf-8");
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest();
        }

        var form = await context.Request.ReadFormAsync();
        if (form["decision"] != "grant")
            return Reject(Errors.AccessDenied);

        var identity = new ClaimsIdentity(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, user.Id);
        identity.SetClaim(ClaimTypes.Name, $"oauth:{user.Id}:{request.ClientId}");
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(Scope, Scopes.OfflineAccess);
        principal.SetResources(Resource.AbsoluteUri);
        principal.SetDestinations(claim => claim.Type == ClaimTypes.Name ? [Destinations.AccessToken] : []);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> ExchangeAsync(HttpContext context, UserManager<ApplicationUser> users)
    {
        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (result.Principal is not { } principal || principal.GetClaim(Claims.Subject) is not { } id ||
            await users.FindByIdAsync(id) is not { EmailConfirmed: true } user || await users.IsLockedOutAsync(user))
            return Reject(Errors.InvalidGrant);
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IResult Reject(string error) => Results.Forbid(new AuthenticationProperties(new Dictionary<string, string?>
    {
        [OpenIddictServerAspNetCoreConstants.Properties.Error] = error
    }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    private static string Hidden(string name, string value) =>
        $"<input type=\"hidden\" name=\"{HtmlEncoder.Default.Encode(name)}\" value=\"{HtmlEncoder.Default.Encode(value)}\">";

    private static Uri HttpsOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.PathAndQuery == "/" && uri.Fragment == "" && uri.UserInfo == ""
            ? uri : throw new InvalidOperationException("OAuth issuer and Junctio origin must be HTTPS origins.");

    private sealed record Registration(
        [property: System.Text.Json.Serialization.JsonPropertyName("redirect_uris")] string[]? RedirectUris,
        [property: System.Text.Json.Serialization.JsonPropertyName("grant_types")] string[]? GrantTypes,
        [property: System.Text.Json.Serialization.JsonPropertyName("response_types")] string[]? ResponseTypes,
        [property: System.Text.Json.Serialization.JsonPropertyName("token_endpoint_auth_method")] string? TokenEndpointAuthMethod);
}
