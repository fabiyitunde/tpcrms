using System.Net;
using CRMS.Application.Common;
using CRMS.Application.Namp.Authorization;
using CRMS.Application.Notification.Interfaces;
using CRMS.Domain.Aggregates.Namp;
using CRMS.Domain.Aggregates.Notification;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Namp.Commands;

/// <summary>
/// Emails the applicant the three documents generated at ratification (offer letter, lease agreement,
/// GPS consent form) as attachments, to sign and return to the branch. Sent automatically when the
/// offer is generated, and again from the Offer Letter tab when an officer asks.
/// <para>
/// Until this existed nothing reached the applicant: staff were left to download and pass the files on,
/// and the links they shared were the intranet's own, which open only on the bank's network and expire
/// after four hours. The documents go as attachments so the applicant needs no access to the CRMS.
/// </para>
/// </summary>
/// <param name="UserId">The officer asking for it; null for the automatic send at ratification, which
/// needs no stage authority.</param>
public record EmailNampOfferDocumentsCommand(Guid NampApplicationId, Guid? UserId)
    : IRequest<ApplicationResult<string>>;

public class EmailNampOfferDocumentsHandler
    : IRequestHandler<EmailNampOfferDocumentsCommand, ApplicationResult<string>>
{
    public const string TemplateCode = "NAMP_OFFER_DOCUMENTS";

    private readonly INampApplicationRepository _repo;
    private readonly INotificationService _notifications;
    private readonly INotificationRepository _sent;
    private readonly IUserRepository _users;
    private readonly INampWorkflowConfigRepository _configs;
    private readonly INampStageAuthorizer? _auth;

    public EmailNampOfferDocumentsHandler(
        INampApplicationRepository repo, INotificationService notifications, INotificationRepository sent,
        IUserRepository users, INampWorkflowConfigRepository configs, INampStageAuthorizer? auth = null)
    {
        _repo = repo;
        _notifications = notifications;
        _sent = sent;
        _users = users;
        _configs = configs;
        _auth = auth;
    }

    public async Task<ApplicationResult<string>> Handle(EmailNampOfferDocumentsCommand request, CancellationToken ct = default)
    {
        var app = await _repo.GetByIdAsync(request.NampApplicationId, ct);
        if (app is null)
            return ApplicationResult<string>.Failure("NAMP application not found.");

        if (request.UserId is { } userId)
        {
            if (_auth is null)
                return ApplicationResult<string>.Failure("Stage authorisation is not available.");
            var authorised = await _auth.AuthoriseAsync(userId, NampStageAction.Offer, app, ct);
            if (authorised.IsFailure)
                return ApplicationResult<string>.Failure(authorised.Error);
        }

        if (app.Status != NampApplicationStatus.OfferGenerated)
            return ApplicationResult<string>.Failure("The offer documents can only be emailed while the offer is awaiting the applicant's acceptance.");
        if (string.IsNullOrWhiteSpace(app.ApplicantEmail))
            return ApplicationResult<string>.Failure("The application has no applicant email address, so the documents cannot be emailed. Share them with the applicant another way.");

        var attachments = Attachments(app);
        if (attachments.Count == 0)
            return ApplicationResult<string>.Failure("No offer documents have been generated for this application.");

        // A second click while the first copy is still waiting would only send the applicant the same email twice.
        var onCase = await _sent.GetByLoanApplicationNumberAsync(app.ApplicationNumber, ct);
        if (onCase.Any(n => n.TemplateCode == TemplateCode
                            && n.Status is NotificationStatus.Pending or NotificationStatus.Sending or NotificationStatus.Retry))
            return ApplicationResult<string>.Failure("The documents are already queued to send to the applicant.");

        var officer = await _users.GetByIdAsync(app.RecalledByUserId, ct);
        var config = await _configs.GetByStatusAsync(NampApplicationStatus.OfferGenerated, ct);
        var variables = Variables(app, officer?.FullName, officer?.Email, officer?.PhoneNumber, config?.SlaHours ?? 0);

        await _notifications.SendEmailWithAttachmentsAsync(
            NotificationType.ApplicationApproved, app.ApplicantEmail!, app.ApplicantName, TemplateCode, variables,
            attachments, app.Id, app.ApplicationNumber, ct);

        return ApplicationResult<string>.Success(app.ApplicantEmail!);
    }

    /// <summary>The documents generated at ratification, in the order the applicant should read them.</summary>
    public static IReadOnlyList<NotificationAttachment> Attachments(NampApplication app)
    {
        var files = new List<NotificationAttachment>();
        void Add(string? path, string name)
        {
            if (!string.IsNullOrWhiteSpace(path))
                files.Add(new NotificationAttachment(path, $"{name}_{app.ApplicationNumber}.pdf", "application/pdf"));
        }
        Add(app.OfferLetterStoragePath, "Offer_Letter");
        Add(app.LeaseAgreementStoragePath, "Lease_Agreement");
        Add(app.GpsConsentFormStoragePath, "GPS_Consent_Form");
        return files;
    }

    public static Dictionary<string, string> Variables(
        NampApplication app, string? officerName, string? officerEmail, string? officerPhone, int slaHours)
    {
        var contacts = new[] { officerEmail, officerPhone }.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        var officer = string.IsNullOrWhiteSpace(officerName)
            ? "your Bank of Agriculture branch"
            : contacts.Count == 0 ? $"{officerName}, your loan officer"
            : $"{officerName}, your loan officer, at {string.Join(" or ", contacts)}";

        return new Dictionary<string, string>
        {
            ["RecipientName"] = app.ApplicantName,
            ["RecipientNameHtml"] = WebUtility.HtmlEncode(app.ApplicantName),
            ["ApplicationNumber"] = app.ApplicationNumber,
            ["LoanAmount"] = app.LoanAmount is { } amount ? $"NGN {amount:N2}" : "as stated in the offer letter",
            ["Sla"] = Within(slaHours),
            ["Officer"] = officer,
            ["OfficerHtml"] = WebUtility.HtmlEncode(officer),
        };
    }

    private static string Within(int slaHours)
    {
        if (slaHours <= 0) return "the time stated in the offer letter";
        if (slaHours % 24 == 0)
        {
            var days = slaHours / 24;
            return days == 1 ? "1 day" : $"{days} days";
        }
        return slaHours == 1 ? "1 hour" : $"{slaHours} hours";
    }
}

/// <summary>Every offer-documents email to the applicant on this application, newest first, with how it went.</summary>
public record GetNampOfferDocumentEmailsQuery(string ApplicationNumber)
    : IRequest<ApplicationResult<IReadOnlyList<NampOfferDocumentEmailDto>>>;

public record NampOfferDocumentEmailDto(
    Guid Id, string RecipientAddress, NotificationStatus Status, DateTime QueuedAt, DateTime? SentAt, string? FailureReason);

public class GetNampOfferDocumentEmailsHandler
    : IRequestHandler<GetNampOfferDocumentEmailsQuery, ApplicationResult<IReadOnlyList<NampOfferDocumentEmailDto>>>
{
    private readonly INotificationRepository _sent;

    public GetNampOfferDocumentEmailsHandler(INotificationRepository sent) => _sent = sent;

    public async Task<ApplicationResult<IReadOnlyList<NampOfferDocumentEmailDto>>> Handle(
        GetNampOfferDocumentEmailsQuery request, CancellationToken ct = default)
    {
        var onCase = await _sent.GetByLoanApplicationNumberAsync(request.ApplicationNumber, ct);
        IReadOnlyList<NampOfferDocumentEmailDto> emails = onCase
            .Where(n => n.TemplateCode == EmailNampOfferDocumentsHandler.TemplateCode && n.Channel == NotificationChannel.Email)
            .OrderByDescending(n => n.CreatedAt)
            .Select(n => new NampOfferDocumentEmailDto(n.Id, n.RecipientAddress, n.Status, n.CreatedAt, n.SentAt, n.FailureReason))
            .ToList();
        return ApplicationResult<IReadOnlyList<NampOfferDocumentEmailDto>>.Success(emails);
    }
}
