using Blazored.LocalStorage;
using CRMS.Infrastructure;
using CRMS.Infrastructure.Persistence;
using CRMS.Web.Intranet.Components;
using CRMS.Web.Intranet.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// The scoped CSS bundle (CRMS.Web.Intranet.styles.css) is served from the build output through the
// static web assets manifest, which the host only loads for the Development environment. A local run
// under the "Local" environment needs it too, or every page with a .razor.css file loses its styling.
if (builder.Environment.IsEnvironment("Local"))
    builder.WebHost.UseStaticWebAssets();

// Database connection string
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// Add Infrastructure (Database, Repositories, Services)
builder.Services.AddInfrastructure(connectionString, builder.Configuration);
// One key ring in the database, shared with the API host: signed document links survive restarts and deploys.
builder.Services.AddCrmsDataProtection();

// Add HTTP Context accessor for audit context
builder.Services.AddHttpContextAccessor();

// Add memory cache (required by ReportingService)
builder.Services.AddMemoryCache();

// Add services
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// RH-SHF's public profiling form (Pages/Rhshf/*) — plain Razor Pages, deliberately NOT an
// interactive Blazor component: anonymous FAC users must not hold open a live SignalR circuit on
// the same app that serves bank staff. See docs/rhshf resources/ for the full design.
builder.Services.AddRazorPages();

builder.Services.AddBlazoredLocalStorage();
builder.Services.AddAuthorizationCore();

// Required so that [Authorize] pages can redirect to /login on hard refresh
// instead of crashing with "IAuthenticationService not found".
// The Blazor circuit manages actual auth state via AuthService.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options => { options.LoginPath = "/login"; })
    // RH-SHF's own cookie scheme — completely independent of staff login. Established only after
    // the §4.2 token is verified+consumed (Phase 2); carries a single claim binding the browser
    // session to one case reference. Never touches AuthService/AuthenticationStateProvider.
    .AddCookie("RhshfProfiling", options =>
    {
        options.Cookie.Name = "RhshfProfilingAuth";
        options.ExpireTimeSpan = TimeSpan.FromHours(2);
        options.SlidingExpiration = true;
        options.LoginPath = "/rhshf/session-expired";
        options.AccessDeniedPath = "/rhshf/session-expired";
    });

// Application service (direct calls to handlers - no HTTP)
builder.Services.Configure<CRMS.Web.Intranet.Services.BankSettings>(builder.Configuration.GetSection(CRMS.Web.Intranet.Services.BankSettings.SectionName));
builder.Services.Configure<CRMS.Web.Intranet.Services.CollateralHaircutSettings>(builder.Configuration.GetSection(CRMS.Web.Intranet.Services.CollateralHaircutSettings.SectionName));
builder.Services.AddScoped<ApplicationService>();
builder.Services.AddSingleton<CRMS.Web.Intranet.Services.DocumentLinks>();
// Here, not in AddInfrastructure: the API host loads that too, and two reminder loops would race.
builder.Services.AddHostedService<CRMS.Infrastructure.BackgroundServices.RhshfOfferReminderBackgroundService>();
// Credit checks staff run from the intranet. Only this host runs them; the API's partner worker never does.
builder.Services.AddHostedService<CRMS.Infrastructure.BackgroundServices.StaffCreditCheckWorker>();
builder.Services.AddSingleton<CRMS.Web.Intranet.Services.StatementFileParserService>();

// Auth service for Blazor auth state
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider>(
    sp => sp.GetRequiredService<AuthService>());

var app = builder.Build();

// CRMS-LR-020: whether the release guard (no production posting switch beyond shadow before gate G8) is active on this host, said
// plainly at startup. It fails safe: on unless explicitly turned off, and never off on a production host.
var releaseControls = app.Services.GetRequiredService<CRMS.Application.Certification.ReleaseControlSettings>();
if (releaseControls.Active) app.Logger.LogInformation("{ReleaseGuard}", releaseControls.Describe());
else app.Logger.LogWarning("{ReleaseGuard}", releaseControls.Describe());

// Apply migrations on startup
using (var scope = app.Services.CreateScope())
{
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var db = scope.ServiceProvider.GetRequiredService<CRMSDbContext>();

    try
    {
        // AutoMigrate is a toggle (Database:AutoMigrate, also settable via the
        // Database__AutoMigrate env var). When false, pending migrations are NOT
        // applied automatically — apply them through a controlled, backed-up step.
        var autoMigrate = builder.Configuration.GetValue("Database:AutoMigrate", true);
        if (autoMigrate)
        {
            startupLogger.LogInformation("Applying database migrations...");
            await db.Database.MigrateAsync();
            startupLogger.LogInformation("Migrations applied successfully.");
        }
        else
        {
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
            startupLogger.LogWarning(
                "Database:AutoMigrate is disabled — skipping {Count} pending migration(s): {Migrations}. Apply them manually.",
                pending.Count, pending.Count == 0 ? "(none)" : string.Join(", ", pending));
        }

        var seedLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SeedData");
        var passwordHasher = scope.ServiceProvider.GetRequiredService<CRMS.Application.Identity.Interfaces.IPasswordHasher>();

        startupLogger.LogInformation("Seeding data (isDevelopment={IsDev})...", app.Environment.IsDevelopment());
        await SeedData.SeedAsync(db, seedLogger, passwordHasher, app.Environment.IsDevelopment());
        await CRMS.Infrastructure.Persistence.BillingSeeder.SeedManagerAsync(db, app.Configuration, passwordHasher, seedLogger);
        startupLogger.LogInformation("Seeding complete.");

        // The RH-SHF one-booking-per-cycle index is skipped by its migration when duplicates already exist.
        await CRMS.Application.Servicing.RhshfBookingGuardStartupCheck.LogAsync(
            scope.ServiceProvider.GetRequiredService<CRMS.Application.Servicing.IRhshfBookingGuardProbe>(), startupLogger);

        if (app.Environment.IsDevelopment())
            await ComprehensiveDataSeeder.SeedComprehensiveDataAsync(db, seedLogger, passwordHasher);
    }
    catch (Exception ex)
    {
        startupLogger.LogError(ex, "Startup failed during migration or seeding.");
        throw;
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Must come before UseHttpsRedirection so that the scheme/host seen by the app
// reflects the public-facing URL forwarded by the AWS ALB (X-Forwarded-Proto/Host).
// Without this, Navigation.BaseUri resolves to the internal http:// address and
// the password-reset link in emails points to the wrong host.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
});

app.UseStatusCodePagesWithReExecute("/not-found");
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapRazorPages();

// Document file serving endpoints
app.MapGet("/api/documents/{id:guid}/view", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.LoanApplication.LoanApplicationDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);
    
    if (document == null)
        return Results.NotFound("Document not found");
    
    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.FilePath);
        // Set Content-Disposition to inline for viewing in browser
        httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";
        return Results.File(fileBytes, document.ContentType);
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

app.MapGet("/api/documents/{id:guid}/download", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.LoanApplication.LoanApplicationDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);
    
    if (document == null)
        return Results.NotFound("Document not found");
    
    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.FilePath);
        return Results.File(fileBytes, "application/octet-stream", document.FileName);
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

// Collateral document file serving endpoints
app.MapGet("/api/collateral-documents/{id:guid}/view", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.Collateral.CollateralDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);
    
    if (document == null)
        return Results.NotFound("Document not found");
    
    if (string.IsNullOrEmpty(document.StoragePath))
        return Results.NotFound("Document file path not available");
    
    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.StoragePath);
        httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";
        return Results.File(fileBytes, document.ContentType ?? "application/octet-stream");
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

app.MapGet("/api/collateral-documents/{id:guid}/download", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.Collateral.CollateralDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);
    
    if (document == null)
        return Results.NotFound("Document not found");
    
    if (string.IsNullOrEmpty(document.StoragePath))
        return Results.NotFound("Document file path not available");
    
    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.StoragePath);
        return Results.File(fileBytes, "application/octet-stream", document.FileName);
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

// RH-SHF collateral document file serving (evidence the FAC uploads per instrument during profiling)
app.MapGet("/api/rhshf-collateral-documents/{id:guid}/view", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.Rhshf.RhshfCollateralDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);

    if (document == null)
        return Results.NotFound("Document not found");
    if (string.IsNullOrEmpty(document.StoragePath))
        return Results.NotFound("Document file path not available");

    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.StoragePath);
        httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";
        return Results.File(fileBytes, document.ContentType ?? "application/octet-stream");
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

// Money approval evidence (CRMS-LR-012 EVID). The link is signed for one file and one user by the
// request's page, which only renders it for a reviewer of that request; the handler checks again that
// the user named is a reviewer now, and that the stored bytes still match the fingerprint taken on upload.
app.MapGet("/api/approval-evidence/{id:guid}/u/{userId:guid}", async (Guid id, Guid userId, HttpContext httpContext,
    CRMS.Web.Intranet.Services.DocumentLinks links, CRMS.Application.Approvals.GetApprovalEvidenceFileHandler handler) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var result = await handler.Handle(new CRMS.Application.Approvals.GetApprovalEvidenceFileQuery(id, userId));
    if (!result.IsSuccess || result.Data is null)
        return Results.Text(result.Error ?? "Not found.", statusCode: StatusCodes.Status404NotFound);
    httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{result.Data.FileName.Replace("\"", "")}\"";
    return Results.File(result.Data.Content, result.Data.ContentType);
}).DisableAntiforgery();

// Exception register evidence (CRMS-LR-014 XEVID). The link is signed for one file and one user by the exception's page; the
// service checks again that the user may see the register, and that the stored bytes still match the fingerprint taken on upload,
// and logs the download. Always an attachment, under a type on the evidence list only, never sniffed into something else.
app.MapGet("/api/exception-evidence/{id:guid}/u/{userId:guid}", async (Guid id, Guid userId, HttpContext httpContext,
    CRMS.Web.Intranet.Services.DocumentLinks links, CRMS.Application.Corrections.FinancialExceptionService register) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var result = await register.EvidenceFileAsync(id, userId);
    if (!result.IsSuccess || result.Data is null)
        return Results.Text(result.Error ?? "Not found.", statusCode: StatusCodes.Status404NotFound);
    httpContext.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(result.Data.Content, CRMS.Application.Corrections.ExceptionEvidenceTypes.Safe(result.Data.ContentType),
        result.Data.FileName.Replace("\"", ""));
}).DisableAntiforgery();

// FAC loan statements and schedule documents (CRMS-LR-016), PDF or Excel. The Repayments tab signs the link for one
// document, one format and the signed-in officer; the file is rebuilt from the document's snapshot and the download is
// logged under that officer. A withheld statement has no file.
app.MapGet("/api/fac-documents/{reference}/u/{userId:guid}/{format}", async (string reference, Guid userId, string format, HttpContext httpContext,
    CRMS.Web.Intranet.Services.DocumentLinks links, CRMS.Application.Servicing.Statements.FacStatementStaffService statements) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();
    var kind = CRMS.Application.Servicing.Statements.FacStatementService.FormatOf(format);
    if (kind is null)
        return Results.Text("Ask for pdf or xlsx.", statusCode: StatusCodes.Status400BadRequest);
    var result = await statements.FileAsync(reference, kind.Value, userId);
    if (result.Data is null)
        return Results.Text(result.Message ?? "Not found.", statusCode: StatusCodes.Status404NotFound);
    return Results.File(result.Data.Content, result.Data.ContentType, result.Data.FileName);
}).DisableAntiforgery();

// Portfolio report exports (CRMS-LR-017): the link is signed for one export and the person who asked for it; the service checks again that
// the export is theirs and that they may still export, and audits the download with the file's SHA-256.
app.MapGet("/api/portfolio-exports/{id:guid}/u/{userId:guid}", async (Guid id, Guid userId, HttpContext httpContext,
    CRMS.Web.Intranet.Services.DocumentLinks links, CRMS.Application.Portfolio.PortfolioExportService exports) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var result = await exports.DownloadAsync(id, userId, "Signed download link");
    if (!result.IsSuccess || result.Data is null)
        return Results.Text(result.Error ?? "Not found.", statusCode: StatusCodes.Status404NotFound);
    return Results.File(result.Data.Content, result.Data.ContentType, result.Data.FileName.Replace("\"", ""));
}).DisableAntiforgery();

// RH-SHF generated offer letter (staff) — the offer PDF created at ratification lives on the offer's
// OfferDocumentPath (not a document row), so it needs its own serving route, resolved by case reference.
app.MapGet("/api/rhshf-offer-letters/{reference}/{mode}", async (string reference, string mode,
    CRMS.Application.Rhshf.Queries.GetRhshfOfferHandler offerHandler, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var result = await offerHandler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfOfferQuery(reference));
    if (!result.IsSuccess || result.Data is null || string.IsNullOrEmpty(result.Data.OfferDocumentPath))
        return Results.NotFound("No generated offer letter for this case.");

    try
    {
        var fileBytes = await fileStorage.DownloadAsync(result.Data.OfferDocumentPath);
        var disposition = string.Equals(mode, "download", StringComparison.OrdinalIgnoreCase) ? "attachment" : "inline";
        httpContext.Response.Headers.ContentDisposition = $"{disposition}; filename=\"{reference}-offer.pdf\"";
        return Results.File(fileBytes, "application/pdf");
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving offer letter: {ex.Message}");
    }
}).DisableAntiforgery();

// Testing-only (non-Production): trigger offer-letter + KFS regeneration without the Blazor UI.
app.MapPost("/api/rhshf-dev/regenerate-offer/{reference}", async (string reference, IWebHostEnvironment env,
    CRMS.Application.Rhshf.Commands.RegenerateRhshfOfferLetterHandler handler) =>
{
    if (env.IsProduction()) return Results.NotFound();
    var result = await handler.Handle(new CRMS.Application.Rhshf.Commands.RegenerateRhshfOfferLetterCommand(reference, Guid.Empty));
    return result.IsSuccess ? Results.Ok("regenerated") : Results.BadRequest(result.Error);
}).DisableAntiforgery();

// RH-SHF Key Facts Statement (accompanies the offer letter) — served by case reference like the letter.
app.MapGet("/api/rhshf-offer-kfs/{reference}/{mode}", async (string reference, string mode,
    CRMS.Application.Rhshf.Queries.GetRhshfOfferHandler offerHandler, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var result = await offerHandler.Handle(new CRMS.Application.Rhshf.Queries.GetRhshfOfferQuery(reference));
    if (!result.IsSuccess || result.Data is null || string.IsNullOrEmpty(result.Data.KfsDocumentPath))
        return Results.NotFound("No Key Facts Statement for this case.");

    try
    {
        var fileBytes = await fileStorage.DownloadAsync(result.Data.KfsDocumentPath);
        var disposition = string.Equals(mode, "download", StringComparison.OrdinalIgnoreCase) ? "attachment" : "inline";
        httpContext.Response.Headers.ContentDisposition = $"{disposition}; filename=\"{reference}-kfs.pdf\"";
        return Results.File(fileBytes, "application/pdf");
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving Key Facts Statement: {ex.Message}");
    }
}).DisableAntiforgery();

// NAMP document file serving endpoints
app.MapGet("/api/namp-documents/{id:guid}/view", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.Namp.NampDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);

    if (document == null)
        return Results.NotFound("Document not found");

    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.StoragePath);
        var contentType = string.IsNullOrEmpty(document.ContentType) ? "application/octet-stream" : document.ContentType;
        httpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{document.FileName}\"";
        return Results.File(fileBytes, contentType);
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

app.MapGet("/api/namp-documents/{id:guid}/download", async (Guid id, CRMSDbContext db, CRMS.Domain.Interfaces.IFileStorageService fileStorage, HttpContext httpContext, CRMS.Web.Intranet.Services.DocumentLinks links) =>
{
    if (!links.IsValid(httpContext))
        return CRMS.Web.Intranet.Services.DocumentLinks.Refusal();

    var document = await db.Set<CRMS.Domain.Aggregates.Namp.NampDocument>()
        .FirstOrDefaultAsync(d => d.Id == id);

    if (document == null)
        return Results.NotFound("Document not found");

    try
    {
        var fileBytes = await fileStorage.DownloadAsync(document.StoragePath);
        var contentType = string.IsNullOrEmpty(document.ContentType) ? "application/octet-stream" : document.ContentType;
        return Results.File(fileBytes, contentType, document.FileName);
    }
    catch (Exception ex)
    {
        return Results.Problem($"Error retrieving file: {ex.Message}");
    }
}).DisableAntiforgery();

// Financial Statement Excel template endpoints
app.MapGet("/api/financial-statements/template", () =>
{
    var excelService = new FinancialStatementExcelService();
    var templateBytes = excelService.GenerateBlankTemplate();
    return Results.File(templateBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "FinancialStatementTemplate.xlsx");
}).DisableAntiforgery();

app.MapGet("/api/financial-statements/sample", () =>
{
    var excelService = new FinancialStatementExcelService();
    var sampleBytes = excelService.GenerateSampleTemplate();
    return Results.File(sampleBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "FinancialStatementSample.xlsx");
}).DisableAntiforgery();

// Dev-only endpoint to reset passwords
if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/reset-passwords", async (CRMSDbContext db, CRMS.Application.Identity.Interfaces.IPasswordHasher hasher) =>
    {
        var users = await db.Users.ToListAsync();
        var hash = hasher.HashPassword("Password1$$$");
        foreach (var user in users)
        {
            user.SetPasswordHash(hash);
        }
        await db.SaveChangesAsync();
        return Results.Ok(new { message = $"Reset {users.Count} user passwords to 'Password1$$$'", users = users.Select(u => u.Email).ToList() });
    });
}

app.Run();
