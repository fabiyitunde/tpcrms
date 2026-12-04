using CRMS.Application.Rhshf.Commands;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Tests.Rhshf;

/// <summary>Every profiling document takes up to 20 MB (raised from 10 MB on 2026-12-04, when scanned
/// audit reports ran past it).</summary>
public class UploadRhshfSupportingDocumentHandlerTests
{
    private const int MB = 1024 * 1024;

    // Only the profile lookup is reached in these tests; it finds nothing, so a file that gets past
    // the size check stops at "Case not found." and never reaches storage.
    private static UploadRhshfSupportingDocumentHandler Handler() =>
        new(new NoProfiles(), null!, null!, null!, null!);

    private static UploadRhshfSupportingDocumentCommand Upload(RhshfDocumentCategory category, int bytes) =>
        new("RHSHF-TEST", category, "file.pdf", "application/pdf", new byte[bytes]);

    [Theory]
    [InlineData(RhshfDocumentCategory.AuditedFinancials)]
    [InlineData(RhshfDocumentCategory.BankStatement)]
    [InlineData(RhshfDocumentCategory.FarmerRegister)]
    public async Task A_file_up_to_20_MB_passes_the_size_check(RhshfDocumentCategory category)
    {
        var result = await Handler().Handle(Upload(category, 20 * MB));

        Assert.Equal("Case not found.", result.Error);
    }

    [Fact]
    public async Task A_file_over_20_MB_is_refused_with_its_name_size_and_the_limit()
    {
        var result = await Handler().Handle(Upload(RhshfDocumentCategory.BankStatement, 25 * MB));

        Assert.StartsWith("\"file.pdf\" is 25.0 MB, and this document can be up to 20 MB.", result.Error);
    }

    [Fact]
    public async Task An_empty_file_is_refused_by_name()
    {
        var result = await Handler().Handle(Upload(RhshfDocumentCategory.BankStatement, 0));

        Assert.StartsWith("\"file.pdf\" is empty.", result.Error);
    }

    [Theory]
    [InlineData(RhshfDocumentCategory.FarmerRegister)]
    [InlineData(RhshfDocumentCategory.OffTakeAgreement)]
    public void The_form_shows_the_slots_limit(RhshfDocumentCategory category) =>
        Assert.Equal("20 MB", UploadRhshfSupportingDocumentHandler.MaxSizeText(category));

    private class NoProfiles : IRhshfCreditProfileRepository
    {
        public Task<RhshfCreditProfile?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(null);
        public Task<RhshfCreditProfile?> GetByReferenceAsync(string reference, CancellationToken ct = default) => Task.FromResult<RhshfCreditProfile?>(null);
        public Task<RhshfCreditProfile?> GetBySubmissionIdAsync(Guid submissionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(RhshfCreditProfile p, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfCreditProfile>> GetAllForListAsync(Guid? branchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfCreditProfile>> GetQueueAsync(RhshfInternalStage stage, Guid? branchId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<RhshfReusableDocument>> GetReusableDocumentsForFacAsync(Guid facId, Guid excludeProfileId, RhshfDocumentCategory category, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RhshfSupportingDocument?> GetSupportingDocumentByIdAsync(Guid documentId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
