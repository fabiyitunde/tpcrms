using System.Security.Cryptography;
using CRMS.Application.Common;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Commodity;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace CRMS.Application.Commodity;

internal static class CommodityGate
{
    public static string ProgrammeOf(string? programme) => SwitchProgrammes.Canonical(programme) ?? SwitchProgrammes.Rhshf;

    public const string VerificationOff = "Warehouse receipt verification is not switched on for this programme.";
    public const string ValuationOff = "Commodity valuation is not switched on for this programme.";
    public const string PledgesOff = "Warehouse receipt pledges are not switched on for this programme.";

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

// ── Register a receipt ──────────────────────────────────────────────────────────────────────────

public sealed record RegisterWarehouseReceiptCommand(string ExchangeCode, string ReceiptNumber, string? Programme, string? GmpBatchReference,
    string OwnerPartyId, string OwnerName, string Commodity, string Grade, decimal DeclaredTonnes, string? ExpectedWarehouseCode,
    string? CorrelationId, Guid UserId, string UserName) : IRequest<ApplicationResult<WarehouseReceiptDto>>;

/// <summary>
/// Registers an e-WR for verification. The receipt key (exchange and number) is unique, so the same receipt is
/// never registered twice (EWR-006): the same registration sent again returns the record; a different one under
/// the same number is refused and raised as a duplicate.
/// </summary>
public class RegisterWarehouseReceiptHandler : IRequestHandler<RegisterWarehouseReceiptCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public RegisterWarehouseReceiptHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches,
        CommodityExceptionWriter exceptions, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(RegisterWarehouseReceiptCommand c, CancellationToken ct = default)
    {
        var programme = CommodityGate.ProgrammeOf(c.Programme);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        if (string.IsNullOrWhiteSpace(c.ExchangeCode) || string.IsNullOrWhiteSpace(c.ReceiptNumber))
            return ApplicationResult<WarehouseReceiptDto>.Failure("The exchange and the receipt number are required.");

        var now = _clock.GetUtcNow().UtcDateTime;
        var key = CommodityMath.ReceiptKey(c.ExchangeCode, c.ReceiptNumber);
        var existing = await _repo.GetReceiptByKeyAsync(key, ct);
        if (existing is not null)
            return await AnswerExistingAsync(existing, c, now, ct);

        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var r = WarehouseReceiptVerification.Register(c.ExchangeCode, c.ReceiptNumber, programme, c.GmpBatchReference, c.OwnerPartyId,
            c.OwnerName, c.Commodity, c.Grade, c.DeclaredTonnes, c.ExpectedWarehouseCode, c.CorrelationId ?? string.Empty, c.UserId, c.UserName,
            roles, now);
        if (r.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(r.Error);
        await _repo.AddReceiptAsync(r.Value, ct);
        if (await _repo.TrySaveAsync(ct))
            return ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r.Value));

        // Someone registered the same receipt at the same moment: the unique key kept one.
        var winner = await _repo.GetReceiptByKeyAsync(key, ct);
        return winner is null
            ? ApplicationResult<WarehouseReceiptDto>.Failure("The receipt could not be saved. Try again.")
            : await AnswerExistingAsync(winner, c, now, ct);
    }

    private async Task<ApplicationResult<WarehouseReceiptDto>> AnswerExistingAsync(WarehouseReceiptVerification existing,
        RegisterWarehouseReceiptCommand c, DateTime now, CancellationToken ct)
    {
        if (existing.IsSameRegistration(c.OwnerPartyId, c.Commodity, c.DeclaredTonnes, c.GmpBatchReference))
            return ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(existing));

        var detail = $"Receipt {existing.ReceiptKey} is already registered for {existing.OwnerPartyId} ({existing.DeclaredTonnes:0.###} MT " +
                     $"{existing.Commodity}, batch {existing.GmpBatchReference ?? "none"}); a second registration for {c.OwnerPartyId.Trim()} " +
                     $"({c.DeclaredTonnes:0.###} MT, batch {c.GmpBatchReference ?? "none"}) was refused. The same receipt's grain is never counted twice.";
        existing.RecordDuplicateRefused(detail, c.UserId, c.UserName, now);
        await _exceptions.RaiseAsync(existing, ServicingExceptionType.ReceiptDuplicate, existing.OwnerPartyId, c.OwnerPartyId.Trim(), detail, now, ct);
        await _repo.TrySaveAsync(ct);
        return ApplicationResult<WarehouseReceiptDto>.Failure(detail);
    }
}

// ── Verify with the exchange ────────────────────────────────────────────────────────────────────

public sealed record VerifyReceiptWithExchangeCommand(Guid ReceiptId, Guid UserId, string UserName) : IRequest<ApplicationResult<WarehouseReceiptDto>>;

/// <summary>
/// Asks the exchange's adapter about the receipt (Verify warehouse receipt, Revalidate receipt). Its facts are
/// judged as a manual verification's are. No answer in time leaves it pending, never verified (EWR-010); an
/// answer that cannot be relied on is treated as none; an exchange with no interface needs a manual verification.
/// </summary>
public class VerifyReceiptWithExchangeHandler : IRequestHandler<VerifyReceiptWithExchangeCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IExchangeReceiptVerifiers _verifiers;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly CommoditySettings _settings;
    private readonly IServicingPolicy _policy;
    private readonly ILogger<VerifyReceiptWithExchangeHandler> _logger;
    private readonly TimeProvider _clock;

    public VerifyReceiptWithExchangeHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches,
        IExchangeReceiptVerifiers verifiers, CommodityExceptionWriter exceptions, CommoditySettings settings, IServicingPolicy policy,
        ILogger<VerifyReceiptWithExchangeHandler> logger, TimeProvider? clock = null)
    {
        _policy = policy;
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _verifiers = verifiers;
        _exceptions = exceptions;
        _settings = settings;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(VerifyReceiptWithExchangeCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<WarehouseReceiptDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers) && !CommodityRoles.Holds(roles, CommodityRoles.VerificationCheckers))
            return ApplicationResult<WarehouseReceiptDto>.Failure("Only Internal Control can ask an exchange to verify a receipt.");
        if (r.PendingAction != ReceiptPendingAction.None)
            return ApplicationResult<WarehouseReceiptDto>.Failure("A step is waiting for a second officer on this receipt. Have it decided first.");

        var verifier = _verifiers.For(r.ExchangeCode);
        if (!verifier.Capabilities.HasFlag(ExchangeCapabilities.ReceiptVerification))
            return ApplicationResult<WarehouseReceiptDto>.Failure(ExchangeReceiptAnswer.Unsupported(r.ExchangeCode).Detail!);

        ExchangeReceiptAnswer answer;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _settings.ExchangeTimeoutSeconds)));
            try
            {
                answer = await verifier.VerifyAsync(new ExchangeReceiptQuery(r.ExchangeCode, r.ReceiptNumber, r.OwnerPartyId, r.Commodity,
                    r.CorrelationId), timeout.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or HttpRequestException)
            {
                _logger.LogWarning(ex, "Exchange {Exchange} did not answer for receipt {Receipt}", r.ExchangeCode, r.ReceiptKey);
                answer = new ExchangeReceiptAnswer(ExchangeAnswerOutcome.Unavailable, null, null, null, $"{r.ExchangeCode} did not answer in time.");
            }
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        switch (answer.Outcome)
        {
            case ExchangeAnswerOutcome.Unavailable:
                r.RecordExchangeUnavailable(answer.Detail ?? "The exchange could not be reached.", now);
                await _exceptions.RaiseAsync(r, [new ReceiptFinding(ReceiptFindingType.ExchangeUnavailable, answer.Detail ?? "The exchange could not be reached.")], now, ct);
                break;
            case ExchangeAnswerOutcome.InvalidResponse:
            case ExchangeAnswerOutcome.Found when answer.Facts is null || !WarehouseReceiptVerification.IsSha256(answer.AnswerSha256):
                var why = answer.Detail ?? "The exchange's answer could not be relied on.";
                r.RecordExchangeInvalidResponse(why, answer.AnswerSha256, now);
                await _exceptions.RaiseAsync(r, [new ReceiptFinding(ReceiptFindingType.InvalidProviderResponse, why)], now, ct);
                break;
            case ExchangeAnswerOutcome.NotFound:
                var notFound = r.RecordExchangeNotFound(answer.AnswerSha256, answer.Reference, now);
                await _exceptions.RaiseAsync(r, notFound.Findings, now, ct);
                break;
            case ExchangeAnswerOutcome.Found:
                var priced = await _repo.AnyApprovedPriceForGradeAsync(r.Programme, r.Commodity, CommodityMath.Normalise(answer.Facts!.Grade), ct);
                var eval = r.ApplyExchangeFacts(answer.Facts, answer.AnswerSha256!, answer.Reference, priced, now);
                await VerificationValuation.FixAsync(_repo, _policy, r, now, ct);
                await _exceptions.RaiseAsync(r, eval.Findings, now, ct);
                break;
            default:
                return ApplicationResult<WarehouseReceiptDto>.Failure(answer.Detail ?? "This exchange cannot verify receipts. Record a manual verification.");
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r))
            : ApplicationResult<WarehouseReceiptDto>.Failure("The receipt changed while the exchange was asked. Reload and try again.");
    }
}

// ── Manual verification ─────────────────────────────────────────────────────────────────────────

public sealed record RecordManualReceiptVerificationCommand(Guid ReceiptId, ReceiptRegistryStatus RegistryStatus, ReceiptOwnershipStatus Ownership,
    ReceiptEncumbranceStatus Encumbrance, string Commodity, string Grade, string? WarehouseCode, decimal AcceptedTonnes, decimal? DeliveredTonnes,
    DateOnly? IssueDate, DateOnly? ExpiryDate, string? ExternalReference, string EvidenceFileName, string EvidenceContentType,
    byte[] EvidenceContent, Guid UserId, string UserName) : IRequest<ApplicationResult<WarehouseReceiptDto>>;

/// <summary>
/// The first officer records what the receipt shows and the evidence it was checked against (§2: an approved
/// evidence-based workflow where the exchange offers no interface). The evidence is stored and its SHA-256
/// kept with the verification; nothing is verified until a second officer confirms it.
/// </summary>
public class RecordManualReceiptVerificationHandler : IRequestHandler<RecordManualReceiptVerificationCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly IFileStorageService _storage;
    private readonly CommoditySettings _settings;
    private readonly TimeProvider _clock;

    public RecordManualReceiptVerificationHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches,
        IFileStorageService storage, CommoditySettings settings, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _storage = storage;
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(RecordManualReceiptVerificationCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<WarehouseReceiptDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        if (c.EvidenceContent is not { Length: > 0 })
            return ApplicationResult<WarehouseReceiptDto>.Failure("Attach the evidence the receipt was checked against.");

        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var sha = CommodityGate.Sha256(c.EvidenceContent);
        var facts = new ReceiptFacts(c.RegistryStatus, c.Ownership, c.Encumbrance, c.Commodity, c.Grade, c.WarehouseCode, c.AcceptedTonnes,
            c.IssueDate, c.ExpiryDate, c.DeliveredTonnes, c.ExternalReference);
        var now = _clock.GetUtcNow().UtcDateTime;
        // Checked before anything is stored, so a plainly refused verification leaves no file behind.
        if (!CommodityRoles.Holds(roles, CommodityRoles.VerificationMakers))
            return ApplicationResult<WarehouseReceiptDto>.Failure("Only an IC maker can record a manual verification.");
        if (r.PendingAction != ReceiptPendingAction.None)
            return ApplicationResult<WarehouseReceiptDto>.Failure("A step is already waiting for a second officer on this receipt. Have it decided first.");
        if (r.ExchangeRefused)
            return ApplicationResult<WarehouseReceiptDto>.Failure($"{r.ExchangeCode} itself refused this receipt ({r.HoldReason}). A manual verification cannot override the exchange.");

        var ext = Path.GetExtension(c.EvidenceFileName);
        var stored = await _storage.UploadAsync(_settings.EvidenceContainer, $"{r.ExchangeCode}/{r.ReceiptNumber}/{sha}{ext}", c.EvidenceContent,
            string.IsNullOrWhiteSpace(c.EvidenceContentType) ? "application/octet-stream" : c.EvidenceContentType, ct);
        var recorded = r.RecordManualVerification(facts, sha, stored, c.UserId, c.UserName, roles, now);
        if (recorded.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(recorded.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r))
            : ApplicationResult<WarehouseReceiptDto>.Failure("The receipt changed while you were recording. Reload and try again.");
    }
}

public sealed record DecideManualReceiptVerificationCommand(Guid ReceiptId, bool Confirm, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<WarehouseReceiptDto>>;

/// <summary>
/// The second officer confirms or turns down a recorded verification. Confirming judges the facts: verified,
/// held (wrong owner, encumbered, disputed, wrong warehouse, quantity), rejected (wrong commodity, an unpriced
/// grade) or ineligible (cancelled, expired); every finding goes to the exception register.
/// </summary>
public class DecideManualReceiptVerificationHandler : IRequestHandler<DecideManualReceiptVerificationCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    private readonly IServicingPolicy _policy;

    public DecideManualReceiptVerificationHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches,
        CommodityExceptionWriter exceptions, IServicingPolicy policy, TimeProvider? clock = null)
    {
        _policy = policy;
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(DecideManualReceiptVerificationCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<WarehouseReceiptDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        if (c.Confirm)
        {
            var grade = r.PendingFacts?.Grade;
            var priced = grade is not null && await _repo.AnyApprovedPriceForGradeAsync(r.Programme, r.Commodity, CommodityMath.Normalise(grade), ct);
            var confirmed = r.ConfirmManualVerification(c.UserId, c.UserName, roles, priced, now, c.RowVersion);
            if (confirmed.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(confirmed.Error);
            await VerificationValuation.FixAsync(_repo, _policy, r, now, ct);
            await _exceptions.RaiseAsync(r, confirmed.Value.Findings, now, ct);
        }
        else
        {
            var rejected = r.RejectManualVerification(c.UserId, c.UserName, roles, c.Note ?? string.Empty, now, c.RowVersion);
            if (rejected.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(rejected.Error);
        }
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r))
            : ApplicationResult<WarehouseReceiptDto>.Failure("The receipt changed while you were deciding. Reload and check it again.");
    }
}

// ── Reversal ────────────────────────────────────────────────────────────────────────────────────

public sealed record RequestReceiptReversalCommand(Guid ReceiptId, string Reason, Guid UserId, string UserName) : IRequest<ApplicationResult<WarehouseReceiptDto>>;

public sealed record DecideReceiptReversalCommand(Guid ReceiptId, bool Confirm, string? Note, int? RowVersion, Guid UserId, string UserName)
    : IRequest<ApplicationResult<WarehouseReceiptDto>>;

/// <summary>Asks for a verification to be withdrawn (one IC maker); refused while any of the receipt is allocated or pledged.</summary>
public class RequestReceiptReversalHandler : IRequestHandler<RequestReceiptReversalCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public RequestReceiptReversalHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(RequestReceiptReversalCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<WarehouseReceiptDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var pledged = await _repo.GetLivePledgeAsync(r.ReceiptKey, ct) is not null;
        var asked = r.RequestReversal(c.UserId, c.UserName, roles, c.Reason, pledged, _clock.GetUtcNow().UtcDateTime);
        if (asked.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(asked.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r))
            : ApplicationResult<WarehouseReceiptDto>.Failure("The receipt changed meanwhile. Reload and try again.");
    }
}

/// <summary>A second IC officer confirms or turns down the reversal. The receipt's history is kept whole (EWR-024).</summary>
public class DecideReceiptReversalHandler : IRequestHandler<DecideReceiptReversalCommand, ApplicationResult<WarehouseReceiptDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IRoleRepository _roles;
    private readonly IFinancialSwitches _switches;
    private readonly TimeProvider _clock;

    public DecideReceiptReversalHandler(ICommodityRepository repo, IRoleRepository roles, IFinancialSwitches switches, TimeProvider? clock = null)
    {
        _repo = repo;
        _roles = roles;
        _switches = switches;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<WarehouseReceiptDto>> Handle(DecideReceiptReversalCommand c, CancellationToken ct = default)
    {
        var r = await _repo.GetReceiptAsync(c.ReceiptId, ct);
        if (r is null) return ApplicationResult<WarehouseReceiptDto>.Failure("There is no such receipt.");
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, r.Programme, null, ct))
            return ApplicationResult<WarehouseReceiptDto>.Failure(CommodityGate.VerificationOff);
        var roles = await CommodityAccess.RolesAsync(_roles, c.UserId, ct);
        var decided = r.DecideReversal(c.Confirm, c.UserId, c.UserName, roles, c.Note, _clock.GetUtcNow().UtcDateTime, c.RowVersion);
        if (decided.IsFailure) return ApplicationResult<WarehouseReceiptDto>.Failure(decided.Error);
        return await _repo.TrySaveAsync(ct)
            ? ApplicationResult<WarehouseReceiptDto>.Success(WarehouseReceiptDto.From(r))
            : ApplicationResult<WarehouseReceiptDto>.Failure("The receipt changed meanwhile. Reload and check it again.");
    }
}

// ── Status notices relayed by the portal (EWR-011, EWR-012) ─────────────────────────────────────

public sealed record ApplyReceiptStatusNoticeCommand(string Source, string EventId, string ExchangeCode, string ReceiptNumber, long Sequence,
    DateTime OccurredAt, ReceiptRegistryStatus? RegistryStatus, ReceiptEncumbranceStatus? EncumbranceStatus, string PayloadSha256)
    : IRequest<ApplicationResult<ReceiptNoticeResultDto>>;

/// <summary>
/// Applies an exchange's receipt status notice, once. The (source, event id) pair is held unique: a repeat is
/// answered with the first outcome and changes nothing (EWR-011). A notice older than the last one applied is
/// kept but not applied over newer state (EWR-012). A notice never verifies a receipt.
/// </summary>
public class ApplyReceiptStatusNoticeHandler : IRequestHandler<ApplyReceiptStatusNoticeCommand, ApplicationResult<ReceiptNoticeResultDto>>
{
    private readonly ICommodityRepository _repo;
    private readonly IFinancialSwitches _switches;
    private readonly CommodityExceptionWriter _exceptions;
    private readonly TimeProvider _clock;

    public ApplyReceiptStatusNoticeHandler(ICommodityRepository repo, IFinancialSwitches switches, CommodityExceptionWriter exceptions,
        TimeProvider? clock = null)
    {
        _repo = repo;
        _switches = switches;
        _exceptions = exceptions;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ApplicationResult<ReceiptNoticeResultDto>> Handle(ApplyReceiptStatusNoticeCommand c, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(c.Source) || string.IsNullOrWhiteSpace(c.EventId) || string.IsNullOrWhiteSpace(c.ExchangeCode)
            || string.IsNullOrWhiteSpace(c.ReceiptNumber))
            return ApplicationResult<ReceiptNoticeResultDto>.Failure("source, eventId, exchangeCode and receiptNumber are required.");
        if (c.Sequence < 0)
            return ApplicationResult<ReceiptNoticeResultDto>.Failure("sequence cannot be negative.");

        var key = CommodityMath.ReceiptKey(c.ExchangeCode, c.ReceiptNumber);
        var receipt = await _repo.GetReceiptByKeyAsync(key, ct);
        if (!await _switches.IsOnAsync(FinancialSwitchNames.CommodityReceiptVerificationEnabled, receipt?.Programme ?? SwitchProgrammes.Rhshf, null, ct))
            return ApplicationResult<ReceiptNoticeResultDto>.Failure(CommodityGate.VerificationOff);

        var seen = await _repo.GetNoticeAsync(CommodityMath.Normalise(c.Source), c.EventId.Trim(), ct);
        if (seen is not null)
            return ApplicationResult<ReceiptNoticeResultDto>.Success(new(seen.Outcome.ToString(), true, receipt?.Status.ToString(), seen.Detail));

        var now = _clock.GetUtcNow().UtcDateTime;
        ReceiptNoticeOutcome outcome;
        string? detail;
        if (receipt is null)
        {
            outcome = ReceiptNoticeOutcome.UnknownReceipt;
            detail = $"The CRMS holds no receipt {key}; the notice is kept.";
        }
        else
        {
            var (o, findings) = receipt.ApplyNotice(c.Sequence, c.RegistryStatus, c.EncumbranceStatus, CommodityMath.Normalise(c.Source), c.EventId.Trim(), now);
            outcome = o;
            detail = o == ReceiptNoticeOutcome.OutOfOrder ? "Older than the last notice applied; kept, not applied." : $"Receipt now {receipt.Status}.";
            await _exceptions.RaiseAsync(receipt, findings, now, ct);
        }
        await _repo.AddNoticeAsync(ReceiptStatusNotice.Record(c.Source, c.EventId, key, c.Sequence, c.OccurredAt, c.RegistryStatus,
            c.EncumbranceStatus, c.PayloadSha256, outcome, detail, now), ct);
        if (await _repo.TrySaveAsync(ct))
            return ApplicationResult<ReceiptNoticeResultDto>.Success(new(outcome.ToString(), false, receipt?.Status.ToString(), detail));

        // The same notice arrived twice at once: the unique (source, event id) kept the first.
        var first = await _repo.GetNoticeAsync(CommodityMath.Normalise(c.Source), c.EventId.Trim(), ct);
        var current = await _repo.GetReceiptByKeyAsync(key, ct);
        return first is null
            ? ApplicationResult<ReceiptNoticeResultDto>.Failure("The receipt changed while the notice was applied. Send it again.")
            : ApplicationResult<ReceiptNoticeResultDto>.Success(new(first.Outcome.ToString(), true, current?.Status.ToString(), first.Detail));
    }
}
