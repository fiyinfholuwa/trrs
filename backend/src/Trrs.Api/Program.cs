using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Trrs.Api.Data;
using Trrs.Api.Endpoints;
using Trrs.Api.Services;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    o.SerializerOptions.PropertyNameCaseInsensitive = true;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
});

// Dataset uploads can be a few hundred MB of CSV.
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = DatasetEndpoints.MaxUploadBytes);

builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton<BulkWriter>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<DatasetService>();
builder.Services.AddSingleton<RunService>();
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<JobQueue>());
builder.Services.AddHostedService<KeepAwake>();

builder.Services.AddAuthentication(TokenAuthHandler.Scheme)
    .AddScheme<AuthenticationSchemeOptions, TokenAuthHandler>(TokenAuthHandler.Scheme, _ => { });
builder.Services.AddAuthorization(o =>
{
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    o.AddPolicy(Roles.CanRun, p => p.RequireRole(Roles.Admin, Roles.Analyst));
    o.AddPolicy(Roles.CanAdmin, p => p.RequireRole(Roles.Admin));
});

var origins = builder.Configuration.GetSection("Trrs:CorsOrigins").Get<string[]>() ?? new[] { "http://localhost:3000" };
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

// Bad input (ArgumentException) becomes 400 with a readable message; anything else is 500.
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (ex is MySqlConnector.MySqlException { ErrorCode: MySqlConnector.MySqlErrorCode.UnableToConnectToHost } || (ex is MySqlConnector.MySqlException && !DbStatus.Ready))
    {
        ctx.Response.StatusCode = 503;
        await ctx.Response.WriteAsJsonAsync(new { error = "The database is unavailable: " + SchemaInitializer.Describe(ex) });
        return;
    }
    bool bad = ex is ArgumentException or FormatException or System.Text.Json.JsonException or InvalidOperationException { Source: "System.Text.Json" };
    ctx.Response.StatusCode = bad ? 400 : 500;
    await ctx.Response.WriteAsJsonAsync(new { error = bad ? ex!.Message : "Internal server error", detail = !bad && app.Environment.IsDevelopment() ? ex?.ToString() : null });
}));
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

SchemaInitializer.StartWithRetry(app.Services.GetRequiredService<Db>(), app.Logger, app.Configuration, app.Lifetime.ApplicationStopping);

// Always answers, so the host's health check passes while the database is unreachable; the body says what is wrong.
app.MapGet("/api/health", async (Db db) =>
{
    try
    {
        var version = await db.ScalarAsync<string>("SELECT VERSION()");
        return Results.Ok(new { status = DbStatus.Ready ? "ok" : "starting", database = version, error = DbStatus.LastError });
    }
    catch (Exception ex)
    {
        return Results.Ok(new { status = "database_unavailable", database = (string?)null, error = SchemaInitializer.Describe(ex) });
    }
}).AllowAnonymous();
app.MapAuthEndpoints();
app.MapMetaEndpoints();
app.MapDatasetEndpoints();
app.MapRunEndpoints();
app.MapExceptionEndpoints();
app.MapRuleEndpoints();
app.MapDashboardEndpoints();

app.Run();
