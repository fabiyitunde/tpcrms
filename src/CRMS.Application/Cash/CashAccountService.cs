using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Cash;

/// <summary>
/// The approved collection and virtual accounts (CRMS-LR-010 §3, §5, CS-VERIFY). A statement is imported only for an
/// active collection account, and a virtual account matches only while active. One person proposes, a different person
/// approves (by user id; no administrator bypass); nothing about an account is edited afterwards: a change is a retirement
/// and a new proposal. Setting accounts up does not depend on the route switch, so they can be ready before it is turned on.
/// </summary>
public class CashAccountService
{
    private readonly ICashRepaymentRepository _cash;
    private readonly ICreditFacilityRepository _facilities;
    private readonly IRoleRepository _roles;
    private readonly TimeProvider _clock;

    public CashAccountService(ICashRepaymentRepository cash, ICreditFacilityRepository facilities, IRoleRepository roles, TimeProvider? clock = null)
    {
        _cash = cash;
        _facilities = facilities;
        _roles = roles;
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<bool> MayAsync(Guid userId, string[] allowed, CancellationToken ct) =>
        userId != Guid.Empty && CashPermissions.Has((await _roles.GetUserRolesAsync(userId, ct)).Select(r => r.Name), allowed);

    public async Task<ApplicationResult<IReadOnlyList<CashCollectionAccountDto>>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.View, ct))
            return ApplicationResult<IReadOnlyList<CashCollectionAccountDto>>.Failure("You cannot see the collection accounts.");
        return ApplicationResult<IReadOnlyList<CashCollectionAccountDto>>.Success(
            (await _cash.GetAccountsAsync(ct)).Select(CashCollectionAccountDto.From).ToList());
    }

    public async Task<ApplicationResult<CashCollectionAccountDto>> ProposeAsync(CashCollectionAccountKind kind, string bankCode, string accountNumber,
        string accountName, string currency, string? programme, string? parentAccountNumber, string? facilityReference, string description, Guid userId,
        string userName, CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.ProposeAccount, ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("Only a Financial Control maker or GM Finance can propose a collection account.");
        Guid? facilityId = null;
        string? facilityRef = null;
        if (kind == CashCollectionAccountKind.VirtualAccount)
        {
            var facility = await _facilities.GetByReferenceAsync(facilityReference?.Trim() ?? "", ct);
            if (facility is null) return ApplicationResult<CashCollectionAccountDto>.Failure("A virtual account names the loan it is for; no loan has that reference.");
            var parent = await _cash.FindLiveAccountAsync(bankCode, parentAccountNumber ?? "", ct);
            if (parent is null || !parent.IsActive || parent.Kind != CashCollectionAccountKind.CollectionAccount)
                return ApplicationResult<CashCollectionAccountDto>.Failure("A virtual account sits under an approved, active collection account of the same bank.");
            if (!string.Equals(parent.Currency, facility.Currency, StringComparison.OrdinalIgnoreCase))
                return ApplicationResult<CashCollectionAccountDto>.Failure($"The collection account is in {parent.Currency}; the loan is in {facility.Currency}.");
            facilityId = facility.Id;
            facilityRef = facility.FacilityReference;
        }
        if (await _cash.FindLiveAccountAsync(bankCode, accountNumber, ct) is { } live)
            return ApplicationResult<CashCollectionAccountDto>.Failure($"That account is already {live.Status}; retire it before proposing it again.");

        var proposed = CashCollectionAccount.Propose(kind, bankCode, accountNumber, accountName, currency, programme, parentAccountNumber, facilityId,
            facilityRef, description, userId, userName, Now);
        if (proposed.IsFailure) return ApplicationResult<CashCollectionAccountDto>.Failure(proposed.Error);
        var a = proposed.Value;
        await _cash.AddAccountAsync(a, ct);
        await _cash.AddAuditAsync(CashAuditEntry.Of("CollectionAccount", a.Id, "Proposed", null,
            $"{a.Kind} {a.BankCode} {CashStatementLine.Mask(a.AccountNumber)} ({a.Currency}{(a.FacilityReference is null ? "" : $", {a.FacilityReference}")}): {a.Description}",
            userId, userName, Now, null), ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("That account was proposed by someone else at the same moment.");
        return ApplicationResult<CashCollectionAccountDto>.Success(CashCollectionAccountDto.From(a));
    }

    public async Task<ApplicationResult<CashCollectionAccountDto>> DecideAsync(Guid accountId, bool approve, string? note, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.ApproveAccount, ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("Only a Financial Control checker or GM Finance can approve a collection account.");
        var a = await _cash.GetAccountAsync(accountId, ct);
        if (a is null) return ApplicationResult<CashCollectionAccountDto>.Failure("There is no account with that id.");
        var before = a.Status.ToString();
        var decided = a.Decide(approve, userId, userName, note, Now);
        if (decided.IsFailure) return ApplicationResult<CashCollectionAccountDto>.Failure(decided.Error);
        await _cash.AddAuditAsync(CashAuditEntry.Of("CollectionAccount", a.Id, approve ? "Approved" : "Rejected", before, a.Status.ToString(), userId,
            userName, Now, null), ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("Someone else decided this account a moment ago. Reload it.");
        return ApplicationResult<CashCollectionAccountDto>.Success(CashCollectionAccountDto.From(a));
    }

    public async Task<ApplicationResult<CashCollectionAccountDto>> RetireAsync(Guid accountId, string reason, Guid userId, string userName,
        CancellationToken ct = default)
    {
        if (!await MayAsync(userId, CashPermissions.ApproveAccount, ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("Only a Financial Control checker or GM Finance can retire a collection account.");
        var a = await _cash.GetAccountAsync(accountId, ct);
        if (a is null) return ApplicationResult<CashCollectionAccountDto>.Failure("There is no account with that id.");
        var retired = a.Retire(userId, userName, reason, Now);
        if (retired.IsFailure) return ApplicationResult<CashCollectionAccountDto>.Failure(retired.Error);
        await _cash.AddAuditAsync(CashAuditEntry.Of("CollectionAccount", a.Id, "Retired", CashCollectionAccountStatus.Active.ToString(), reason, userId,
            userName, Now, null), ct);
        if (!await _cash.TrySaveAsync(ct))
            return ApplicationResult<CashCollectionAccountDto>.Failure("Someone else changed this account a moment ago. Reload it.");
        return ApplicationResult<CashCollectionAccountDto>.Success(CashCollectionAccountDto.From(a));
    }
}
