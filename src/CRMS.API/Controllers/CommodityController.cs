using System.Security.Claims;
using CRMS.API.OpenApi;
using CRMS.Application.Commodity;
using CRMS.Domain.Aggregates.Commodity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.API.Controllers;

/// <summary>
/// Warehouse receipts and commodity valuation (CRMS-LR-008): e-WR verification, by an exchange where it has an
/// interface and otherwise by one IC officer with a second confirming, the two-person commodity prices, the
/// valuation of each GMP allocation (CRMS-LR-007) at the approved price, approved by a second FC officer, and receipts pledged as loan
/// security. Every role is read from the database at the moment of the call; an administrator role gives nothing
/// here. Nothing here moves money or changes a loan: a grain offset is posted only through the posting workflow.
/// </summary>
[ApiController]
[Authorize]
[Route("api/crms/commodity")]
public class CommodityController : ControllerBase
{
    private readonly RegisterWarehouseReceiptHandler _register;
    private readonly VerifyReceiptWithExchangeHandler _verify;
    private readonly RecordManualReceiptVerificationHandler _record;
    private readonly DecideManualReceiptVerificationHandler _decideManual;
    private readonly RequestReceiptReversalHandler _reverse;
    private readonly DecideReceiptReversalHandler _decideReversal;
    private readonly GetWarehouseReceiptsHandler _receipts;
    private readonly GetReceiptHistoryHandler _history;
    private readonly GetReceiptEligibilityHandler _eligibility;
    private readonly ProposeCommodityPriceHandler _propose;
    private readonly DecideCommodityPriceHandler _decidePrice;
    private readonly GetCommodityPricesHandler _prices;
    private readonly PreviewCommodityValuationHandler _preview;
    private readonly RequestCommodityValuationHandler _value;
    private readonly DecideCommodityValuationHandler _decideValuation;
    private readonly RequestValuationReleaseHandler _release;
    private readonly DecideValuationReleaseHandler _decideRelease;
    private readonly RequestReceiptPledgeHandler _pledge;
    private readonly ReceiptPledgeDecisionHandler _pledgeDecision;
    private readonly ReconcileCommodityReceiptsHandler _reconcile;

    public CommodityController(RegisterWarehouseReceiptHandler register, VerifyReceiptWithExchangeHandler verify,
        RecordManualReceiptVerificationHandler record, DecideManualReceiptVerificationHandler decideManual, RequestReceiptReversalHandler reverse,
        DecideReceiptReversalHandler decideReversal, GetWarehouseReceiptsHandler receipts, GetReceiptHistoryHandler history,
        GetReceiptEligibilityHandler eligibility, ProposeCommodityPriceHandler propose, DecideCommodityPriceHandler decidePrice,
        GetCommodityPricesHandler prices, PreviewCommodityValuationHandler preview, RequestCommodityValuationHandler value,
        DecideCommodityValuationHandler decideValuation, RequestValuationReleaseHandler release, DecideValuationReleaseHandler decideRelease,
        RequestReceiptPledgeHandler pledge, ReceiptPledgeDecisionHandler pledgeDecision, ReconcileCommodityReceiptsHandler reconcile)
    {
        _register = register;
        _verify = verify;
        _record = record;
        _decideManual = decideManual;
        _reverse = reverse;
        _decideReversal = decideReversal;
        _receipts = receipts;
        _history = history;
        _eligibility = eligibility;
        _propose = propose;
        _decidePrice = decidePrice;
        _prices = prices;
        _preview = preview;
        _value = value;
        _decideValuation = decideValuation;
        _release = release;
        _decideRelease = decideRelease;
        _pledge = pledge;
        _pledgeDecision = pledgeDecision;
        _reconcile = reconcile;
    }

    // ── Receipts ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Register a warehouse receipt for verification.</summary>
    /// <remarks>
    /// IC maker. The receipt is identified by its exchange and number together, which the CRMS holds unique: the same
    /// registration sent again returns the record, and a different one under the same number is refused and raised as a
    /// duplicate receipt, so its grain is never counted twice. It starts as PendingVerification.
    /// </remarks>
    [HttpPost("receipts")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register([FromBody] RegisterReceiptRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _register.Handle(new RegisterWarehouseReceiptCommand(body.ExchangeCode, body.ReceiptNumber, body.Programme,
            body.GmpBatchReference, body.OwnerPartyId, body.OwnerName, body.Commodity, body.Grade, body.DeclaredTonnes, body.ExpectedWarehouseCode,
            body.CorrelationId, u.Id, u.Name), ct));
    }

    /// <summary>Warehouse receipts.</summary>
    /// <remarks>Newest first, optionally for one FAC (`ownerPartyId`) or one status. IC, FC, risk, GM Finance and audit.</remarks>
    [HttpGet("receipts")]
    [ProducesResponseType(typeof(List<WarehouseReceiptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Receipts([FromQuery] string? ownerPartyId, [FromQuery] ReceiptVerificationStatus? status, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _receipts.Handle(new GetWarehouseReceiptsQuery(u.Id, ownerPartyId, status), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>A receipt's whole history.</summary>
    /// <remarks>
    /// The receipt, every step in order with the quantities as they stood and the evidence fingerprint, every allocation with its
    /// valuation as fixed, every pledge, every exchange notice, and the quantity identity (accepted = cash + offset + unallocated)
    /// worked out from the valuations. Nothing in it is ever changed afterwards.
    /// </remarks>
    [HttpGet("receipts/{id:guid}")]
    [ProducesResponseType(typeof(ReceiptHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> History(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _history.Handle(new GetReceiptHistoryQuery(id, u.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Whether a receipt's grain may be allocated now.</summary>
    /// <remarks>Verified, verified within the freshness window, not pledged, and how many tonnes are free. Use it to revalidate before settlement.</remarks>
    [HttpGet("receipts/eligibility")]
    [ProducesResponseType(typeof(ReceiptEligibilityDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Eligibility([FromQuery] string exchangeCode, [FromQuery] string receiptNumber, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _eligibility.Handle(new GetReceiptEligibilityQuery(exchangeCode, receiptNumber, null, u.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : NotFound(Err(r.Error!));
    }

    /// <summary>Ask the exchange to verify a receipt.</summary>
    /// <remarks>
    /// IC. Uses the exchange's own interface where the CRMS has one; refused, with a pointer to manual verification, where it does
    /// not (today: every exchange). No answer in time leaves the receipt pending, never verified; an answer the CRMS cannot rely on
    /// counts as none. A successful HTTP answer is never itself a verification: only the facts it states are judged.
    /// </remarks>
    [HttpPost("receipts/{id:guid}/verify")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Verify(Guid id, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _verify.Handle(new VerifyReceiptWithExchangeCommand(id, u.Id, u.Name), ct));
    }

    /// <summary>Record a manual verification.</summary>
    /// <remarks>
    /// IC maker. What the receipt shows (registry status, entitlement, encumbrance, commodity, grade, warehouse, accepted and
    /// delivered tonnes, dates) and the evidence it was checked against, base64. The evidence is stored and its SHA-256 kept.
    /// Nothing is verified until a different IC checker confirms it, and it can never override an exchange's own refusal.
    /// </remarks>
    [HttpPost("receipts/{id:guid}/manual-verification")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RecordManual(Guid id, [FromBody] ManualVerificationRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        byte[] evidence;
        try { evidence = Convert.FromBase64String(body.EvidenceBase64 ?? string.Empty); }
        catch (FormatException) { return BadRequest(Err("evidenceBase64 is not base64.")); }
        return Answer(await _record.Handle(new RecordManualReceiptVerificationCommand(id, body.RegistryStatus, body.Ownership, body.Encumbrance,
            body.Commodity, body.Grade, body.WarehouseCode, body.AcceptedTonnes, body.DeliveredTonnes, body.IssueDate, body.ExpiryDate,
            body.ExternalReference, body.EvidenceFileName ?? "evidence", body.EvidenceContentType ?? "application/octet-stream", evidence, u.Id, u.Name), ct));
    }

    /// <summary>Confirm a recorded manual verification.</summary>
    /// <remarks>
    /// IC checker, never the officer who recorded it. The facts are judged: Verified; Held (owner, encumbrance, dispute, warehouse,
    /// quantity); Rejected (wrong commodity, a grade with no approved price); Ineligible (cancelled, expired). Each finding is raised
    /// in the exception register. Send `rowVersion` from the receipt you checked.
    /// </remarks>
    [HttpPost("receipts/{id:guid}/manual-verification/confirm")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> ConfirmManual(Guid id, [FromBody] CommodityDecisionRequest? body, CancellationToken ct) =>
        DecideManualAsync(id, true, body, ct);

    /// <summary>Turn a recorded manual verification down.</summary>
    /// <remarks>IC checker, never the officer who recorded it. A note is required; the receipt returns to where it was.</remarks>
    [HttpPost("receipts/{id:guid}/manual-verification/reject")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public Task<IActionResult> RejectManual(Guid id, [FromBody] CommodityDecisionRequest? body, CancellationToken ct) =>
        DecideManualAsync(id, false, body, ct);

    /// <summary>Ask for a verification to be reversed.</summary>
    /// <remarks>IC maker. Refused while any of the receipt is valued or pledged. The history is kept whole.</remarks>
    [HttpPost("receipts/{id:guid}/reversal")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RequestReversal(Guid id, [FromBody] CommodityReasonRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _reverse.Handle(new RequestReceiptReversalCommand(id, body.Reason ?? string.Empty, u.Id, u.Name), ct));
    }

    /// <summary>Confirm or turn down a reversal.</summary>
    /// <remarks>IC checker, never the officer who asked for it. `confirm` false needs a note.</remarks>
    [HttpPost("receipts/{id:guid}/reversal/decision")]
    [ProducesResponseType(typeof(WarehouseReceiptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideReversal(Guid id, [FromBody] CommodityConfirmRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _decideReversal.Handle(new DecideReceiptReversalCommand(id, body.Confirm, body.Note, body.RowVersion, u.Id, u.Name), ct));
    }

    /// <summary>Check every receipt's quantities against its valuations.</summary>
    /// <remarks>Raises a reconciliation difference for each receipt whose valued total does not match its valuations or passes what was accepted. Changes no quantity. Answers how many differ.</remarks>
    [HttpPost("receipts/reconcile")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Reconcile(CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _reconcile.Handle(new ReconcileCommodityReceiptsCommand(u.Id), ct);
        return r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));
    }

    // ── Prices ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Commodity prices.</summary>
    /// <remarks>Every version of every price line, the newest first within each line: pending, active, superseded and rejected.</remarks>
    [HttpGet("prices")]
    [ProducesResponseType(typeof(List<CommodityPriceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Prices([FromQuery] string? programme, [FromQuery] string? commodity, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        var r = await _prices.Handle(new GetCommodityPricesQuery(u.Id, programme, commodity), ct);
        return r.IsSuccess ? Ok(r.Data) : StatusCode(StatusCodes.Status403Forbidden, Err(r.Error!));
    }

    /// <summary>Propose a commodity price.</summary>
    /// <remarks>
    /// FC maker. One commodity, grade and route (OrdinarySale or LoanOffset) per line, in NGN per tonne, with its source, quote date
    /// and the dates it applies. It values nothing until a different FC checker approves it; a change is always a new version.
    /// </remarks>
    [HttpPost("prices")]
    [ProducesResponseType(typeof(CommodityPriceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Propose([FromBody] ProposePriceRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _propose.Handle(new ProposeCommodityPriceCommand(body.Programme, body.Commodity, body.Grade, body.Route,
            body.Currency ?? "NGN", body.PricePerTonne, body.PriceSource, body.SourceReference, body.PriceDate, body.EffectiveFrom, body.EffectiveTo,
            body.Reason, u.Id, u.Name), ct));
    }

    /// <summary>Approve or reject a proposed price.</summary>
    /// <remarks>FC checker, never the proposer. Approving supersedes the version in force: it stops the day before the new one starts.</remarks>
    [HttpPost("prices/{id:guid}/decision")]
    [ProducesResponseType(typeof(CommodityPriceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecidePrice(Guid id, [FromBody] CommodityApproveRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _decidePrice.Handle(new DecideCommodityPriceCommand(id, body.Approve, body.Note, body.RowVersion, u.Id, u.Name), ct));
    }

    // ── Valuation ───────────────────────────────────────────────────────────────────────────

    /// <summary>Preview a valuation.</summary>
    /// <remarks>What tonnes of a verified receipt would be worth on a route today: the approved price in force, gross, itemised adjustments and deductions, net. Stores and reserves nothing.</remarks>
    [HttpPost("receipts/{id:guid}/valuation-preview")]
    [ProducesResponseType(typeof(CommodityValuationPreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Preview(Guid id, [FromBody] ValuationRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _preview.Handle(new PreviewCommodityValuationQuery(id, body.Route, body.Tonnes, Lines(body.Lines), body.PriceVersionId, u.Id), ct));
    }

    /// <summary>Value a GMP allocation against its verified receipt.</summary>
    /// <remarks>
    /// FC maker. `grainAllocationId` is the CRMS's record of the allocation the portal sent (CRMS-LR-007); its route, tonnes, FAC
    /// and loan are taken from it, and it must name this receipt, of the same FAC. The receipt must be verified within the
    /// freshness window and not pledged. The value is fixed now from the approved price in force for the route and never worked
    /// out again; the tonnes are claimed on the receipt at once, so the same tonnes are never valued twice. A LoanOffset must be on
    /// an open loan of the grain's own FAC. The same allocation again returns its live valuation. Waits for a different FC
    /// checker; moves no money and caps nothing: the loan's reservation does that, against core banking's live outstanding.
    /// </remarks>
    [HttpPost("receipts/{id:guid}/valuations")]
    [ProducesResponseType(typeof(CommodityValuationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Value(Guid id, [FromBody] ValueAllocationRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _value.Handle(new RequestCommodityValuationCommand(body.GrainAllocationId, id, Lines(body.Lines), body.PriceVersionId,
            body.CorrelationId, u.Id, u.Name), ct));
    }

    /// <summary>Approve or reject a valuation.</summary>
    /// <remarks>
    /// FC checker, never the maker. The receipt must still be verified, fresh and not pledged, and an offset still on an open loan
    /// of the FAC. Rejecting returns the tonnes. Approving fixes the valuation's fingerprint and changes no loan; the offset is
    /// posted only through the posting workflow.
    /// </remarks>
    [HttpPost("valuations/{id:guid}/decision")]
    [ProducesResponseType(typeof(CommodityValuationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideValuation(Guid id, [FromBody] CommodityApproveRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _decideValuation.Handle(new DecideCommodityValuationCommand(id, body.Approve, body.Note, body.RowVersion, u.Id, u.Name), ct));
    }

    /// <summary>Ask for an approved valuation to be released.</summary>
    /// <remarks>FC maker, when its allocation was cancelled before settlement. A settled valuation is never released. The tonnes stay claimed until a second person confirms.</remarks>
    [HttpPost("valuations/{id:guid}/release")]
    [ProducesResponseType(typeof(CommodityValuationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Release(Guid id, [FromBody] CommodityReasonRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _release.Handle(new RequestValuationReleaseCommand(id, body.Reason ?? string.Empty, u.Id, u.Name), ct));
    }

    /// <summary>Confirm or turn down a valuation's release.</summary>
    /// <remarks>FC checker, never the person who asked. Confirming returns the tonnes to the receipt.</remarks>
    [HttpPost("valuations/{id:guid}/release/decision")]
    [ProducesResponseType(typeof(CommodityValuationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecideRelease(Guid id, [FromBody] CommodityConfirmRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _decideRelease.Handle(new DecideValuationReleaseCommand(id, body.Confirm, body.RowVersion, u.Id, u.Name), ct));
    }

    // ── Pledges ────────────────────────────────────────────────────────────────────────────────

    /// <summary>Record a receipt as security for a loan.</summary>
    /// <remarks>
    /// IC maker. The receipt must be verified within the freshness window, have nothing valued or allocated for settlement, and belong to the loan's own FAC.
    /// A receipt is pledged once; while the pledge is live none of it can be allocated. Waits for a different IC checker.
    /// </remarks>
    [HttpPost("receipts/{id:guid}/pledges")]
    [ProducesResponseType(typeof(ReceiptPledgeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Pledge(Guid id, [FromBody] PledgeRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _pledge.Handle(new RequestReceiptPledgeCommand(id, body.FacilityId, body.Tonnes, body.Reason ?? string.Empty, u.Id, u.Name), ct));
    }

    /// <summary>Approve or reject a pledge.</summary>
    /// <remarks>IC checker, never the officer who recorded it. Rejecting needs a note and frees the receipt.</remarks>
    [HttpPost("pledges/{id:guid}/decision")]
    [ProducesResponseType(typeof(ReceiptPledgeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecidePledge(Guid id, [FromBody] CommodityApproveRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _pledgeDecision.Handle(new DecideReceiptPledgeCommand(id, body.Approve, body.Note, body.RowVersion, u.Id, u.Name), ct));
    }

    /// <summary>Ask for a pledge to be released.</summary>
    /// <remarks>IC maker. The pledge stays in force until a second officer confirms.</remarks>
    [HttpPost("pledges/{id:guid}/release")]
    [ProducesResponseType(typeof(ReceiptPledgeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ReleasePledge(Guid id, [FromBody] CommodityReasonRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _pledgeDecision.Handle(new RequestPledgeReleaseCommand(id, body.Reason ?? string.Empty, u.Id, u.Name), ct));
    }

    /// <summary>Confirm or turn down a pledge's release.</summary>
    /// <remarks>IC checker, never the officer who asked. Confirming frees the receipt.</remarks>
    [HttpPost("pledges/{id:guid}/release/decision")]
    [ProducesResponseType(typeof(ReceiptPledgeDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiError), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DecidePledgeRelease(Guid id, [FromBody] CommodityConfirmRequest body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _pledgeDecision.Handle(new DecidePledgeReleaseCommand(id, body.Confirm, body.RowVersion, u.Id, u.Name), ct));
    }

    private async Task<IActionResult> DecideManualAsync(Guid id, bool confirm, CommodityDecisionRequest? body, CancellationToken ct)
    {
        if (Who() is not { } u) return Unauthorized(Err("Sign in again."));
        return Answer(await _decideManual.Handle(new DecideManualReceiptVerificationCommand(id, confirm, body?.Note, body?.RowVersion, u.Id, u.Name), ct));
    }

    private static List<CommodityValuationItemInput> Lines(IReadOnlyList<ValuationLineRequest>? lines) =>
        (lines ?? []).Select(l => new CommodityValuationItemInput(l.Kind, l.Code ?? string.Empty, l.Description ?? string.Empty, l.Amount)).ToList();

    private IActionResult Answer<T>(Application.Common.ApplicationResult<T> r) => r.IsSuccess ? Ok(r.Data) : BadRequest(Err(r.Error!));

    private (Guid Id, string Name)? Who()
    {
        var id = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(id, out var userId)) return null;
        return (userId, User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Unknown");
    }

    private static ApiError Err(string message) => new("refused", message, null);
}

/// <summary>A receipt to register. Tonnes to three places; `programme` defaults to RH-SHF.</summary>
public record RegisterReceiptRequest(string ExchangeCode, string ReceiptNumber, string? Programme, string? GmpBatchReference, string OwnerPartyId,
    string OwnerName, string Commodity, string Grade, decimal DeclaredTonnes, string? ExpectedWarehouseCode, string? CorrelationId);

/// <summary>What the receipt shows, and the evidence (base64) it was checked against.</summary>
public record ManualVerificationRequest(ReceiptRegistryStatus RegistryStatus, ReceiptOwnershipStatus Ownership, ReceiptEncumbranceStatus Encumbrance,
    string Commodity, string Grade, string? WarehouseCode, decimal AcceptedTonnes, decimal? DeliveredTonnes, DateOnly? IssueDate, DateOnly? ExpiryDate,
    string? ExternalReference, string? EvidenceFileName, string? EvidenceContentType, string? EvidenceBase64);

/// <summary>A decision note and the row version you checked.</summary>
public record CommodityDecisionRequest(string? Note, int? RowVersion);

/// <summary>Approve (true) or reject (false), with a note (required to reject) and the row version you checked.</summary>
public record CommodityApproveRequest(bool Approve, string? Note, int? RowVersion);

/// <summary>Confirm (true) or turn down (false), with a note and the row version you checked.</summary>
public record CommodityConfirmRequest(bool Confirm, string? Note, int? RowVersion);

/// <summary>The reason for the request; kept with it.</summary>
public record CommodityReasonRequest(string? Reason);

/// <summary>A price to propose, NGN per tonne.</summary>
public record ProposePriceRequest(string? Programme, string Commodity, string Grade, CommodityRoute Route, string? Currency, decimal PricePerTonne,
    string PriceSource, string? SourceReference, DateOnly PriceDate, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Reason);

/// <summary>One itemised adjustment or deduction.</summary>
public record ValuationLineRequest(CommodityValuationItemKind Kind, string? Code, string? Description, decimal Amount);

/// <summary>Tonnes to value on a route; optionally the price version to use (it must still be in force).</summary>
public record ValuationRequest(CommodityRoute Route, decimal Tonnes, IReadOnlyList<ValuationLineRequest>? Lines, Guid? PriceVersionId);

/// <summary>The GMP allocation (CRMS-LR-007) to value, with any itemised adjustments and deductions; optionally the price version to use.</summary>
public record ValueAllocationRequest(Guid GrainAllocationId, IReadOnlyList<ValuationLineRequest>? Lines, Guid? PriceVersionId, string? CorrelationId);

/// <summary>A pledge to record: the facility it secures and the tonnes pledged.</summary>
public record PledgeRequest(Guid FacilityId, decimal Tonnes, string? Reason);
