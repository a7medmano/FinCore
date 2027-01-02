using FinCore.Api.Application;
using FinCore.Api.Common;
using FinCore.Api.Endpoints;
using FinCore.Infrastructure.Persistence;
using FinCore.Infrastructure.Security;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Cross-cutting services
// ---------------------------------------------------------------------------

// Every error leaves as RFC 7807 with a stable `code` and the request's traceId.
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        var http = context.HttpContext;
        context.ProblemDetails.Instance ??= http.Request.Path;
        context.ProblemDetails.Extensions["traceId"] = http.TraceIdentifier;

        if (http.Items.TryGetValue(ProblemCodes.ItemKey, out object? value) && value is string code)
        {
            context.ProblemDetails.Extensions["code"] = code;
        }
    };
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Enums travel as strings in both directions: the contract says "Credit", not 1.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.AddOpenApi("v1");
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddApiRateLimiting(builder.Configuration);
builder.Services.AddSpaCors(builder.Configuration);

builder.Services.Configure<LedgerOptions>(builder.Configuration.GetSection(LedgerOptions.SectionName));
builder.Services.Configure<WebhookOptions>(builder.Configuration.GetSection(WebhookOptions.SectionName));

// Deliveries go through one named client so a test can swap its handler, and so the two rules
// that matter for webhooks live in one place: no redirects, and a timeout that cannot hold a
// delivery slot forever.
builder.Services
    .AddHttpClient(WebhookHttp.ClientName, client =>
    {
        client.Timeout = TimeSpan.FromSeconds(Math.Max(1, builder.Configuration.GetValue("Webhooks:TimeoutSeconds", 10)));
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "FinCore-Webhooks/1.0");
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Registered as the concrete type as well as a hosted service: the loop is the same object, so a
// test or an operator can call one round without starting a second dispatcher.
builder.Services.AddSingleton<WebhookDispatcher>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<WebhookDispatcher>());

// Application services (one per use case) and the token issuer.
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<LedgerService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<WebhookService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<TokenService>();

builder.Services
    .AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", HealthStatus.Unhealthy, tags: ["ready"]);

// The rate limiter partitions on the client address. Behind a reverse proxy every request
// arrives from the proxy, so the real address has to be restored from X-Forwarded-For - but
// only for proxies we name. With no configured proxy the header is ignored, which is the safe
// default: a client cannot spoof its own address to escape the limiter.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();

    foreach (string proxy in builder.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [])
    {
        if (System.Net.IPAddress.TryParse(proxy, out var address))
        {
            options.KnownProxies.Add(address);
        }
    }
});

var app = builder.Build();

// ---------------------------------------------------------------------------
// Pipeline (order matters: correlation id first so errors and logs carry it)
// ---------------------------------------------------------------------------
// First in the pipeline: everything after it, including the rate limiter, sees the real client.
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// Someone who lands on the bare host - from the README, the portfolio, or a link pasted into a
// chat - should see what this is and where the reference lives, not a 404 with an empty body.
// The page is a static file in wwwroot, and it is served before the rate limiter on purpose: a
// page hit is not API traffic, and a few visitors arriving together should not get a 429.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseCors(CorsPolicies.Spa);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// ---------------------------------------------------------------------------
// Endpoints
// ---------------------------------------------------------------------------
app.MapAuthEndpoints();
app.MapLedgerEndpoints();
app.MapAdminEndpoints();
app.MapWebhookEndpoints();
app.MapHealthEndpoints();
app.MapOpenApi();

// Human-readable API reference generated from the OpenAPI document. Served in every
// environment on purpose: this is a public demo API, and a reviewer who lands on the host
// should be able to read and try the endpoints without cloning anything. The document is
// already public at /openapi/v1.json, so the UI exposes nothing new.
app.MapScalarApiReference();

// Migrate and seed on startup when the environment asks for it (docker compose does).
using (var scope = app.Services.CreateScope())
{
    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    await seeder.RunAsync();
}

app.Run();

/// <summary>Entry point marker used by the integration test host (WebApplicationFactory).</summary>
public partial class Program;
