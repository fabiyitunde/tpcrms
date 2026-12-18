using CRMS.Domain.Common;
using CRMS.Domain.Enums;

namespace CRMS.Domain.Aggregates.Notification;

/// <summary>
/// Represents a notification to be sent to a recipient.
/// Tracks delivery status across multiple channels.
/// </summary>
public class Notification : AggregateRoot
{
    public NotificationType Type { get; private set; }
    public NotificationChannel Channel { get; private set; }
    public NotificationPriority Priority { get; private set; }
    public NotificationStatus Status { get; private set; }
    
    // Recipient
    public Guid? RecipientUserId { get; private set; }
    public string RecipientName { get; private set; } = string.Empty;
    public string RecipientAddress { get; private set; } = string.Empty; // Email, phone, etc.
    
    // Content
    public string TemplateCode { get; private set; } = string.Empty;
    public string Subject { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;
    public string? BodyHtml { get; private set; }
    
    // Context
    public Guid? LoanApplicationId { get; private set; }
    public string? LoanApplicationNumber { get; private set; }
    public string? ContextData { get; private set; } // JSON for template variables

    /// <summary>
    /// Where an in-app notification takes the reader when clicked: a path inside the intranet such as
    /// <c>/namp/{id}</c>. Null for channels that carry their link in the body.
    /// </summary>
    public string? ActionUrl { get; private set; }

    /// <summary>
    /// Files sent with an email, as JSON (<see cref="NotificationAttachment"/>). Only where they are
    /// stored is kept, not the files: the sender reads them from storage at each attempt, so a retry
    /// sends the same documents and the table never holds the PDFs. Null for an email with none.
    /// </summary>
    public string? Attachments { get; private set; }

    public IReadOnlyList<NotificationAttachment> GetAttachments() =>
        string.IsNullOrWhiteSpace(Attachments)
            ? []
            : System.Text.Json.JsonSerializer.Deserialize<List<NotificationAttachment>>(Attachments) ?? [];

    // Delivery tracking
    public DateTime? ScheduledAt { get; private set; }
    public DateTime? SentAt { get; private set; }
    public DateTime? DeliveredAt { get; private set; }
    public DateTime? ReadAt { get; private set; }
    public DateTime? FailedAt { get; private set; }
    public string? FailureReason { get; private set; }
    public int RetryCount { get; private set; }
    public int MaxRetries { get; private set; } = 3;
    public DateTime? NextRetryAt { get; private set; }
    
    // External reference
    public string? ExternalMessageId { get; private set; }
    public string? ProviderName { get; private set; }
    public string? ProviderResponse { get; private set; }

    private Notification() { }

    public static Result<Notification> Create(
        NotificationType type,
        NotificationChannel channel,
        NotificationPriority priority,
        string recipientName,
        string recipientAddress,
        string templateCode,
        string subject,
        string body,
        string? bodyHtml = null,
        Guid? recipientUserId = null,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null,
        string? contextData = null,
        DateTime? scheduledAt = null,
        IReadOnlyList<NotificationAttachment>? attachments = null)
    {
        if (string.IsNullOrWhiteSpace(recipientAddress))
            return Result.Failure<Notification>("Recipient address is required");

        if (string.IsNullOrWhiteSpace(subject) && channel == NotificationChannel.Email)
            return Result.Failure<Notification>("Subject is required for email notifications");

        if (string.IsNullOrWhiteSpace(body))
            return Result.Failure<Notification>("Body is required");

        var notification = new Notification
        {
            Type = type,
            Channel = channel,
            Priority = priority,
            Status = scheduledAt.HasValue ? NotificationStatus.Scheduled : NotificationStatus.Pending,
            RecipientUserId = recipientUserId,
            RecipientName = recipientName,
            RecipientAddress = recipientAddress,
            TemplateCode = templateCode,
            Subject = subject,
            Body = body,
            BodyHtml = bodyHtml,
            LoanApplicationId = loanApplicationId,
            LoanApplicationNumber = loanApplicationNumber,
            ContextData = contextData,
            ScheduledAt = scheduledAt,
            Attachments = attachments is { Count: > 0 } ? System.Text.Json.JsonSerializer.Serialize(attachments) : null
        };

        notification.AddDomainEvent(new NotificationCreatedEvent(
            notification.Id, type, channel, recipientAddress, loanApplicationId));

        return Result.Success(notification);
    }

    /// <summary>
    /// A notification shown on the intranet's bell. There is nothing to send, so it is born
    /// <see cref="NotificationStatus.Delivered"/> and the only state left is read or unread. The
    /// email worker only picks up Pending rows, so it never sees these.
    /// </summary>
    public static Result<Notification> CreateInApp(
        NotificationType type,
        NotificationPriority priority,
        Guid recipientUserId,
        string recipientName,
        string title,
        string message,
        string? actionUrl,
        Guid? loanApplicationId = null,
        string? loanApplicationNumber = null)
    {
        if (recipientUserId == Guid.Empty)
            return Result.Failure<Notification>("An in-app notification needs a recipient user");

        if (string.IsNullOrWhiteSpace(title))
            return Result.Failure<Notification>("Title is required");

        if (string.IsNullOrWhiteSpace(message))
            return Result.Failure<Notification>("Message is required");

        var now = DateTime.UtcNow;
        var notification = new Notification
        {
            Type = type,
            Channel = NotificationChannel.InApp,
            Priority = priority,
            Status = NotificationStatus.Delivered,
            RecipientUserId = recipientUserId,
            RecipientName = recipientName,
            RecipientAddress = recipientUserId.ToString(),
            TemplateCode = "IN_APP",
            Subject = title,
            Body = message,
            ActionUrl = actionUrl,
            LoanApplicationId = loanApplicationId,
            LoanApplicationNumber = loanApplicationNumber,
            SentAt = now,
            DeliveredAt = now,
        };

        return Result.Success(notification);
    }

    public Result MarkAsSending()
    {
        if (Status != NotificationStatus.Pending && Status != NotificationStatus.Scheduled && Status != NotificationStatus.Retry)
            return Result.Failure("Notification is not in a sendable state");

        Status = NotificationStatus.Sending;
        return Result.Success();
    }

    public Result MarkAsSent(string? externalMessageId = null, string? providerName = null, string? providerResponse = null)
    {
        if (Status != NotificationStatus.Sending)
            return Result.Failure("Notification is not being sent");

        Status = NotificationStatus.Sent;
        SentAt = DateTime.UtcNow;
        ExternalMessageId = externalMessageId;
        ProviderName = providerName;
        ProviderResponse = providerResponse;

        AddDomainEvent(new NotificationSentEvent(Id, Channel, RecipientAddress, ExternalMessageId));

        return Result.Success();
    }

    public Result MarkAsDelivered(DateTime? deliveredAt = null)
    {
        if (Status != NotificationStatus.Sent)
            return Result.Failure("Notification has not been sent");

        Status = NotificationStatus.Delivered;
        DeliveredAt = deliveredAt ?? DateTime.UtcNow;

        AddDomainEvent(new NotificationDeliveredEvent(Id, Channel, RecipientAddress));

        return Result.Success();
    }

    public Result MarkAsRead(DateTime? readAt = null)
    {
        if (Status != NotificationStatus.Delivered && Status != NotificationStatus.Sent)
            return Result.Failure("Notification has not been delivered");

        Status = NotificationStatus.Read;
        ReadAt = readAt ?? DateTime.UtcNow;

        return Result.Success();
    }

    public Result MarkAsFailed(string reason, bool canRetry = true)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure("Failure reason is required");

        FailedAt = DateTime.UtcNow;
        FailureReason = reason;

        if (canRetry && RetryCount < MaxRetries)
        {
            Status = NotificationStatus.Retry;
            RetryCount++;
            // Exponential backoff: 1min, 5min, 25min (base 5^retryCount minutes)
            var backoffMinutes = Math.Pow(5, RetryCount);
            NextRetryAt = DateTime.UtcNow.AddMinutes(backoffMinutes);
        }
        else
        {
            Status = NotificationStatus.Failed;
            NextRetryAt = null;
            AddDomainEvent(new NotificationFailedEvent(Id, Channel, RecipientAddress, reason));
        }

        return Result.Success();
    }

    /// <summary>
    /// Puts a notification that is stuck in Sending back in the queue. A send has two writes around
    /// it (Sending, then Sent or Failed); a process that dies between them leaves the row in Sending,
    /// which nothing ever picks up again. The provider may or may not have accepted the message, so
    /// this is an administrator's call, taken knowing a duplicate is possible.
    /// </summary>
    public Result ReturnToQueue()
    {
        if (Status != NotificationStatus.Sending)
            return Result.Failure("Only a notification stuck in Sending can be returned to the queue");

        Status = NotificationStatus.Pending;
        NextRetryAt = null;
        return Result.Success();
    }

    public Result Cancel(string reason)
    {
        if (Status == NotificationStatus.Sent || Status == NotificationStatus.Delivered || Status == NotificationStatus.Read)
            return Result.Failure("Cannot cancel a notification that has already been sent");

        Status = NotificationStatus.Cancelled;
        FailureReason = $"Cancelled: {reason}";

        return Result.Success();
    }

    public bool CanRetry => Status == NotificationStatus.Retry && RetryCount < MaxRetries;
    public bool IsPending => Status == NotificationStatus.Pending || Status == NotificationStatus.Scheduled || Status == NotificationStatus.Retry;
}

// Domain Events
public record NotificationCreatedEvent(
    Guid NotificationId, NotificationType Type, NotificationChannel Channel, 
    string RecipientAddress, Guid? LoanApplicationId) : DomainEvent;

public record NotificationSentEvent(
    Guid NotificationId, NotificationChannel Channel, string RecipientAddress, 
    string? ExternalMessageId) : DomainEvent;

public record NotificationDeliveredEvent(
    Guid NotificationId, NotificationChannel Channel, string RecipientAddress) : DomainEvent;

public record NotificationFailedEvent(
    Guid NotificationId, NotificationChannel Channel, string RecipientAddress, 
    string FailureReason) : DomainEvent;

/// <summary>A stored file sent with an email: where it is kept, and the name and type it is sent under.</summary>
public record NotificationAttachment(string StoragePath, string FileName, string ContentType);
