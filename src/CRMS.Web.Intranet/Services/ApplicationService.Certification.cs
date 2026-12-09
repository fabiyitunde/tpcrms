using CRMS.Application.Certification;
using CRMS.Application.Common;
using CRMS.Domain.Aggregates.Certification;
using CRMS.Web.Intranet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CRMS.Web.Intranet.Services;

/// <summary>
/// Certification (CRMS-LR-020): release gates G1 to G8, the evidence register and shadow comparisons. Every call runs in its
/// own scope, so a conflict cannot leave the circuit's context holding a half-applied change; roles are read on the server.
/// </summary>
public partial class ApplicationService
{
    private async Task<ApiResponse<T>> CertificationCallAsync<T>(string what, Func<IServiceProvider, (Guid Id, string Name), Task<ApplicationResult<T>>> call)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse<T>.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await call(scope.ServiceProvider, (user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse<T>.Ok(r.Data!) : ApiResponse<T>.Fail(r.Error ?? $"The {what} could not be done.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Certification: {What} failed", what);
            return ApiResponse<T>.Fail($"The {what} could not be done.");
        }
    }

    private async Task<ApiResponse> CertificationActAsync(string what, Func<IServiceProvider, (Guid Id, string Name), Task<ApplicationResult>> call)
    {
        try
        {
            var user = _sp.GetService<AuthService>()?.CurrentUser;
            if (user is null) return ApiResponse.Fail("Sign in again.");
            using var scope = _sp.CreateScope();
            var r = await call(scope.ServiceProvider, (user.Id, user.FullName));
            return r.IsSuccess ? ApiResponse.Ok() : ApiResponse.Fail(r.Error ?? $"The {what} could not be done.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Certification: {What} failed", what);
            return ApiResponse.Fail($"The {what} could not be done.");
        }
    }

    // ── Gates ────────────────────────────────────────────────────────────────────────────────

    public string CertificationEnvironment()
    {
        using var scope = _sp.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ReleaseGateService>().EnvironmentName;
    }

    public Task<ApiResponse<List<ReleaseGateDto>>> GetReleaseGatesAsync(string? environment) =>
        CertificationCallAsync("gate list", (sp, u) => sp.GetRequiredService<ReleaseGateService>().ListAsync(environment, u.Id));

    public Task<ApiResponse<ReleaseGateDto>> GetReleaseGateAsync(Guid id) =>
        CertificationCallAsync("gate", (sp, u) => sp.GetRequiredService<ReleaseGateService>().GetAsync(id, u.Id));

    public Task<ApiResponse<int>> OpenReleaseGatesAsync(string? programme) =>
        CertificationCallAsync("opening of gates", (sp, u) => sp.GetRequiredService<ReleaseGateService>().OpenGatesAsync(programme, u.Id, u.Name));

    public Task<ApiResponse> AssessReleaseCriterionAsync(Guid gateId, string key, ReleaseCriterionStatus status, string? evidence, string? note) =>
        CertificationActAsync("assessment", (sp, u) => sp.GetRequiredService<ReleaseGateService>().AssessAsync(gateId, key, status, evidence, note, u.Id, u.Name));

    public Task<ApiResponse> RecordReleaseSignatoryAsync(Guid gateId, ReleaseSignatoryRole role, string name, string reference, DateOnly signedOn) =>
        CertificationActAsync("sign-off record", (sp, u) => sp.GetRequiredService<ReleaseGateService>().RecordSignatoryAsync(gateId, role, name, reference, signedOn, u.Id, u.Name));

    public Task<ApiResponse<string>> PutReleaseGateForwardAsync(Guid gateId) =>
        CertificationCallAsync("put forward", (sp, u) => sp.GetRequiredService<ReleaseGateService>().PutForwardAsync(gateId, u.Id, u.Name));

    public Task<ApiResponse<ReleaseGateDto>> RecordReleaseGateSignOffAsync(Guid gateId) =>
        CertificationCallAsync("sign-off", (sp, u) => sp.GetRequiredService<ReleaseGateService>().RecordSignOffAsync(gateId, u.Id, u.Name));

    public Task<ApiResponse> RevokeReleaseGateAsync(Guid gateId, string reason) =>
        CertificationActAsync("revocation", (sp, u) => sp.GetRequiredService<ReleaseGateService>().RevokeAsync(gateId, reason, u.Id, u.Name));

    // ── Evidence register ───────────────────────────────────────────────────────────────────

    public Task<ApiResponse<ReleaseEvidenceImportResult>> ImportReleaseEvidenceAsync(string fileName, byte[] content) =>
        CertificationCallAsync("import", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().ImportBundleAsync(fileName, content, u.Id, u.Name));

    public Task<ApiResponse<ReleaseEvidenceDto>> RecordReleaseEvidenceAsync(string issue, string requirementId, string testId, string environment,
        string commit, string? migration, string expected, string actual, string? difference, ReleaseEvidenceOutcome outcome, string artefactName,
        byte[] artefact, Guid? supersedesId) =>
        CertificationCallAsync("evidence record", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().RecordManualAsync(issue, requirementId, testId,
            environment, commit, migration, expected, actual, difference, outcome, artefactName, artefact, supersedesId, u.Id, u.Name));

    public Task<ApiResponse> ReviewReleaseRunAsync(Guid runId, bool accept, string? note) =>
        CertificationActAsync("review", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().ReviewRunAsync(runId, accept, note, u.Id, u.Name));

    public Task<ApiResponse> ReviewReleaseEvidenceAsync(Guid evidenceId, bool accept, string? note) =>
        CertificationActAsync("review", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().ReviewEvidenceAsync(evidenceId, accept, note, u.Id, u.Name));

    public Task<ApiResponse<ArtefactCheck>> VerifyReleaseArtefactAsync(Guid? runId, Guid? evidenceId) =>
        CertificationCallAsync("fingerprint check", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().VerifyArtefactAsync(runId, evidenceId, u.Id));

    public Task<ApiResponse<(string Name, byte[] Content)>> DownloadReleaseArtefactAsync(Guid? runId, Guid? evidenceId) =>
        CertificationCallAsync("download", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().DownloadAsync(runId, evidenceId, u.Id, u.Name));

    public Task<ApiResponse<List<ReleaseTestRunDto>>> GetReleaseRunsAsync() =>
        CertificationCallAsync("run list", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().ListRunsAsync(u.Id));

    public Task<ApiResponse<List<ReleaseEvidenceDto>>> SearchReleaseEvidenceAsync(string? issue, string? requirement, string? text) =>
        CertificationCallAsync("evidence search", (sp, u) => sp.GetRequiredService<ReleaseEvidenceService>().SearchAsync(issue, requirement, text, u.Id));

    // ── Shadow comparisons ───────────────────────────────────────────────────────────────────

    public async Task<List<ShadowPostingDto>> GetShadowPostingsAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ShadowComparisonService>().ListAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Certification: shadow list failed");
            return [];
        }
    }

    public async Task<ApiResponse<ShadowComparisonCounts>> RunShadowComparisonAsync()
    {
        try
        {
            using var scope = _sp.CreateScope();
            return ApiResponse<ShadowComparisonCounts>.Ok(await scope.ServiceProvider.GetRequiredService<ShadowComparisonService>().RunAsync());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Certification: shadow comparison failed");
            return ApiResponse<ShadowComparisonCounts>.Fail("The comparison could not be run.");
        }
    }
}
