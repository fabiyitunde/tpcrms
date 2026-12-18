using CRMS.Domain.Enums;

namespace CRMS.Application.Notification.Interfaces;

/// <summary>
/// Interface for notification channel providers.
/// </summary>
public interface INotificationSender
{
    NotificationChannel Channel { get; }
    Task<NotificationSendResult> SendAsync(NotificationMessage message, CancellationToken ct = default);
}

public record NotificationMessage(
    string RecipientAddress,
    string Subject,
    string Body,
    string? BodyHtml = null,
    NotificationPriority Priority = NotificationPriority.Normal,
    Dictionary<string, string>? Metadata = null,
    IReadOnlyList<NotificationMessageAttachment>? Attachments = null
);

/// <summary>A file to send with an email, read from storage for this attempt.</summary>
public record NotificationMessageAttachment(string FileName, string ContentType, byte[] Content);

public record NotificationSendResult(
    bool IsSuccess,
    string? ExternalMessageId = null,
    string? ProviderName = null,
    string? ProviderResponse = null,
    string? ErrorMessage = null,
    bool CanRetry = true
);

/// <summary>
/// Interface for the notification orchestration service.
/// </summary>
public interface INotificationService
{
    Task<Guid> SendAsync(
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
        CancellationToken ct = default);

    Task<Guid> SendEmailAsync(
        NotificationType type,
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        NotificationPriority priority = NotificationPriority.Normal,
        CancellationToken ct = default);

    /// <summary>
    /// Renders and sends one email on the calling thread, whatever its priority, and returns once
    /// the provider has answered; the outcome is on the notification row. For Admin > Diagnostics,
    /// where the administrator is waiting to hear whether email works.
    /// </summary>
    Task<Guid> SendEmailNowAsync(
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        string? subjectPrefix = null,
        Guid? recipientUserId = null,
        CancellationToken ct = default);

    Task<Guid> SendSmsAsync(
        NotificationType type,
        string recipientPhone,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        NotificationPriority priority = NotificationPriority.Normal,
        CancellationToken ct = default);

    /// <summary>
    /// Queues an email with stored files attached. The files are named by where they are stored and
    /// read at send time, so a retry sends the same ones.
    /// </summary>
    Task<Guid> SendEmailWithAttachmentsAsync(
        NotificationType type,
        string recipientEmail,
        string recipientName,
        string templateCode,
        Dictionary<string, string> variables,
        IReadOnlyList<Domain.Aggregates.Notification.NotificationAttachment> attachments,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        CancellationToken ct = default);

    Task ProcessPendingAsync(CancellationToken ct = default);
    Task ProcessRetriesAsync(CancellationToken ct = default);
    Task ProcessScheduledAsync(CancellationToken ct = default);
}
