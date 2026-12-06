using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using HomelabOps.Approvals;
using HomelabOps.Components;
using HomelabOps.Components.Account;
using HomelabOps.Data;
using HomelabOps.Incidents;
using Microsoft.AspNetCore.Authentication;
using ModelContextProtocol.AspNetCore;
using Radzen;
using HomelabOps.OAuth;
using OpenIddict.Validation.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var oauth = McpOAuth.Configure(builder);

builder.Services.AddRadzenComponents();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IncidentJournal>();
builder.Services.AddSingleton<IncidentActorNames>();
builder.Services.AddSingleton<AgentTokens>();
builder.Services.AddSingleton<SshRoutes>();
builder.Services.AddSingleton<ApprovalQueue>();
builder.Services.AddHostedService<SshApprovalWorker>();
builder.Services.AddSingleton<ApprovalDevices>();
builder.Services.AddHttpClient("ApprovalPush", client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHostedService<ApprovalPushWorker>();
builder.Services.AddHttpClient("ApprovalTelegram", client => client.Timeout = TimeSpan.FromSeconds(10))
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<ApprovalTelegramSettings>();
builder.Services.AddHostedService<ApprovalTelegramWorker>();
builder.Services.AddSingleton<ApprovalCallbacks>();
builder.Services.AddHttpClient("ApprovalCallback", client => client.Timeout = TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    });
builder.Services.AddHostedService<ApprovalCallbackWorker>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<IncidentTools>()
    .WithTools<ApprovalTools>();
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, AgentAuthentication>(AgentAuthentication.SchemeName, _ => { });
if (oauth is not null)
{
    builder.Services.AddAuthentication().AddPolicyScheme(McpOAuth.Scheme, "LabOps MCP", options =>
        options.ForwardDefaultSelector = context =>
            context.Request.IsHttps &&
            context.Request.Headers.Authorization.ToString().StartsWith("Bearer eyJ", StringComparison.OrdinalIgnoreCase)
                ? OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme : AgentAuthentication.SchemeName);
}
builder.Services.AddAuthorization(options =>
    options.AddPolicy("IncidentAgent", policy => policy.AddAuthenticationSchemes(oauth is null ? AgentAuthentication.SchemeName : McpOAuth.Scheme)
        .RequireAuthenticatedUser()));
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString).UseOpenIddict());
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddScoped<OperatorSetup>();
builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

var app = builder.Build();

if (oauth is not null)
    app.UseForwardedHeaders();

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    await app.Services.GetRequiredService<AgentTokens>().ImportConfiguredTokensAsync(app.Configuration);

}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseWhen(context => !context.Request.Path.StartsWithSegments("/mcp") &&
    !context.Request.Path.StartsWithSegments("/oauth") && !context.Request.Path.StartsWithSegments("/.well-known") &&
    !context.Request.Path.StartsWithSegments("/api"), branch =>
    branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
if (oauth is null)
    app.UseHttpsRedirection();
else
{
    app.UseRouting();
    app.UseAuthentication();
    app.UseAuthorization();
    app.UseRateLimiter();
    oauth.Map(app);
}

app.UseAntiforgery();

app.MapMcp("/mcp").RequireAuthorization("IncidentAgent");
app.MapMobileApprovals();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();

app.Run();
