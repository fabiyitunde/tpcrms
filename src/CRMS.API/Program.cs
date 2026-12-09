using System.Text;
using System.Threading.RateLimiting;
using CRMS.API;
using CRMS.API.OpenApi;
using CRMS.Infrastructure;
using Scalar.AspNetCore;
using CRMS.Infrastructure.Identity;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using static CRMS.Infrastructure.Persistence.SeedData;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") 
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// HTTP Context Accessor for IP address capture
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IHttpContextService, HttpContextService>();

// Rate Limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    
    // Global rate limit
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 10
            }));

    // Strict rate limit for authentication endpoints
    options.AddFixedWindowLimiter("auth", limiterOptions =>
    {
        limiterOptions.PermitLimit = 5;
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        limiterOptions.QueueLimit = 0;
    });

    // Moderate rate limit for sensitive operations
    options.AddFixedWindowLimiter("sensitive", limiterOptions =>
    {
        limiterOptions.PermitLimit = 20;
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        limiterOptions.QueueLimit = 5;
    });
});

// JWT Settings
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("JwtSettings"));
var jwtSettings = builder.Configuration.GetSection("JwtSettings").Get<JwtSettings>()!;

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidAudience = jwtSettings.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Secret))
    };
});

builder.Services.AddAuthorization();

// Memory cache for reporting dashboard
builder.Services.AddMemoryCache();

builder.Services.AddInfrastructure(connectionString, builder.Configuration);
builder.Services.AddApplicationServices();

builder.Services.AddControllers();
// The API reference: start-here guide, authentication schemes, summaries and schemas for every
// operation. See OpenApi/CrmsOpenApi.cs.
builder.Services.AddCrmsOpenApi();

// Party-exposure lookup for the portal's Farmer 360 (CRMSQA#4). The limiter and queue are in-memory
// and must be single instances; batch identifiers are never written to the database.
builder.Services.AddSingleton<CRMS.API.PartyExposure.PartyExposureRateLimiter>();
builder.Services.AddSingleton<CRMS.API.PartyExposure.PartyExposureBatchQueue>();
builder.Services.AddHostedService<CRMS.API.PartyExposure.PartyExposureBatchWorker>();

// Customer credit check for third-party consumers (docs/Customer_Credit_Check.md): its own in-memory limiter,
// per consumer and overall, and the worker that runs queued checks and delivers their callbacks.
// Only this host runs the worker.
builder.Services.AddSingleton<CRMS.API.CustomerCheck.CustomerCheckRateLimiter>();

// The RH-SHF portal's calls (CRMS-LR-006 section 9): its own per-consumer limiter and the nonces seen inside the
// replay window. In memory, single instances; both are used only while their switches are on.
builder.Services.AddSingleton<CRMS.API.PortalInbound.PortalInboundRateLimiter>();
// Signed download addresses for the FAC statements and schedules the portal fetches (CRMS-LR-016 §10).
builder.Services.AddCrmsDataProtection();
builder.Services.AddSingleton<CRMS.API.PortalInbound.PortalDocumentLinks>();
builder.Services.AddSingleton<CRMS.Infrastructure.ExternalServices.Rhshf.IPortalNonceStore, CRMS.Infrastructure.ExternalServices.Rhshf.InMemoryPortalNonceStore>();
builder.Services.AddHostedService<CRMS.Infrastructure.BackgroundServices.CustomerCheckJobWorker>();

var app = builder.Build();

// CRMS-LR-020: whether the release guard (no production posting switch beyond shadow before gate G8) is active on this host, said
// plainly at startup. It fails safe: on unless explicitly turned off, and never off on a production host.
var releaseControls = app.Services.GetRequiredService<CRMS.Application.Certification.ReleaseControlSettings>();
if (releaseControls.Active) app.Logger.LogInformation("{ReleaseGuard}", releaseControls.Describe());
else app.Logger.LogWarning("{ReleaseGuard}", releaseControls.Describe());

// Apply database migrations and seed data automatically on startup
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<CRMSDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    
    try
    {
        // AutoMigrate is a toggle (Database:AutoMigrate, also settable via the
        // Database__AutoMigrate env var). When false, pending migrations are NOT
        // applied automatically — apply them through a controlled, backed-up step.
        var autoMigrate = builder.Configuration.GetValue("Database:AutoMigrate", true);
        if (autoMigrate)
        {
            logger.LogInformation("Applying database migrations...");
            dbContext.Database.Migrate();
            logger.LogInformation("Database migrations applied successfully.");
        }
        else
        {
            var pending = dbContext.Database.GetPendingMigrations().ToList();
            logger.LogWarning(
                "Database:AutoMigrate is disabled — skipping {Count} pending migration(s): {Migrations}. Apply them manually.",
                pending.Count, pending.Count == 0 ? "(none)" : string.Join(", ", pending));
        }

        // Seed initial data (roles, products, templates, test users)
        logger.LogInformation("Seeding initial data...");
        var passwordHasher = scope.ServiceProvider.GetRequiredService<CRMS.Application.Identity.Interfaces.IPasswordHasher>();
        await SeedData.SeedAsync(dbContext, logger, passwordHasher, app.Environment.IsDevelopment());
        await CRMS.Infrastructure.Persistence.BillingSeeder.SeedManagerAsync(dbContext, app.Configuration, passwordHasher, logger);
        logger.LogInformation("Initial data seeded successfully.");

        // The RH-SHF one-booking-per-cycle index is skipped by its migration when duplicates already exist.
        await CRMS.Application.Servicing.RhshfBookingGuardStartupCheck.LogAsync(
            scope.ServiceProvider.GetRequiredService<CRMS.Application.Servicing.IRhshfBookingGuardProbe>(), logger);

        // Seed comprehensive test data in Development
        if (app.Environment.IsDevelopment())
        {
            logger.LogInformation("Seeding comprehensive test data...");
            await ComprehensiveDataSeeder.SeedComprehensiveDataAsync(dbContext, logger);
            logger.LogInformation("Comprehensive test data seeded successfully.");
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while migrating the database.");
        throw;
    }
}

// Configure the HTTP request pipeline.
var enableApiDocs = app.Environment.IsDevelopment()
    || app.Configuration.GetValue<bool>("EnableApiDocs");

if (enableApiDocs)
{
    app.MapOpenApi();
    app.MapScalarApiReference(options => options.Title = "CRMS API");
}

//app.UseHttpsRedirection();
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseRateLimiter();

// RH-SHF submissions persist the verbatim request body for traceability, and party-exposure
// lookups verify a signature over it, so on those paths the body has to survive being read. Scoped to
// them — buffering every request would hold whole payloads in memory for no reason.
app.Use(async (context, next) =>
{
    if ((context.Request.Path.StartsWithSegments("/v1/credit-profiles", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments("/api/v1/party-exposure", StringComparison.OrdinalIgnoreCase))
        && HttpMethods.IsPost(context.Request.Method))
    {
        context.Request.EnableBuffering();
    }

    await next();
});

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
