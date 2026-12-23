using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Data.Sqlite;
using Recs.Api.Endpoints;
using Recs.Application.Common.Interfaces;
using Recs.Application.Models;
using Recs.Application.Services;
using Recs.Domain.Enums;
using Recs.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

var resolvedConnectionString = ResolveDatabaseConnectionString(
    builder.Configuration.GetConnectionString("DefaultConnection") ?? DependencyInjection.DefaultConnectionString,
    builder.Environment.ContentRootPath);
builder.Configuration["ConnectionStrings:DefaultConnection"] = resolvedConnectionString;

builder.Services.AddInfrastructure(builder.Configuration);
var hybridOptions = new HybridScoringOptions();
builder.Configuration.GetSection(HybridScoringOptions.SectionName).Bind(hybridOptions);
builder.Services.AddSingleton(hybridOptions);

var authOptions = new AuthOptions();
builder.Configuration.GetSection(AuthOptions.SectionName).Bind(authOptions);
builder.Services.AddSingleton(authOptions);

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "recs_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromDays(authOptions.SessionDays > 0 ? authOptions.SessionDays : 14);
        options.Events = new CookieAuthenticationEvents
        {
            OnRedirectToLogin = ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return ctx.Response.WriteAsJsonAsync(new { error = "Authentication required." });
            },
            OnRedirectToAccessDenied = ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return ctx.Response.WriteAsJsonAsync(new { error = "You do not have permission to perform this action." });
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("OrganiserOrAdmin", policy =>
        policy.RequireRole(nameof(UserRole.Organiser), nameof(UserRole.Admin)));
    options.AddPolicy("AdminOnly", policy =>
        policy.RequireRole(nameof(UserRole.Admin)));
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPopularityCache, InMemoryPopularityCache>();
builder.Services.AddScoped<IPredictionService, PredictionService>();

var modelPath = builder.Configuration["ModelPath"];
if (!string.IsNullOrWhiteSpace(modelPath) && !Path.IsPathRooted(modelPath))
{
    // ContentRootPath is the API project directory in dev (C:\dev\recs\src\Recs.Api).
    // The trained model lives at the repository root's data/ folder.
    var relativeToApi = Path.GetFullPath(modelPath, builder.Environment.ContentRootPath);
    modelPath = File.Exists(relativeToApi)
        ? relativeToApi
        : Path.GetFullPath(modelPath, Path.Combine(builder.Environment.ContentRootPath, "..", ".."));
}
builder.Services.AddSingleton<IRatingScorer>(sp => new Recs.ML.RatingScorer(modelPath));

builder.Services.AddScoped<Recs.ML.ColdStart.PopularityFallthroughProvider>();
builder.Services.AddScoped<Recs.ML.ColdStart.ContentBasedProvider>();
builder.Services.AddScoped<IRecommendationProvider, Recs.ML.ColdStart.CompositeColdStartProvider>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (app.Environment.IsDevelopment())
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        }
    }
});
app.UseAuthentication();
app.UseAuthorization();

app.MapHealth();
app.MapAuth();
app.MapWeather();
app.MapRecommendations();
app.MapItems();
app.MapRatings();
app.MapUsers();
app.MapEvents();

app.Run();

static string ResolveDatabaseConnectionString(string connectionString, string contentRootPath)
{
    var csb = new SqliteConnectionStringBuilder(connectionString);
    if (string.IsNullOrWhiteSpace(csb.DataSource) ||
        csb.DataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) ||
        Path.IsPathRooted(csb.DataSource))
    {
        return connectionString;
    }

    var repoRoot = Path.GetFullPath(Path.Combine(contentRootPath, "..", ".."));
    var relativeToRepoRoot = Path.GetFullPath(csb.DataSource, repoRoot);
    var relativeToApi = Path.GetFullPath(csb.DataSource, contentRootPath);

    if (File.Exists(relativeToRepoRoot) || File.Exists(Path.Combine(repoRoot, "Recs.slnx")))
    {
        csb.DataSource = relativeToRepoRoot;
    }
    else
    {
        csb.DataSource = relativeToApi;
    }

    return csb.ToString();
}

public partial class Program {}
