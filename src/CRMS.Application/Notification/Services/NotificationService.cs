using CRMS.Application.Notification.Interfaces;
using CRMS.Domain.Aggregates.Notification;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Notification.Services;

public class NotificationOrchestrator : INotificationService
{
    private readonly INotificationRepository _notificationRepository;
    private readonly INotificationTemplateRepository _templateRepository;
    private readonly IEnumerable<INotificationSender> _senders;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IFileStorageService? _fileStorage;

    public NotificationOrchestrator(
        INotificationRepository notificationRepository,
        INotificationTemplateRepository templateRepository,
        IEnumerable<INotificationSender> senders,
        IUnitOfWork unitOfWork,
        IFileStorageService? fileStorage = null)
    {
        _notificationRepository = notificationRepository;
        _templateRepository = templateRepository;
        _senders = senders;
        _unitOfWork = unitOfWork;
        _fileStorage = fileStorage;
    }

    public Task<Guid> SendAsync(
        NotificationType type,
        NotificationChannel channel,
        string recipientAddress,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        NotificationPriority priority = NotificationPriority.Normal,
        DateTime? scheduledAt = null,
        CancellationToken ct = default) =>
        QueueAsync(type, channel, recipientAddress, recipientName, templateCode, variables, recipientUserId,
            loanApplicationId, loanApplicationNumber, priority, scheduledAt, null, ct);

    public Task<Guid> SendEmailWithAttachmentsAsync(
        NotificationType type,
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        IReadOnlyList<NotificationAttachment> attachments,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        CancellationToken ct = default) =>
        QueueAsync(type, NotificationChannel.Email, recipientEmail, recipientName, templateCode, variables, null,
            loanApplicationId, loanApplicationNumber, NotificationPriority.Normal, null, attachments, ct);

    private async Task<Guid> QueueAsync(
        NotificationType type,
        NotificationChannel channel,
        string recipientAddress,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId,
        Guid? loanApplicationId,
        string? loanApplicationNumber,
        NotificationPriority priority,
        DateTime? scheduledAt,
        IReadOnlyList<NotificationAttachment>? attachments,
        CancellationToken ct)
    {
        // Get template
        var template = await _templateRepository.GetByCodeAsync(templateCode, channel, "en", ct);
        if (template == null)
            throw new InvalidOperationException($"Template not found: {templateCode}");

        // Render template
        var (subject, body, bodyHtml) = template.Render(variables);

        // Create notification
        var notificationResult = Domain.Aggregates.Notification.Notification.Create(
            type,
            channel,
            priority,
            recipientName,
            recipientAddress,
            templateCode,
            subject,
            body,
            bodyHtml,
            recipientUserId,
            loanApplicationId,
            loanApplicationNumber,
            System.Text.Json.JsonSerializer.Serialize(variables),
            scheduledAt,
            attachments);

        if (!notificationResult.IsSuccess)
            throw new InvalidOperationException(notificationResult.Error);

        var notification = notificationResult.Value;

        await _notificationRepository.AddAsync(notification, ct);

        // A staff email is also shown on the intranet's bell, so the bell and the inbox always agree
        // and a mail that bounces still reaches the person. The in-app copy carries the subject, the
        // one-line summary the caller supplied (or the first line of the body), and the link to act on.
        var inApp = BuildInAppCopy(notification, variables);
        if (inApp is not null)
            await _notificationRepository.AddAsync(inApp, ct);

        await _unitOfWork.SaveChangesAsync(ct);

        // If not scheduled, send immediately for high priority
        if (!scheduledAt.HasValue && priority >= NotificationPriority.High)
        {
            await SendNotificationAsync(notification, ct);
        }

        return notification.Id;
    }

    public Task<Guid> SendEmailAsync(
        NotificationType type,
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        NotificationPriority priority = NotificationPriority.Normal,
        CancellationToken ct = default)
    {
        return SendAsync(type, NotificationChannel.Email, recipientEmail, recipientName,
            templateCode, variables, recipientUserId, loanApplicationId, loanApplicationNumber, priority, null, ct);
    }

    public async Task<Guid> SendEmailNowAsync(
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        string? subjectPrefix = null,
        Guid? recipientUserId = null,
        CancellationToken ct = default)
    {
        var template = await _templateRepository.GetByCodeAsync(templateCode, NotificationChannel.Email, "en", ct);
        if (template == null)
            throw new InvalidOperationException($"Template not found: {templateCode}");

        var (subject, body, bodyHtml) = template.Render(variables);
        var created = Domain.Aggregates.Notification.Notification.Create(
            NotificationType.Custom, NotificationChannel.Email, NotificationPriority.High,
            recipientName, recipientEmail, templateCode, (subjectPrefix ?? string.Empty) + subject, body, bodyHtml,
            recipientUserId, contextData: System.Text.Json.JsonSerializer.Serialize(variables));
        if (!created.IsSuccess)
            throw new InvalidOperationException(created.Error);

        await _notificationRepository.AddAsync(created.Value, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        await SendNotificationAsync(created.Value, ct);
        return created.Value.Id;
    }

    public Task<Guid> SendSmsAsync(
        NotificationType type,
        string recipientPhone,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        NotificationPriority priority = NotificationPriority.Normal,
        CancellationToken ct = default)
    {
        return SendAsync(type, NotificationChannel.SMS, recipientPhone, recipientName,
            templateCode, variables, recipientUserId, loanApplicationId, loanApplicationNumber, priority, null, ct);
    }

    /// <summary>The variable a caller sets to control the one-line text shown on the bell.</summary>
    public const string SummaryVariable = "Summary";
    /// <summary>The variable that carries the link; absolute or relative, it is stored as a path.</summary>
    public const string ActionUrlVariable = "ActionUrl";

    private static Domain.Aggregates.Notification.Notification? BuildInAppCopy(
        Domain.Aggregates.Notification.Notification email, Dictionary<string, string> variables)
    {
        if (email.Channel != NotificationChannel.Email || email.RecipientUserId is not Guid userId)
            return null;

        // A reset link or a temporary password belongs in the mailbox only.
        if (Queries.OutboundEmailDetailDto.CredentialTemplates.Contains(email.TemplateCode))
            return null;

        var message = variables.TryGetValue(SummaryVariable, out var summary) && !string.IsNullOrWhiteSpace(summary)
            ? summary.Trim()
            : FirstLineOf(email.Body);

        variables.TryGetValue(ActionUrlVariable, out var actionUrl);

        var created = Domain.Aggregates.Notification.Notification.CreateInApp(
            email.Type, email.Priority, userId, email.RecipientName, email.Subject, message,
            ToPath(actionUrl), email.LoanApplicationId, email.LoanApplicationNumber);
        return created.IsSuccess ? created.Value : null;
    }

    /// <summary>The first line of the plain-text body that is not a greeting, cut to one sentence's worth.</summary>
    private static string FirstLineOf(string body)
    {
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("Dear ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Hello", StringComparison.OrdinalIgnoreCase))
                continue;
            return line.Length <= 300 ? line : line[..297] + "...";
        }
        return body.Length <= 300 ? body : body[..297] + "...";
    }

    /// <summary>Keeps only the path of a link so the intranet can navigate to it without a full reload.</summary>
    private static string? ToPath(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute)) return absolute.PathAndQuery;
        return url.StartsWith('/') ? url : "/" + url;
    }

    public async Task ProcessPendingAsync(CancellationToken ct = default)
    {
        var pending = await _notificationRepository.GetPendingAsync(100, ct);
        
        foreach (var notification in pending)
        {
            await SendNotificationAsync(notification, ct);
        }
    }

    public async Task ProcessRetriesAsync(CancellationToken ct = default)
    {
        var retries = await _notificationRepository.GetForRetryAsync(DateTime.UtcNow, 50, ct);
        
        foreach (var notification in retries)
        {
            await SendNotificationAsync(notification, ct);
        }
    }

    public async Task ProcessScheduledAsync(CancellationToken ct = default)
    {
        var scheduled = await _notificationRepository.GetScheduledDueAsync(DateTime.UtcNow, 100, ct);
        
        foreach (var notification in scheduled)
        {
            await SendNotificationAsync(notification, ct);
        }
    }

    private async Task SendNotificationAsync(Domain.Aggregates.Notification.Notification notification, CancellationToken ct)
    {
        var sender = _senders.FirstOrDefault(s => s.Channel == notification.Channel);
        if (sender == null)
        {
            notification.MarkAsFailed($"No sender configured for channel: {notification.Channel}", canRetry: false);
            _notificationRepository.Update(notification);
            await _unitOfWork.SaveChangesAsync(ct);
            return;
        }

        notification.MarkAsSending();
        _notificationRepository.Update(notification);
        await _unitOfWork.SaveChangesAsync(ct);

        try
        {
            var message = new NotificationMessage(
                notification.RecipientAddress,
                notification.Subject,
                notification.Body,
                notification.BodyHtml,
                notification.Priority,
                Attachments: await LoadAttachmentsAsync(notification, ct));

            var result = await sender.SendAsync(message, ct);

            if (result.IsSuccess)
            {
                notification.MarkAsSent(result.ExternalMessageId, result.ProviderName, result.ProviderResponse);
            }
            else
            {
                // Keep the provider's own words with the summary. "Message rejected by SES." alone gave
                // no way to tell an unverified sender from an unverified recipient or the wrong region;
                // SES's message names which identity failed and where. Capped to the column's 1000.
                var reason = result.ErrorMessage ?? "Unknown error";
                if (!string.IsNullOrWhiteSpace(result.ProviderResponse) && result.ProviderResponse != reason)
                    reason = $"{reason} {result.ProviderResponse}";
                notification.MarkAsFailed(reason.Length > 1000 ? reason[..1000] : reason, result.CanRetry);
            }
        }
        catch (Exception ex)
        {
            // Same cap as above: a reason longer than the column makes the save itself fail, which
            // would leave the row in Sending for good.
            var reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            notification.MarkAsFailed(reason.Length > 1000 ? reason[..1000] : reason, canRetry: true);
        }

        _notificationRepository.Update(notification);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Reads the email's files from storage. A file that cannot be read throws, which fails this
    /// attempt for a retry: the email is never sent without the documents it promises.
    /// </summary>
    private async Task<IReadOnlyList<NotificationMessageAttachment>?> LoadAttachmentsAsync(
        Domain.Aggregates.Notification.Notification notification, CancellationToken ct)
    {
        var stored = notification.GetAttachments();
        if (stored.Count == 0)
            return null;
        if (_fileStorage is null)
            throw new InvalidOperationException("File storage is not available to read the email's attachments.");

        var files = new List<NotificationMessageAttachment>();
        foreach (var a in stored)
        {
            var bytes = await _fileStorage.DownloadAsync(a.StoragePath, ct);
            if (bytes is not { Length: > 0 })
                throw new InvalidOperationException($"Attachment {a.FileName} could not be read from storage.");
            files.Add(new NotificationMessageAttachment(a.FileName, a.ContentType, bytes));
        }
        return files;
    }
}
