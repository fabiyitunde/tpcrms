using CRMS.Application.Namp.Commands;
using CRMS.Application.Notification.Interfaces;
using CRMS.Application.Notification.Services;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Entities.Identity;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.Events.Handlers;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories;
using CRMS.Infrastructure.Persistence.Repositories.Namp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CRMS.Infrastructure.Tests;

/// <summary>
/// The applicant is emailed the offer letter, lease agreement and GPS consent form as attachments when
/// ratification generates them. Real orchestrator and seeded templates on an in-memory database, a
/// capturing sender and an in-memory file store: no network.
/// </summary>
public class NampOfferDocumentsEmailTests
{
    private sealed class CapturingEmailSender : INotificationSender
    {
        public List<NotificationMessage> Sent { get; } = [];
        public NotificationChannel Channel => NotificationChannel.Email;
        public Task<NotificationSendResult> SendAsync(NotificationMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.FromResult(new NotificationSendResult(true, Guid.NewGuid().ToString(), "CapturingTestSender"));
        }
    }

    private sealed class MemoryFiles : IFileStorageService
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public Task<byte[]> DownloadAsync(string storagePath, CancellationToken ct = default) =>
            Files.TryGetValue(storagePath, out var bytes) ? Task.FromResult(bytes) : throw new FileNotFoundException(storagePath);
        public Task<string> UploadAsync(string containerName, string fileName, byte[] content, string contentType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> UploadAsync(string containerName, string fileName, Stream content, string contentType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream> GetStreamAsync(string storagePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string storagePath, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string storagePath, CancellationToken ct = default) => Task.FromResult(Files.ContainsKey(storagePath));
        public Task<string?> GetPresignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IEnumerable<string>> ListFilesAsync(string containerName, string? prefix = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Harness : IDisposable
    {
        public CRMSDbContext Context { get; }
        public NotificationOrchestrator Orchestrator { get; }
        public CapturingEmailSender Sender { get; } = new();
        public MemoryFiles Files { get; } = new();
        public EmailNampOfferDocumentsHandler Email { get; }
        public NampOfferDocumentsEmailHandler OnStatusChanged { get; }
        public NampApplicationRepository NampRepo { get; }

        public Harness()
        {
            Context = new CRMSDbContext(new DbContextOptionsBuilder<CRMSDbContext>()
                .UseInMemoryDatabase("NampOfferDocs_" + Guid.NewGuid()).Options);
            SeedData.SeedAsync(Context, NullLogger.Instance).GetAwaiter().GetResult();

            var notifications = new NotificationRepository(Context);
            Orchestrator = new NotificationOrchestrator(notifications, new NotificationTemplateRepository(Context), [Sender], Context, Files);
            NampRepo = new NampApplicationRepository(Context);
            var configs = new NampWorkflowConfigRepository(Context);
            Email = new EmailNampOfferDocumentsHandler(NampRepo, Orchestrator, notifications, new UserRepository(Context), configs);
            OnStatusChanged = new NampOfferDocumentsEmailHandler(Email, NullLogger<NampOfferDocumentsEmailHandler>.Instance);
        }

        /// <summary>An application at OfferGenerated with its three documents in storage.</summary>
        public async Task<NampApplication> OfferGeneratedAsync(string? applicantEmail = "aisha@example.com", bool withFiles = true)
        {
            var officer = ApplicationUser.Create("lo@boa.ng", "lo", "Tunde", "Bakare", UserType.Staff, phoneNumber: "08030000000").Value;
            await Context.Users.AddAsync(officer);

            var app = NampApplication.Create(
                "NAMP-2026-TEST0001", Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Aisha <Bello>", "0000000029",
                NampApplicantCategory.YouthAgripreneur, "Tractor", 3_500_000m, Guid.NewGuid(), NampCommitteeTier.Branch,
                officer.Id, applicantEmail: applicantEmail).Value;
            Set(app, nameof(NampApplication.Status), NampApplicationStatus.OfferGenerated);
            Set(app, nameof(NampApplication.LoanAmount), 3_000_000m);
            foreach (var (property, path) in new[]
            {
                (nameof(NampApplication.OfferLetterStoragePath), "namp-offerletters/x/offer.pdf"),
                (nameof(NampApplication.LeaseAgreementStoragePath), "namp-offerletters/x/lease.pdf"),
                (nameof(NampApplication.GpsConsentFormStoragePath), "namp-offerletters/x/gps.pdf"),
            })
            {
                Set(app, property, path);
                if (withFiles) Files.Files[path] = [0x25, 0x50, 0x44, 0x46];
            }
            await NampRepo.AddAsync(app);            await Context.SaveChangesAsync();
            return app;
        }

        private static void Set(object target, string property, object? value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);

        public void Dispose() => Context.Dispose();
    }

    [Fact]
    public async Task Ratification_EmailsTheApplicant_TheThreeDocumentsAsAttachments()
    {
        using var h = new Harness();
        var app = await h.OfferGeneratedAsync();

        await h.OnStatusChanged.HandleAsync(new NampStatusChangedEvent(app.Id, NampApplicationStatus.OfferGenerated, Guid.NewGuid(), null));
        await h.Orchestrator.ProcessPendingAsync();

        var sent = Assert.Single(h.Sender.Sent);
        Assert.Equal("aisha@example.com", sent.RecipientAddress);
        Assert.Contains("NAMP-2026-TEST0001", sent.Subject);
        Assert.Equal(
            ["Offer_Letter_NAMP-2026-TEST0001.pdf", "Lease_Agreement_NAMP-2026-TEST0001.pdf", "GPS_Consent_Form_NAMP-2026-TEST0001.pdf"],
            sent.Attachments!.Select(a => a.FileName));
        Assert.All(sent.Attachments!, a => Assert.Equal("application/pdf", a.ContentType));
        Assert.All(sent.Attachments!, a => Assert.Equal(4, a.Content.Length));
        Assert.Contains("within 7 days", sent.Body); // the seeded Offer Generated SLA, 168 hours
        Assert.Contains("Tunde Bakare, your loan officer, at lo@boa.ng or 08030000000", sent.Body);
        Assert.Contains("NGN 3,000,000.00", sent.Body);
        // The applicant's name is free text: escaped in the HTML.
        Assert.Contains("Aisha &lt;Bello&gt;", sent.BodyHtml);
        Assert.DoesNotContain("Aisha <Bello>", sent.BodyHtml);

        var row = await h.Context.Notifications.SingleAsync(n => n.TemplateCode == EmailNampOfferDocumentsHandler.TemplateCode);
        Assert.Equal(NotificationStatus.Sent, row.Status);
        Assert.Equal(3, row.GetAttachments().Count);
    }

    [Fact]
    public async Task OtherStatuses_SendNothing()
    {
        using var h = new Harness();
        var app = await h.OfferGeneratedAsync();

        await h.OnStatusChanged.HandleAsync(new NampStatusChangedEvent(app.Id, NampApplicationStatus.Ratification, Guid.NewGuid(), null));

        Assert.False(await h.Context.Notifications.AnyAsync(n => n.TemplateCode == EmailNampOfferDocumentsHandler.TemplateCode));
    }

    [Fact]
    public async Task WithoutAnApplicantEmail_NothingIsQueued_AndTheReasonIsGiven()
    {
        using var h = new Harness();
        var app = await h.OfferGeneratedAsync(applicantEmail: null);

        var result = await h.Email.Handle(new EmailNampOfferDocumentsCommand(app.Id, UserId: null));

        Assert.False(result.IsSuccess);
        Assert.Contains("no applicant email", result.Error);
        Assert.False(await h.Context.Notifications.AnyAsync(n => n.TemplateCode == EmailNampOfferDocumentsHandler.TemplateCode));
    }

    [Fact]
    public async Task ASecondRequest_WhileTheFirstIsQueued_IsRefused()
    {
        using var h = new Harness();
        var app = await h.OfferGeneratedAsync();

        Assert.True((await h.Email.Handle(new EmailNampOfferDocumentsCommand(app.Id, UserId: null))).IsSuccess);
        var again = await h.Email.Handle(new EmailNampOfferDocumentsCommand(app.Id, UserId: null));

        Assert.False(again.IsSuccess);
        Assert.Contains("already queued", again.Error);
    }

    [Fact]
    public async Task ADocumentThatCannotBeRead_FailsTheAttemptForARetry_AndNothingGoesWithoutIt()
    {
        using var h = new Harness();
        var app = await h.OfferGeneratedAsync(withFiles: false);

        Assert.True((await h.Email.Handle(new EmailNampOfferDocumentsCommand(app.Id, UserId: null))).IsSuccess);
        await h.Orchestrator.ProcessPendingAsync();

        Assert.Empty(h.Sender.Sent);
        var row = await h.Context.Notifications.SingleAsync(n => n.TemplateCode == EmailNampOfferDocumentsHandler.TemplateCode);
        Assert.Equal(NotificationStatus.Retry, row.Status);
    }
}
