using CRMS.Application.Common;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>
/// §4 SupportingDocuments stage. Uploads are categorised as of Phase D, so the required-document
/// checklist can tell what has actually been supplied. Uses IFileStorageService directly, the same
/// generic storage abstraction every other document upload in CRMS already uses.
/// </summary>
public record UploadRhshfSupportingDocumentCommand(
    string Reference, RhshfDocumentCategory Category, string FileName, string ContentType, byte[] Content,
    /// <summary>The director or manager a per-person document (CV, ID) belongs to.</summary>
    Guid? DirectorId = null, Guid? ManagementStaffId = null,
    /// <summary>Audited accounts: the financial years the file covers.</summary>
    IReadOnlyCollection<int>? Years = null)
    : IRequest<ApplicationResult>;

public class UploadRhshfSupportingDocumentHandler : IRequestHandler<UploadRhshfSupportingDocumentCommand, ApplicationResult>
{
    private const string ContainerName = "rhshf-documents";
    private const long DefaultMaxSizeBytes = 20 * 1024 * 1024;

    /// <summary>The largest file a slot takes: 20 MB for every document (raised from 10 MB on
    /// 2026-12-04; scanned audit reports and registers ran past it). Kept per category so one slot can
    /// be given its own limit again without touching the callers.</summary>
    public static long MaxSizeBytesFor(RhshfDocumentCategory category) => DefaultMaxSizeBytes;

    /// <summary>The limit as the FAC reads it, e.g. "20 MB".</summary>
    public static string MaxSizeText(RhshfDocumentCategory category) =>
        $"{MaxSizeBytesFor(category) / (1024 * 1024)} MB";

    /// <summary>
    /// The refusal for a file over the limit. The profiling page's script shows the same words before
    /// the file is sent, so the FAC reads one message whichever check catches it.
    /// </summary>
    public static string TooLargeMessage(string fileName, long sizeBytes, long maxBytes) =>
        $"\"{fileName}\" is {sizeBytes / (1024d * 1024d):0.0} MB, and this document can be up to " +
        $"{maxBytes / (1024 * 1024)} MB. Save a smaller copy (for example, scan at a lower resolution " +
        "or compress the PDF) and upload that.";

    private readonly IRhshfCreditProfileRepository _repo;
    private readonly IRhshfDocumentRequirementRepository _requirementRepo;
    private readonly IRhshfDocumentUploadValidator _validator;
    private readonly IFileStorageService _fileStorage;
    private readonly IUnitOfWork _uow;

    public UploadRhshfSupportingDocumentHandler(
        IRhshfCreditProfileRepository repo,
        IRhshfDocumentRequirementRepository requirementRepo,
        IRhshfDocumentUploadValidator validator,
        IFileStorageService fileStorage,
        IUnitOfWork uow)
    {
        _repo = repo;
        _requirementRepo = requirementRepo;
        _validator = validator;
        _fileStorage = fileStorage;
        _uow = uow;
    }

    public async Task<ApplicationResult> Handle(UploadRhshfSupportingDocumentCommand request, CancellationToken ct = default)
    {
        if (request.Content.Length == 0)
            return ApplicationResult.Failure($"\"{request.FileName}\" is empty. Check the file opens, then upload it again.");
        if (request.Content.Length > MaxSizeBytesFor(request.Category))
            return ApplicationResult.Failure(
                TooLargeMessage(request.FileName, request.Content.Length, MaxSizeBytesFor(request.Category)));

        var profile = await _repo.GetByReferenceAsync(request.Reference, ct);
        if (profile is null)
            return ApplicationResult.Failure("Case not found.");

        // Is this the kind of document the slot asked for? Checked before the bytes go anywhere:
        // a rejected file should leave nothing behind in storage.
        var requirement = (await _requirementRepo.GetActiveAsync(ct))
            .FirstOrDefault(r => r.Category == request.Category);

        var valid = _validator.Validate(requirement, request.FileName, request.Content);
        if (valid.IsFailure)
            return ApplicationResult.Failure(valid.Error);

        // The person must be on this case — the ids come from a form post, and a document filed
        // against someone else's director would be readable from the wrong case.
        if (request.DirectorId.HasValue && profile.Directors.All(d => d.Id != request.DirectorId))
            return ApplicationResult.Failure("That director is not on this case.");
        if (request.ManagementStaffId.HasValue && profile.ManagementStaff.All(m => m.Id != request.ManagementStaffId))
            return ApplicationResult.Failure("That member of management is not on this case.");
        if (profile.CurrentStage != RhshfProfilingStage.SupportingDocuments)
            return ApplicationResult.Failure("Case is not on the supporting documents stage.");

        // Audited accounts name the years they cover, from the years the slot offers. Checked here,
        // before storage, for the same reason as the format check.
        var years = request.Years?.Distinct().ToList();
        if (RhshfDocumentRequirement.IsYearTaggedCategory(request.Category))
        {
            if (years is not { Count: > 0 })
                return ApplicationResult.Failure("Tick the financial year or years this file covers, then upload it again.");
            var choices = requirement?.YearChoices(DateTime.UtcNow)
                ?? Enumerable.Range(0, RhshfDocumentRequirement.DefaultYearsRequired + 2).Select(i => DateTime.UtcNow.Year - i).ToList();
            if (years.Any(y => !choices.Contains(y)))
                return ApplicationResult.Failure(
                    $"Choose financial years from {choices.Min()} to {choices.Max()}.");
        }
        else
        {
            years = null;
        }

        // Upload next. The checks above cover everything the domain call below can refuse, so a
        // stored blob is not orphaned by a domain failure under normal operation.
        var storagePath = await _fileStorage.UploadAsync(
            ContainerName, $"{profile.Reference}/{Guid.NewGuid()}-{request.FileName}", request.Content, request.ContentType, ct);

        var result = profile.AddSupportingDocument(
            request.Category, request.FileName, request.ContentType, storagePath, request.Content.Length,
            request.DirectorId, request.ManagementStaffId,
            years, requirement?.IsYearTagged == true ? requirement.EffectiveYearsRequired : null);
        if (result.IsFailure)
            return ApplicationResult.Failure(result.Error);

        await _uow.SaveChangesAsync(ct);
        return ApplicationResult.Success();
    }
}
