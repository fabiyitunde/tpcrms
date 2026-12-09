using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CRMS.Application.Integration;
using CRMS.Application.PartyExposure;
using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using CRMS.Infrastructure.BackgroundServices;
using CRMS.Infrastructure.ExternalServices.Rhshf;
using CRMS.Infrastructure.Persistence;
using CRMS.Infrastructure.Persistence.Repositories.Rhshf;
using CRMS.Infrastructure.Persistence.Repositories.Servicing;
using CRMS.Infrastructure.Services;
using CRMS.Infrastructure.Tests.Approvals;
using CRMS.Infrastructure.Tests.Rhshf;
using CRMS.Infrastructure.Tests.Servicing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace CRMS.Infrastructure.Tests.Integration;

/// <summary>
/// CRMS-LR-018 (CRMSQA#22) INT-001 to INT-004 and INT-025: the behaviour of CRMSQA #1 to #4 with the repayment contract switches
/// OFF (as production runs today) and ON (as intended), and the #2 end-to-end proof the portal team asked for. "Repayment contract
/// switches" are every financial switch except the corrections BOA asked for on #6 to #9 (<see cref="ContractSwitchRegister"/>): with
/// them all on, every #1 to #4 message, answer and refusal is what it was, and only the additive fields named there appear. Against
/// the CRMS's own components and an in-memory database; the portal's receiver is emulated from the verification rules the portal
/// team stated on #2 (27 Nov). Nothing reaches the sandbox or the portal.
/// </summary>
public class Lr018ContractRegressionTests
{
    private static readonly DateTime T0 = new(2026, 11, 23, 15, 25, 0, DateTimeKind.Utc);

    /// <summary>Every repayment contract switch on: the module as intended, without the #6 to #9 corrections.</summary>
    private static TestSwitches ContractOn() => new([.. ContractSwitchRegister.RepaymentContractSwitches]);

    private static TestSwitches AllOff() => new();

    private sealed class CapturingCallbacks : IRhshfCallbackService
    {
        public List<string> Bodies { get; } = [];
        public Task<RhshfCallbackSendResult> SendAsync(string callbackUrl, object payload, CancellationToken ct = default)
        {
            Bodies.Add(JsonSerializer.Serialize(payload, RhshfCallbackService.JsonOptions));
            return Task.FromResult(new RhshfCallbackSendResult(true, 200, null));
        }
    }

    private static RhshfCallbackDispatcher Dispatcher(CRMSDbContext db, IRhshfCallbackService callbacks, IFinancialSwitches switches) =>
        new(db, new RhshfCreditProfileRepository(db), new RhshfCallbackAttemptRepository(db), new RhshfOfferRepository(db), callbacks, db,
            new FakeRhshfPublicUrlProvider(), NullLogger<RhshfCallbackDispatcher>.Instance, new CreditFacilityRepository(db), switches);

    /// <summary>The body the CRMS sends for one #1 case-status update of the harness's disbursed case.</summary>
    private static async Task<JsonObject> CaseUpdateAsync(ServicingReadBackHarness h, RhshfCallbackEventType type, IFinancialSwitches switches)
    {
        var attempt = RhshfCallbackAttempt.CreateFirst(h.Profile.Id, type, T0);
        h.Db.RhshfCallbackAttempts.Add(attempt);
        await h.Db.SaveChangesAsync();
        var capture = new CapturingCallbacks();
        await Dispatcher(h.Db, capture, switches).ProcessAttemptAsync(attempt.Id);
        var body = JsonNode.Parse(Assert.Single(capture.Bodies))!.AsObject();
        body.Remove("eventId"); // a fresh id per attempt row; compared separately below
        return body;
    }

    // ── INT-001: CRMSQA #1, credit status synchronisation ─────────────────────────────────────────

    [Theory]
    [InlineData(RhshfCallbackEventType.SubmittedForReview)]
    [InlineData(RhshfCallbackEventType.CorrectionRequired)]
    [InlineData(RhshfCallbackEventType.CorrectionSubmitted)]
    [InlineData(RhshfCallbackEventType.OfferReady)]
    [InlineData(RhshfCallbackEventType.OfferAccepted)]
    [InlineData(RhshfCallbackEventType.Decided)]
    public async Task INT_001_and_INT_025_a_case_status_update_is_the_same_with_the_repayment_contract_switches_off_and_on(RhshfCallbackEventType type)
    {
        var h = new ServicingReadBackHarness($"{nameof(INT_001_and_INT_025_a_case_status_update_is_the_same_with_the_repayment_contract_switches_off_and_on)}_{type}");

        var off = await CaseUpdateAsync(h, type, AllOff());
        var on = await CaseUpdateAsync(h, type, ContractOn());

        // Schema version 1 either way: the portal holds anything above 1 (L18-RISK2).
        Assert.Equal(1, (int)off["schemaVersion"]!);
        Assert.Equal(1, (int)on["schemaVersion"]!);
        Assert.Equal(type.ToExternalEventType(), (string)off["eventType"]!);
        if (type == RhshfCallbackEventType.Decided)
        {
            // The one additive change: the approved decision names the loan core banking booked. Nothing else moves.
            var decision = on["decision"]!.AsObject();
            Assert.Equal(h.Facility.CbsLoanAccountNumber, (string)decision["loanNumber"]!);
            Assert.NotNull(decision["disbursementDate"]);
            Assert.Null(off["decision"]!["loanNumber"]);
            decision.Remove("loanNumber");
            decision.Remove("disbursementDate");
        }
        Assert.Equal(off.ToJsonString(), on.ToJsonString());
    }

    [Fact]
    public async Task INT_001_the_status_read_the_portal_polls_reads_no_switch_so_no_switch_can_change_it()
    {
        // GET /v1/credit-profiles/{ref}/status and the token request: their handlers take no financial switch at all.
        foreach (var handler in new[] { typeof(CRMS.Application.Rhshf.Queries.GetRhshfCaseStatusHandler), typeof(SubmitConsolidatedEopHandler) })
            Assert.All(handler.GetConstructors(), c => Assert.DoesNotContain(c.GetParameters(), p => p.ParameterType == typeof(IFinancialSwitches)));
        await Task.CompletedTask;
    }

    // ── INT-002 and L18-RISK4: CRMSQA #2 end to end ───────────────────────────────────────────────

    /// <summary>
    /// The portal's webhook receiver as the portal team described it on CRMSQA#2 (27 Nov): V2 when X-CRMS-Signature-V2 is present
    /// (HMAC-SHA256 over "{timestamp}.{raw body}", "sha256=" lowercase hex, no fall back to V1), otherwise V1 over the body; the
    /// timestamp checked only after the signature, within 5 minutes; the body's SHA-256 and size logged; eventId processed once;
    /// an older stateVersion recorded as Stale; a CREDIT_APPROVED on a case already decided recorded as AlreadyDecided.
    /// </summary>
    private sealed class PortalReceiver(string secret, TimeProvider clock) : HttpMessageHandler
    {
        public sealed record Entry(DateTime ReceivedAt, string? EventId, string? EventType, int Bytes, string BodySha256, string Verdict,
            long Timestamp, int? StateVersion, bool UsedV2, string? CreditStatus);

        public List<Entry> Log { get; } = [];
        public HashSet<string> Processed { get; } = [];
        public bool AlreadyDecided { get; set; }
        private int _lastStateVersion;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var bytes = Encoding.UTF8.GetBytes(body);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var ts = request.Headers.TryGetValues(RhshfCallbackService.TimestampHeader, out var t) ? t.Single() : "";
            long.TryParse(ts, out var tsValue);
            var now = clock.GetUtcNow().UtcDateTime;

            var v2 = request.Headers.TryGetValues(RhshfCallbackService.V2Header, out var v2s) ? v2s.Single() : null;
            var v1 = request.Headers.TryGetValues(RhshfCallbackService.V1Header, out var v1s) ? v1s.Single() : null;
            var signed = v2 is not null
                ? v2 == "sha256=" + Hmac($"{ts}.{body}")
                : v1 is not null && v1 == "sha256=" + Hmac(body);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var eventId = root.TryGetProperty("eventId", out var e) ? e.GetString() : null;
            var eventType = root.TryGetProperty("eventType", out var et) ? et.GetString() : null;
            int? stateVersion = root.TryGetProperty("stateVersion", out var sv) ? sv.GetInt32() : null;

            string verdict;
            HttpStatusCode code;
            if (!signed) (verdict, code) = ("BadSignature", HttpStatusCode.Unauthorized);
            else if (Math.Abs((now - DateTimeOffset.FromUnixTimeSeconds(tsValue).UtcDateTime).TotalMinutes) > 5) (verdict, code) = ("Stale", HttpStatusCode.Unauthorized);
            else if (eventId is not null && Processed.Contains(eventId)) (verdict, code) = ("Duplicate", HttpStatusCode.OK);
            else if (stateVersion is { } v && v < _lastStateVersion) (verdict, code) = ("Stale", HttpStatusCode.OK);
            else
            {
                var approved = root.TryGetProperty("creditStatus", out var cs) && cs.GetString() == "CREDIT_APPROVED";
                verdict = approved && AlreadyDecided ? "AlreadyDecided" : "Applied";
                code = HttpStatusCode.OK;
                if (approved) AlreadyDecided = true;
                if (eventId is not null) Processed.Add(eventId);
                if (stateVersion is { } applied) _lastStateVersion = Math.Max(_lastStateVersion, applied);
            }
            var creditStatus = root.TryGetProperty("creditStatus", out var c2) ? c2.GetString() : null;
            Log.Add(new Entry(now, eventId, eventType, bytes.Length, sha, verdict, tsValue, stateVersion, v2 is not null, creditStatus));
            return new HttpResponseMessage(code);
        }

        private string Hmac(string text) =>
            Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private const string StagingSecret = "staging-signing-secret";

    private static RhshfCallbackService Sender(PortalReceiver portal, string secret, TimeProvider clock) =>
        new(new HttpClient(portal), Options.Create(new RhshfSettings { CallbackSigningSecret = secret }),
            NullLogger<RhshfCallbackService>.Instance, null, clock);

    /// <summary>An RH-SHF case taken to the committee's ratification, so its offer is issued and waiting for the FAC.</summary>
    private static RhshfCreditProfile RatifiedCase()
    {
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Grandbai Limited", rcNumber: "RC123456", tin: "01234567-0001",
            boaAccountNumber: "0123456789", contactEmail: "fac@company.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: FacilityTestCases.RhshfAmount, currency: "NGN", farmerCount: 30,
            callbackUrl: "https://portal.example.gov.ng/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: T0, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;
        foreach (var stage in new[]
        {
            RhshfProfilingStage.CompanyVerification, RhshfProfilingStage.CreditBureauCheck,
            RhshfProfilingStage.EopReview, RhshfProfilingStage.SupportingDocuments, RhshfProfilingStage.ReviewAndSubmit,
        })
            profile.AdvanceStageForTest(stage);
        profile.AppraiseWithFinancials(Guid.NewGuid(), RhshfAppraisalOutcome.Proceed, null);
        profile.ClearLegalForTest();
        profile.ReviewRisk(Guid.NewGuid(), RhshfRiskReviewOutcome.Cleared, null);
        profile.AdvanceToRatification();
        profile.Ratify(Guid.NewGuid(), RhshfRatificationOutcome.Ratified, FacilityTestCases.RhshfAmount, null, null, []);
        return profile;
    }

    private sealed record ProofRun(PortalReceiver Portal, List<RhshfCallbackAttempt> Attempts, CRMSDbContext Db, RhshfCreditProfile Profile, CreditFacility Facility);

    /// <summary>
    /// The fresh test case of CRMSQA#2 replayed: OFFER_READY, OFFER_ACCEPTED, then the final decision once the loan is booked and
    /// disbursed. The final decision's first attempt is sent by a copy of the CRMS that does not hold the staging secret (what
    /// happened on 23 Nov), and its retry by staging, as after the 27 Nov fix. The portal already holds BOA's manual approval.
    /// </summary>
    private static async Task<ProofRun> RunFreshCaseAsync(IFinancialSwitches switches, string name)
    {
        var db = FacilityTestCases.NewDb(name);
        var clock = new TestClock(T0);
        var portal = new PortalReceiver(StagingSecret, clock) { AlreadyDecided = true };
        var staging = Sender(portal, StagingSecret, clock);
        var otherCopy = Sender(portal, "placeholder-secret-of-a-local-copy", clock);

        var profile = RatifiedCase();
        db.RhshfCreditProfiles.Add(profile);
        var offer = RhshfOffer.Create(profile.Id, profile.CurrentCycleNumber, "path/offer.pdf").Value;
        db.RhshfOffers.Add(offer);
        await db.SaveChangesAsync();
        var attempts = new List<RhshfCallbackAttempt>();

        async Task<RhshfCallbackAttempt> SendAsync(RhshfCallbackEventType type, IRhshfCallbackService sender, RhshfCallbackAttempt? retryOf = null)
        {
            RhshfCallbackAttempt attempt;
            if (retryOf is null)
            {
                attempt = RhshfCallbackAttempt.CreateFirst(profile.Id, type, clock.GetUtcNow().UtcDateTime);
                db.RhshfCallbackAttempts.Add(attempt);
                await db.SaveChangesAsync();
            }
            else
            {
                // The retry the dispatcher itself queued when the portal refused the first attempt.
                attempt = await db.RhshfCallbackAttempts.SingleAsync(a => a.EventId == retryOf.EventId && !a.Succeeded && a.NextRetryAt != null);
            }
            await Dispatcher(db, sender, switches).ProcessAttemptAsync(attempt.Id);
            attempts.Add(attempt);
            return attempt;
        }

        // 15:25 offer ready.
        await SendAsync(RhshfCallbackEventType.OfferReady, staging);

        // 15:34 the FAC accepts the signed offer.
        clock.Now = clock.Now.AddMinutes(9);
        offer.AddDocument("signed.pdf", "application/pdf", "path/signed.pdf", 1024);
        offer.Accept(null);
        profile.AdvanceToPreDeploymentFromOffer();
        await db.SaveChangesAsync();
        await SendAsync(RhshfCallbackEventType.OfferAccepted, staging);

        // 15:42 pre-deployment done, booked and disbursed in core banking; the facility is recorded.
        clock.Now = clock.Now.AddMinutes(8);
        var template = RhshfPreDeploymentChecklistTemplate.Create("Gate Item", null, isMandatory: true, sortOrder: 10).Value;
        profile.SeedPreDeploymentChecklist([template]);
        var item = profile.PreDeploymentChecklist.Single(i => i.CycleNumber == profile.CurrentCycleNumber);
        profile.ConfirmPreDeploymentChecklistItem(item.Id, Guid.NewGuid(), true, null);
        profile.CompletePreDeploymentVerification(Guid.NewGuid(), null);
        profile.RecordDisbursementAttempt(Guid.NewGuid(), FacilityTestCases.RhshfAmount, RhshfDisbursementStatus.Booked, 9001, "LN-0009001", null);
        var facility = CreditFacility.Create(FacilityOrigins.ForRhshf(profile, profile.CurrentCycleNumber, FacilityTestCases.RhshfAmount, offer, null)).Value;
        facility.RecordAttempt(new FacilityBookingAttemptDetails(FacilityBookingOutcome.Disbursed, Guid.NewGuid(), null, CbsLoanId: 9001,
            CbsLoanAccountNumber: "LN-0009001", CbsClientId: 77, Principal: FacilityTestCases.RhshfAmount, DisbursedOn: new DateOnly(2026, 11, 23)));
        db.CreditFacilities.Add(facility);
        await db.SaveChangesAsync();

        // The booking raises FACILITY_BOOKED only while ServicingPortalEventsEnabled is on (CRMS-LR-003), as the booking path does.
        if (await switches.IsOnAsync(FinancialSwitchNames.ServicingPortalEventsEnabled, SwitchProgrammes.Of(facility), facility.ProductCode))
            await SendAsync(RhshfCallbackEventType.FacilityBooked, staging);

        var decided = await SendAsync(RhshfCallbackEventType.Decided, otherCopy);
        // 27 Nov: resent by staging, same event id, a current timestamp.
        clock.Now = clock.Now.AddMinutes(26);
        await SendAsync(RhshfCallbackEventType.Decided, staging, retryOf: decided);
        return new ProofRun(portal, attempts, db, profile, facility);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task INT_002_and_L18_RISK4_the_fresh_test_case_reaches_the_portal_once_per_update_with_stable_ids_and_rising_versions(bool contractOn)
    {
        var run = await RunFreshCaseAsync(contractOn ? ContractOn() : AllOff(),
            $"{nameof(INT_002_and_L18_RISK4_the_fresh_test_case_reaches_the_portal_once_per_update_with_stable_ids_and_rising_versions)}_{contractOn}");
        var log = run.Portal.Log;

        // 1. Each update arrives, and is applied, once. The refused attempt and its retry carry one event id.
        var updates = contractOn
            ? new[] { "OFFER_READY", "OFFER_ACCEPTED", "FACILITY_BOOKED", "DECIDED" }
            : new[] { "OFFER_READY", "OFFER_ACCEPTED", "DECIDED" };
        Assert.Equal(updates, log.Where(l => l.Verdict is "Applied" or "AlreadyDecided").Select(l => l.EventType).ToArray());
        var decided = log.Where(l => l.EventType == "DECIDED").ToList();
        Assert.Equal(2, decided.Count);
        Assert.Equal("BadSignature", decided[0].Verdict);
        Assert.Equal("AlreadyDecided", decided[1].Verdict);
        Assert.Equal(decided[0].EventId, decided[1].EventId);
        Assert.Single(run.Portal.Processed, id => id == decided[0].EventId);

        // 2. The body was the same bytes on the refused attempt and the retry; only the signature and timestamp changed.
        Assert.Equal(decided[0].BodySha256, decided[1].BodySha256);
        Assert.Equal(decided[0].Bytes, decided[1].Bytes);
        Assert.True(decided[1].Timestamp > decided[0].Timestamp);
        Assert.All(log, l => Assert.True(l.UsedV2));

        // 3. State versions only go up across the case's updates.
        var versions = log.Where(l => l.Verdict is "Applied" or "AlreadyDecided").Select(l => l.StateVersion!.Value).ToList();
        Assert.Equal(versions.OrderBy(v => v), versions);
        Assert.True(versions[^1] > versions[0]);

        // 4. The CRMS's own record agrees: the outbox keeps every attempt with the portal's answer, under one event id per update.
        var stored = await run.Db.RhshfCallbackAttempts.AsNoTracking().Where(a => a.RhshfCreditProfileId == run.Profile.Id).ToListAsync();
        Assert.Equal(log.Count, stored.Count);
        Assert.Equal(updates.Length, stored.Select(a => a.EventId).Distinct().Count());
        Assert.Single(stored, a => a.EventId == decided[0].EventId && a.Succeeded);
    }

    [Fact]
    public async Task INT_002_the_offer_ready_and_accepted_updates_never_say_approved_and_only_the_final_decision_does()
    {
        // L18-RISK1 / D1 default: CREDIT_APPROVED is sent only once the loan is booked; an approved offer is not a booked facility (INT-007).
        var run = await RunFreshCaseAsync(AllOff(), nameof(INT_002_the_offer_ready_and_accepted_updates_never_say_approved_and_only_the_final_decision_does));
        var applied = run.Portal.Log.Where(l => l.Verdict != "BadSignature").ToList();

        Assert.Equal("OFFER_READY", applied.Single(l => l.EventType == "OFFER_READY").CreditStatus);
        Assert.Equal("OFFER_ACCEPTED", applied.Single(l => l.EventType == "OFFER_ACCEPTED").CreditStatus);
        Assert.Equal("CREDIT_APPROVED", applied.Single(l => l.EventType == "DECIDED").CreditStatus);
        Assert.DoesNotContain(applied.Where(l => l.EventType != "DECIDED"), l => l.CreditStatus == "CREDIT_APPROVED");
        Assert.True(applied.First(l => l.EventType == "OFFER_READY").StateVersion < applied.Last(l => l.EventType == "DECIDED").StateVersion);
    }

    [Fact]
    public async Task INT_002_with_the_contract_on_the_final_decision_carries_the_loan_and_FACILITY_BOOKED_is_a_new_type_at_schema_version_1()
    {
        var run = await RunFreshCaseAsync(ContractOn(), nameof(INT_002_with_the_contract_on_the_final_decision_carries_the_loan_and_FACILITY_BOOKED_is_a_new_type_at_schema_version_1));
        var capture = new CapturingCallbacks();
        var booked = RhshfCallbackAttempt.CreateFacilityBooked(run.Profile.Id, run.Facility.Id, T0);
        run.Db.RhshfCallbackAttempts.Add(booked);
        await run.Db.SaveChangesAsync();
        await Dispatcher(run.Db, capture, ContractOn()).ProcessAttemptAsync(booked.Id);

        var body = JsonNode.Parse(Assert.Single(capture.Bodies))!;
        Assert.Equal("FACILITY_BOOKED", (string)body["eventType"]!);
        Assert.Equal(1, (int)body["schemaVersion"]!);
        Assert.Equal(run.Facility.Id, Guid.Parse((string)body["facility"]!["facilityId"]!));
        Assert.Equal(run.Profile.FacId.ToString(), (string)body["facility"]!["facId"]!);
        Assert.Equal("RH-SHF-DRY-2026", (string)body["facility"]!["programme"]!);
    }

    [Fact]
    public void INT_002_only_production_hosts_send_so_a_copy_without_the_staging_secret_never_signs_an_update()
    {
        // The 23 Nov fault: a second copy of the CRMS on the staging data sent the final decision with its own secret.
        var config = new ConfigurationBuilder().AddInMemoryCollection([]).Build();
        Assert.True(RhshfCallbackBackgroundService.IsEnabled(config, new Env("Production")));
        Assert.False(RhshfCallbackBackgroundService.IsEnabled(config, new Env("Development")));
        Assert.False(RhshfCallbackBackgroundService.IsEnabled(config, new Env("Local")));
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "CRMS";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    // ── INT-003: CRMSQA #3, the portal's submission and its permanent refusals ────────────────────

    [Fact]
    public void INT_003_the_submission_path_reads_no_switch_so_its_refusals_are_the_same_whatever_is_switched_on()
    {
        // 409 eop_on_another_case, eop_changed, amendment_refused and 404 case_not_found come from SubmitConsolidatedEopHandler and the
        // controller; neither reads a financial switch. The refusals themselves are proven by RhshfEopOnAnotherCaseTests and
        // RhshfEopAmendmentTests, which this suite runs as part of the #3 regression.
        Assert.All(typeof(SubmitConsolidatedEopHandler).GetConstructors(),
            c => Assert.DoesNotContain(c.GetParameters(), p => p.ParameterType == typeof(IFinancialSwitches)));
        // The controller answers 409 eop_on_another_case on this prefix; the prefix is part of the contract.
        Assert.Equal("An EOP in this submission is already on another CRMS case:", SubmitConsolidatedEopHandler.EopOnAnotherCaseError);
    }

    [Fact]
    public async Task INT_003_the_original_refusal_test_still_passes()
    {
        await new RhshfEopOnAnotherCaseTests().A_second_case_for_an_EOP_on_a_live_case_is_refused_naming_that_case();
    }

    // ── INT-004: CRMSQA #4, party exposure (Farmer 360) and the customer credit check ────────────

    private const string Bvn = "22212345678";
    private const string FacAccount = "0123456789";

    private static async Task<(CRMSDbContext Db, Mock<IRhshfCreditProfileRepository> Profiles)> SeedExposureAsync(string name)
    {
        var db = FacilityTestCases.NewDb(name);
        var profile = RhshfCreditProfile.Create(
            submissionId: Guid.NewGuid(), programmeCode: "RH-SHF-DRY-2026", programmeName: "Renewed Hope",
            sessionCode: "2026-DRY", sessionName: "Dry Season 2026", facId: Guid.NewGuid(),
            companyName: "Grandbai Limited", rcNumber: "RC123456", tin: null,
            boaAccountNumber: FacAccount, contactEmail: "fac@example.com", contactPhone: "+2348012345678",
            state: "Kano", lga: "Nassarawa", totalEopValue: 12_884_464m, currency: "NGN", farmerCount: 220,
            callbackUrl: "https://portal.example/api/integrations/crms/webhook",
            certifiedByAdmin: "admin@boa.gov.ng", certifiedAt: T0, rawSubmissionPayload: "{}",
            eopLines: null, resolvedBranchId: null, resolvedOfficeId: null).Value;
        db.RhshfCreditProfiles.Add(profile);
        db.RhshfDirectors.Add(RhshfDirector.CreateManual(profile.Id, "Adamu Bello", Bvn, 40m, true, null, null).Value);
        db.RhshfGuarantors.Add(RhshfGuarantor.Create(profile.Id, RhshfGuarantorType.Individual, "Adamu Bello", Bvn, null,
            RhshfGuarantorRelationship.Other, "Director", null, null, null, 3_400_000m, null).Value);
        await db.SaveChangesAsync();
        var profiles = new Mock<IRhshfCreditProfileRepository>();
        profiles.Setup(r => r.GetByIdAsync(profile.Id, It.IsAny<CancellationToken>())).ReturnsAsync(profile);
        return (db, profiles);
    }

    private static PartyExposureService Exposure(CRMSDbContext db, Mock<IRhshfCreditProfileRepository> profiles, IFinancialSwitches? switches) =>
        new(db, profiles.Object, new Mock<IRhshfOfferRepository>().Object, new Mock<IFineractDirectService>().Object,
            Options.Create(new PartyExposureSettings { LiveBalanceBudgetMs = 2000 }),
            Options.Create(new RhshfSettings { CallbackSigningSecret = "secret" }),
            NullLogger<PartyExposureService>.Instance, switches);

    private static string Comparable(object reply)
    {
        var node = JsonNode.Parse(JsonSerializer.Serialize(reply, RhshfCallbackService.JsonOptions))!.AsObject();
        node.Remove("dataAsOf");
        return node.ToJsonString();
    }

    [Fact]
    public async Task INT_004_and_INT_025_a_party_exposure_lookup_answers_the_same_with_no_switches_off_and_the_repayment_contract_on()
    {
        var (db, profiles) = await SeedExposureAsync(nameof(INT_004_and_INT_025_a_party_exposure_lookup_answers_the_same_with_no_switches_off_and_the_repayment_contract_on));
        foreach (var query in new[]
                 {
                     new ExposureQuery(Bvn, null, [], true, 36, true),
                     new ExposureQuery(null, null, [FacAccount], true, 36, true),
                     new ExposureQuery("22299999999", null, [], true, 36, false),
                 })
        {
            var legacy = Comparable(await Exposure(db, profiles, null).LookupAsync("r1", query));
            var off = Comparable(await Exposure(db, profiles, AllOff()).LookupAsync("r1", query));
            var on = Comparable(await Exposure(db, profiles, ContractOn()).LookupAsync("r1", query));
            Assert.Equal(legacy, off);
            Assert.Equal(legacy, on);
        }
    }

    [Fact]
    public void INT_004_the_customer_credit_check_reads_no_switch_and_its_exposure_section_is_the_lookup_above()
    {
        Assert.All(typeof(CustomerCheckService).GetConstructors(),
            c => Assert.DoesNotContain(c.GetParameters(), p => p.ParameterType == typeof(IFinancialSwitches)));
        Assert.Contains(typeof(CustomerCheckService).GetConstructors().SelectMany(c => c.GetParameters()), p => p.ParameterType == typeof(IPartyExposureService));
    }

    // ── INT-025: the register of what each switch may change ─────────────────────────────────────

    [Fact]
    public void INT_025_every_switch_is_classed_and_starts_off_and_the_corrections_are_the_only_ones_allowed_to_change_1_to_4()
    {
        foreach (var def in FinancialSwitchNames.All)
        {
            var effect = ContractSwitchRegister.EffectOf(def.Name);
            Assert.True(Enum.IsDefined(effect));
            Assert.False(FinancialSwitch.Register(def.Name, def.Description, def.DeactivationProcedure).IsOn);
        }
        Assert.All(ContractSwitchRegister.Corrections.Keys, k => Assert.NotNull(FinancialSwitchNames.Find(k)));
        Assert.DoesNotContain(FinancialSwitchNames.CanonicalBorrowerLinks, ContractSwitchRegister.Corrections.Keys);
        Assert.Contains(FinancialSwitchNames.CanonicalBorrowerLinks, ContractSwitchRegister.RepaymentContractSwitches);
    }
}
