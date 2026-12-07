using CRMS.Domain.Aggregates.Commodity;

namespace CRMS.Application.Commodity;

/// <summary>
/// What an exchange's interface actually offers (CRMS-LR-008 §2, Deliverable B). Nothing is assumed: an
/// exchange whose capability is not declared here is verified by hand.
/// </summary>
[Flags]
public enum ExchangeCapabilities
{
    None = 0,
    ReceiptVerification = 1,
    HolderVerification = 2,
    EncumbranceCheck = 4,
    QuantityAndGrade = 8,
    ReceiptLock = 16,
    ReceiptTransfer = 32,
    SettlementConfirmation = 64,
    StatusNotifications = 128,
    PriceFeed = 256,
}

public enum ExchangeAnswerOutcome
{
    /// <summary>The exchange answered with the receipt's facts.</summary>
    Found,
    /// <summary>The exchange answered that it holds no such receipt.</summary>
    NotFound,
    /// <summary>No answer in time, or the exchange could not be reached (WR-010).</summary>
    Unavailable,
    /// <summary>An answer came, but it could not be relied on: unsigned, malformed, or not saying the receipt is verified (§13).</summary>
    InvalidResponse,
    /// <summary>This adapter cannot verify receipts: record a manual verification.</summary>
    NotSupported,
}

/// <param name="AnswerSha256">SHA-256 of the exchange's answer as received; the answer itself is not kept.</param>
public sealed record ExchangeReceiptAnswer(ExchangeAnswerOutcome Outcome, ReceiptFacts? Facts, string? AnswerSha256, string? Reference, string? Detail)
{
    public static ExchangeReceiptAnswer Unsupported(string exchange) =>
        new(ExchangeAnswerOutcome.NotSupported, null, null, null,
            $"No interface for {exchange} verifies receipts. Record a manual verification: one IC officer records it with the evidence, a second confirms it.");
}

public sealed record ExchangeReceiptQuery(string ExchangeCode, string ReceiptNumber, string OwnerPartyId, string Commodity, string CorrelationId);

/// <summary>
/// One exchange's receipt interface, behind which its own payloads stay (§10: nothing exchange-specific sits in
/// the financial model). An adapter must never turn a successful HTTP status into a verification: only facts the
/// answer itself states count, and an answer it cannot rely on is <see cref="ExchangeAnswerOutcome.InvalidResponse"/>.
/// </summary>
public interface IExchangeReceiptVerifier
{
    /// <summary>The exchange code this adapter serves (NCX, AFEX...), or "*" for the fallback.</summary>
    string ExchangeCode { get; }
    ExchangeCapabilities Capabilities { get; }
    Task<ExchangeReceiptAnswer> VerifyAsync(ExchangeReceiptQuery query, CancellationToken ct = default);
}

/// <summary>
/// The fallback for every exchange with no receipt interface (today: NCX and AFEX both, CRMSQA#12 Deliverable B).
/// It verifies nothing and fabricates nothing: it says a manual verification is needed.
/// </summary>
public sealed class ManualReceiptVerifier : IExchangeReceiptVerifier
{
    public string ExchangeCode => "*";
    public ExchangeCapabilities Capabilities => ExchangeCapabilities.None;

    public Task<ExchangeReceiptAnswer> VerifyAsync(ExchangeReceiptQuery query, CancellationToken ct = default) =>
        Task.FromResult(ExchangeReceiptAnswer.Unsupported(query.ExchangeCode));
}

/// <summary>Picks the adapter for an exchange, falling back to manual verification.</summary>
public interface IExchangeReceiptVerifiers
{
    IExchangeReceiptVerifier For(string exchangeCode);
}

public sealed class ExchangeReceiptVerifiers : IExchangeReceiptVerifiers
{
    private readonly IReadOnlyList<IExchangeReceiptVerifier> _adapters;

    public ExchangeReceiptVerifiers(IEnumerable<IExchangeReceiptVerifier> adapters) => _adapters = adapters.ToList();

    public IExchangeReceiptVerifier For(string exchangeCode)
    {
        var code = CommodityMath.Normalise(exchangeCode);
        return _adapters.FirstOrDefault(a => CommodityMath.Normalise(a.ExchangeCode) == code)
               ?? _adapters.FirstOrDefault(a => a.ExchangeCode == "*")
               ?? new ManualReceiptVerifier();
    }
}
