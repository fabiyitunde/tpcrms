using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.Web.Intranet.Pages.Rhshf;

/// <summary>
/// The FAC-facing profiling form (§4.3 of the integration brief). Token/cookie-session auth is
/// shared via RhshfPublicPageModel (design doc §6 #5) — this class only handles profiling's own
/// 5-stage content.
/// <para>
/// Request limits are set here rather than left to the server defaults: the largest slot takes
/// 20 MB (the farmers register), and the form adds a little on top. The proxy in front of the app
/// must allow the same (.platform/nginx/conf.d/upload-size.conf on Elastic Beanstalk).
/// </para>
/// </summary>
[RequestSizeLimit(MaxRequestBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
public class ProfilingModel : RhshfPublicPageModel
{
    private const long MaxRequestBytes = 25 * 1024 * 1024;

    private readonly GetRhshfProfilingSessionHandler _sessionHandler;
    private readonly EnsureRhshfBureauCheckHandler _bureauHandler;
    private readonly AdvanceRhshfProfilingStageHandler _advanceHandler;
    private readonly GoToRhshfProfilingStageHandler _goToStageHandler;
    private readonly UploadRhshfSupportingDocumentHandler _uploadHandler;
    private readonly AddRhshfProfilingFarmPlanHandler _addFarmPlanHandler;
    private readonly RemoveRhshfProfilingFarmPlanHandler _removeFarmPlanHandler;
    private readonly RemoveRhshfProfilingDocumentHandler _removeDocumentHandler;
    private readonly AddRhshfDirectorHandler _addDirectorHandler;
    private readonly UpdateRhshfDirectorHandler _updateDirectorHandler;
    private readonly RemoveRhshfDirectorHandler _removeDirectorHandler;
    private readonly PullRhshfDirectorsFromCbsHandler _pullDirectorsHandler;
    private readonly AddRhshfGuarantorHandler _addGuarantorHandler;
    private readonly RemoveRhshfGuarantorHandler _removeGuarantorHandler;
    private readonly AddRhshfProfilingCollateralHandler _addCollateralHandler;
    private readonly RemoveRhshfProfilingCollateralHandler _removeCollateralHandler;
    private readonly UploadRhshfProfilingCollateralDocumentHandler _uploadCollateralDocHandler;
    private readonly GetRhshfFacDocumentFileHandler _documentFileHandler;
    private readonly GetReusableRhshfDocumentsHandler _reusableDocumentsHandler;
    private readonly ReuseRhshfSupportingDocumentHandler _reuseDocumentHandler;
    private readonly UpdateRhshfDirectorShareholdingHandler _updateDirectorShareholdingHandler;
    private readonly UpdateRhshfGuarantorFromProfilingHandler _updateGuarantorHandler;
    private readonly GetRhshfGuarantorsHandler _guarantorsHandler;
    private readonly UpdateRhshfDirectorIdentityHandler _updateDirectorIdentityHandler;
    private readonly AddRhshfManagementStaffHandler _addManagementStaffHandler;
    private readonly UpdateRhshfManagementStaffHandler _updateManagementStaffHandler;
    private readonly RemoveRhshfManagementStaffHandler _removeManagementStaffHandler;
    private readonly SetRhshfChiefPromoterHandler _setChiefPromoterHandler;

    public ProfilingModel(
        VerifyRhshfProfilingTokenHandler verifyHandler,
        GetRhshfProfilingSessionHandler sessionHandler,
        EnsureRhshfBureauCheckHandler bureauHandler,
        AdvanceRhshfProfilingStageHandler advanceHandler,
        GoToRhshfProfilingStageHandler goToStageHandler,
        UploadRhshfSupportingDocumentHandler uploadHandler,
        AddRhshfProfilingFarmPlanHandler addFarmPlanHandler,
        RemoveRhshfProfilingFarmPlanHandler removeFarmPlanHandler,
        RemoveRhshfProfilingDocumentHandler removeDocumentHandler,
        AddRhshfDirectorHandler addDirectorHandler,
        UpdateRhshfDirectorHandler updateDirectorHandler,
        RemoveRhshfDirectorHandler removeDirectorHandler,
        PullRhshfDirectorsFromCbsHandler pullDirectorsHandler,
        AddRhshfGuarantorHandler addGuarantorHandler,
        RemoveRhshfGuarantorHandler removeGuarantorHandler,
        AddRhshfProfilingCollateralHandler addCollateralHandler,
        RemoveRhshfProfilingCollateralHandler removeCollateralHandler,
        UploadRhshfProfilingCollateralDocumentHandler uploadCollateralDocHandler,
        GetRhshfFacDocumentFileHandler documentFileHandler,
        GetReusableRhshfDocumentsHandler reusableDocumentsHandler,
        ReuseRhshfSupportingDocumentHandler reuseDocumentHandler,
        UpdateRhshfDirectorShareholdingHandler updateDirectorShareholdingHandler,
        UpdateRhshfGuarantorFromProfilingHandler updateGuarantorHandler,
        GetRhshfGuarantorsHandler guarantorsHandler,
        UpdateRhshfDirectorIdentityHandler updateDirectorIdentityHandler,
        AddRhshfManagementStaffHandler addManagementStaffHandler,
        UpdateRhshfManagementStaffHandler updateManagementStaffHandler,
        RemoveRhshfManagementStaffHandler removeManagementStaffHandler,
        SetRhshfChiefPromoterHandler setChiefPromoterHandler)
        : base(verifyHandler)
    {
        _sessionHandler = sessionHandler;
        _bureauHandler = bureauHandler;
        _advanceHandler = advanceHandler;
        _goToStageHandler = goToStageHandler;
        _uploadHandler = uploadHandler;
        _addFarmPlanHandler = addFarmPlanHandler;
        _removeFarmPlanHandler = removeFarmPlanHandler;
        _removeDocumentHandler = removeDocumentHandler;
        _addDirectorHandler = addDirectorHandler;
        _updateDirectorHandler = updateDirectorHandler;
        _removeDirectorHandler = removeDirectorHandler;
        _pullDirectorsHandler = pullDirectorsHandler;
        _addGuarantorHandler = addGuarantorHandler;
        _removeGuarantorHandler = removeGuarantorHandler;
        _addCollateralHandler = addCollateralHandler;
        _removeCollateralHandler = removeCollateralHandler;
        _uploadCollateralDocHandler = uploadCollateralDocHandler;
        _documentFileHandler = documentFileHandler;
        _reusableDocumentsHandler = reusableDocumentsHandler;
        _reuseDocumentHandler = reuseDocumentHandler;
        _updateDirectorShareholdingHandler = updateDirectorShareholdingHandler;
        _updateGuarantorHandler = updateGuarantorHandler;
        _guarantorsHandler = guarantorsHandler;
        _updateDirectorIdentityHandler = updateDirectorIdentityHandler;
        _addManagementStaffHandler = addManagementStaffHandler;
        _updateManagementStaffHandler = updateManagementStaffHandler;
        _removeManagementStaffHandler = removeManagementStaffHandler;
        _setChiefPromoterHandler = setChiefPromoterHandler;
    }

    public RhshfProfilingSessionDto? Session { get; private set; }

    /// <summary>Credit Appraisal Memoranda this FAC supplied on its earlier cases, offered as an
    /// alternative to uploading the file again. Loaded only while the CAM slot is unfilled on the
    /// documents stage; empty everywhere else.</summary>
    public List<RhshfReusableDocumentDto> ReusableCamDocuments { get; private set; } = [];

    [TempData]
    public string? ErrorMessage { get; set; }

    [TempData]
    public string? SuccessMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(string reference, string? token, CancellationToken ct)
    {
        var entryResult = await TryEnterAsync(reference, token, ct);
        if (entryResult is not null)
            return entryResult;

        var loaded = await LoadSessionAsync(reference, ct);
        if (!loaded)
        {
            IsExpired = true;
            return Page();
        }

        // Profiling is finished and there is an offer: that is the page the FAC needs, accepted or not
        // (CRMSQA#25). A correction reopens a stage, so this never hides one.
        if (Session!.CurrentStage is null && Session.HasOffer)
            return RedirectToPage("Offer", new { reference });

        if (Session.CurrentStage == RhshfProfilingStage.CreditBureauCheck
            && Session.BureauCheckOutcome == RhshfBureauOutcome.NotRun)
        {
            await _bureauHandler.Handle(new EnsureRhshfBureauCheckCommand(reference), ct);
            await LoadSessionAsync(reference, ct);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync(string reference, RhshfProfilingStage stage, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // IP/user-agent give the stage confirmation a thin audit trail — profiling is
        // token-authenticated against the case, so there is no individual user identity to record.
        var result = await _advanceHandler.Handle(
            new AdvanceRhshfProfilingStageCommand(
                reference, stage,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                Request.Headers.UserAgent.ToString()),
            ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostGoToStageAsync(string reference, RhshfProfilingStage stage, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _goToStageHandler.Handle(new GoToRhshfProfilingStageCommand(reference, stage), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostAddFarmPlanAsync(
        string reference, string crop, decimal hectares, decimal yieldPerHa, decimal pricePerKg, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _addFarmPlanHandler.Handle(
            new AddRhshfProfilingFarmPlanCommand(reference, crop, hectares, yieldPerHa, pricePerKg), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"\"{crop}\" added to the farm plan.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveFarmPlanAsync(string reference, Guid planId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeFarmPlanHandler.Handle(new RemoveRhshfProfilingFarmPlanCommand(reference, planId), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveDocumentAsync(string reference, Guid documentId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeDocumentHandler.Handle(new RemoveRhshfProfilingDocumentCommand(reference, documentId), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostReuseDocumentAsync(string reference, Guid sourceDocumentId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _reuseDocumentHandler.Handle(
            new ReuseRhshfSupportingDocumentCommand(reference, sourceDocumentId), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Document carried over from your earlier application. Replace it if a newer version applies.";

        return RedirectToPage(new { reference });
    }

    // ── Reading back an upload ────────────────────────────────────────────────────────────────────
    // The FAC could attach and delete files but never see what was actually on file — which matters
    // now that submission requires a document on every security instrument. Preview serves inline (an
    // iframe/img in a modal on the page), download serves as an attachment. Both go through the
    // case-scoped query, so a document id from another case is refused even with a valid session; the
    // staff /api/rhshf-*-documents routes are deliberately NOT reused here, since those carry no auth.

    public Task<IActionResult> OnGetPreviewDocumentAsync(string reference, Guid documentId, RhshfFacDocumentKind kind, CancellationToken ct)
        => ServeDocumentAsync(reference, documentId, kind, asAttachment: false, ct);

    public Task<IActionResult> OnGetDownloadDocumentAsync(string reference, Guid documentId, RhshfFacDocumentKind kind, CancellationToken ct)
        => ServeDocumentAsync(reference, documentId, kind, asAttachment: true, ct);

    private async Task<IActionResult> ServeDocumentAsync(
        string reference, Guid documentId, RhshfFacDocumentKind kind, bool asAttachment, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _documentFileHandler.Handle(new GetRhshfFacDocumentFileQuery(reference, documentId, kind), ct);
        if (!result.IsSuccess || result.Data is null)
            return NotFound(result.Error ?? "Document not found.");

        var file = result.Data;
        if (asAttachment)
            return File(file.Content, file.ContentType, file.FileName);

        // Inline, so the browser's own PDF/image viewer renders it inside the modal's frame.
        Response.Headers.ContentDisposition = $"inline; filename=\"{file.FileName}\"";
        return File(file.Content, file.ContentType);
    }

    public async Task<IActionResult> OnPostAddDirectorAsync(
        string reference, string fullName, string? bvn, decimal? shareholdingPercent, bool isChairman,
        string? email, string? phoneNumber, string? nin, RhshfMeansOfIdType? meansOfIdType,
        string? meansOfIdNumber, DateTime? meansOfIdExpiry, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // The FAC is token-authenticated against the case, not an individual user — no UserId to record.
        var result = await _addDirectorHandler.Handle(
            new AddRhshfDirectorCommand(reference, fullName, bvn, shareholdingPercent, isChairman, email, phoneNumber, Guid.Empty,
                nin, meansOfIdType, meansOfIdNumber, meansOfIdExpiry), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"Director \"{fullName}\" added.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUpdateDirectorBvnAsync(
        string reference, Guid directorId, string? bvn, decimal? shareholdingPercent, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // Shareholding is carried through from the row so setting the BVN doesn't wipe it.
        var result = await _updateDirectorHandler.Handle(
            new UpdateRhshfDirectorCommand(reference, directorId, bvn, shareholdingPercent, Guid.Empty), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Director BVN updated.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUpdateDirectorShareholdingAsync(
        string reference, Guid directorId, decimal? shareholdingPercent, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // Its own command rather than UpdateRhshfDirectorCommand: that one writes the BVN too, and
        // this form has no BVN to send back (the session DTO exposes presence only), so it would
        // post a null and wipe it.
        var result = await _updateDirectorShareholdingHandler.Handle(
            new UpdateRhshfDirectorShareholdingCommand(reference, directorId, shareholdingPercent, Guid.Empty), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Shareholding updated.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUpdateDirectorIdentityAsync(
        string reference, Guid directorId, string? nin, string? phoneNumber, string? email,
        RhshfMeansOfIdType? meansOfIdType, string? meansOfIdNumber, DateTime? meansOfIdExpiry, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _updateDirectorIdentityHandler.Handle(new UpdateRhshfDirectorIdentityCommand(
            reference, directorId, nin, phoneNumber, email, meansOfIdType, meansOfIdNumber, meansOfIdExpiry, Guid.Empty), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Director details saved.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostAddManagementStaffAsync(
        string reference, string fullName, string position, string? phoneNumber, string? email, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _addManagementStaffHandler.Handle(
            new AddRhshfManagementStaffCommand(reference, fullName, position, phoneNumber, email, Guid.Empty), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"\"{fullName}\" added to management staff.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUpdateManagementStaffAsync(
        string reference, Guid staffId, string fullName, string position, string? phoneNumber, string? email, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _updateManagementStaffHandler.Handle(
            new UpdateRhshfManagementStaffCommand(reference, staffId, fullName, position, phoneNumber, email, Guid.Empty), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Management staff details saved.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveManagementStaffAsync(string reference, Guid staffId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeManagementStaffHandler.Handle(new RemoveRhshfManagementStaffCommand(reference, staffId, Guid.Empty), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostSetChiefPromoterAsync(string reference, Guid? personId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _setChiefPromoterHandler.Handle(new SetRhshfChiefPromoterCommand(reference, personId, Guid.Empty), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Chief Promoter updated.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveDirectorAsync(string reference, Guid directorId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeDirectorHandler.Handle(new RemoveRhshfDirectorCommand(reference, directorId, Guid.Empty), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostPullDirectorsAsync(string reference, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _pullDirectorsHandler.Handle(new PullRhshfDirectorsFromCbsCommand(reference), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = result.Data > 0
                ? $"{result.Data} director(s) pulled from core banking — please confirm their BVNs."
                : "No new directors with a BVN were found on the core-banking record.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostAddGuarantorAsync(
        string reference, RhshfGuarantorType guarantorType, string fullName, string? bvn, string? rcNumber,
        RhshfGuarantorRelationship? relationshipCategory, string? relationshipOther,
        decimal? guaranteeAmount, string? phoneNumber, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _addGuarantorHandler.Handle(
            new AddRhshfGuarantorCommand(reference, Guid.Empty, guarantorType, fullName, bvn, rcNumber,
                relationshipCategory, relationshipOther, phoneNumber, null, null, guaranteeAmount, null), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"Guarantor \"{fullName}\" added.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUpdateGuarantorAsync(
        string reference, Guid guarantorId, RhshfGuarantorType guarantorType, string fullName,
        string? bvn, string? rcNumber, RhshfGuarantorRelationship? relationshipCategory,
        string? relationshipOther, decimal? guaranteeAmount, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // Case scoping lives in the command: it refuses a guarantor belonging to another case, and
        // leaves the staff-recorded contact fields alone.
        var result = await _updateGuarantorHandler.Handle(
            new UpdateRhshfGuarantorFromProfilingCommand(
                reference, guarantorId, guarantorType, fullName, bvn, rcNumber,
                relationshipCategory, relationshipOther, guaranteeAmount), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"Guarantor \"{fullName}\" updated.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveGuarantorAsync(string reference, Guid guarantorId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        // The session is authenticated against one case, but RemoveRhshfGuarantorCommand is shared
        // with the staff side and carries no profile scoping — so without this, a valid token for one
        // case could delete a guarantor off another by posting its id.
        if (!await GuarantorBelongsToCaseAsync(reference, guarantorId, ct))
        {
            ErrorMessage = "Guarantor not found on this case.";
            return RedirectToPage(new { reference });
        }

        var result = await _removeGuarantorHandler.Handle(new RemoveRhshfGuarantorCommand(guarantorId), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    private async Task<bool> GuarantorBelongsToCaseAsync(string reference, Guid guarantorId, CancellationToken ct)
    {
        var guarantors = await _guarantorsHandler.Handle(new GetRhshfGuarantorsQuery(reference), ct);
        return guarantors.IsSuccess && guarantors.Data is not null
               && guarantors.Data.Any(g => g.Id == guarantorId);
    }

    public async Task<IActionResult> OnPostAddCollateralAsync(
        string reference, RhshfCollateralType collateralType, string? referenceNumber, string? notes,
        string? guarantorBankName, decimal? guaranteeAmount, bool isUnconditional,
        decimal? crgCoveragePercentage,
        string? propertyDescription, decimal? propertyValue, string? titleReferenceNumber, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _addCollateralHandler.Handle(
            new AddRhshfProfilingCollateralCommand(
                reference, collateralType, referenceNumber, notes,
                guarantorBankName, guaranteeAmount, isUnconditional,
                crgCoveragePercentage, propertyDescription, propertyValue, titleReferenceNumber), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "Collateral added.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUploadCollateralDocumentAsync(
        string reference, Guid collateralId, IFormFile? file, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        if (file is null || file.Length == 0)
        {
            ErrorMessage = "Please choose a file to upload.";
            return RedirectToPage(new { reference });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);

        var result = await _uploadCollateralDocHandler.Handle(
            new UploadRhshfProfilingCollateralDocumentCommand(reference, collateralId, file.FileName, file.ContentType, ms.ToArray()), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"\"{file.FileName}\" attached to the collateral.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRemoveCollateralAsync(string reference, Guid collateralId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeCollateralHandler.Handle(new RemoveRhshfProfilingCollateralCommand(reference, collateralId), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostUploadAsync(
        string reference, RhshfDocumentCategory category, IFormFile? file, CancellationToken ct,
        Guid? directorId = null, Guid? managementStaffId = null, int[]? years = null)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        if (file is null || file.Length == 0)
        {
            ErrorMessage = "Please choose a file to upload.";
            return RedirectToPage(new { reference });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);

        var result = await _uploadHandler.Handle(
            new UploadRhshfSupportingDocumentCommand(reference, category, file.FileName, file.ContentType, ms.ToArray(),
                directorId, managementStaffId, years), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"\"{file.FileName}\" uploaded.";

        return RedirectToPage(new { reference });
    }

    /// <summary>Whether an admin has made this director/management item mandatory. Unknown keys
    /// read as optional, so a row the seeder has not added yet never blocks anything.</summary>
    public bool IsRequired(RhshfProfilingFieldKey key) =>
        Session?.FieldMandatory?.GetValueOrDefault(key.ToString()) ?? false;

    /// <summary>Opens the director's details panel while something the bank requires is missing.</summary>
    public bool DirectorNeedsDetails(RhshfProfilingDirectorDto d) =>
        (IsRequired(RhshfProfilingFieldKey.DirectorNin) && !d.HasNin)
        || (IsRequired(RhshfProfilingFieldKey.DirectorPhone) && string.IsNullOrWhiteSpace(d.PhoneNumber))
        || (IsRequired(RhshfProfilingFieldKey.DirectorMeansOfId)
            && (d.MeansOfIdType is null || d.MeansOfIdExpiry is { } exp && exp.Date < DateTime.UtcNow.Date));

    public static string IdTypeLabel(RhshfMeansOfIdType type) => Models.RhshfDisplayNames.MeansOfIdLabel(type);

    /// <summary>One upload slot on a per-person requirement.</summary>
    public record PersonSlot(string Name, RhshfDocumentCategory Category, Guid? DirectorId, Guid? ManagementStaffId,
        IReadOnlyList<RhshfDocumentFormat>? AllowedFormats);

    /// <summary>
    /// The people a per-person requirement asks for a file from. The Chief Promoter's CV normally
    /// has no slot of its own — it is the CV on that person's row — so it only renders one when the
    /// matching per-person CV requirement is switched off and the promoter would otherwise have
    /// nowhere to upload it.
    /// </summary>
    public IReadOnlyList<PersonSlot> PeopleFor(RhshfDocumentRequirementStatusDto req)
    {
        if (Session is null) return [];
        var managers = Session.ManagementStaff ?? [];
        var formatsFor = (RhshfDocumentCategory c) =>
            Session.DocumentRequirements.FirstOrDefault(r => r.Category == c)?.AllowedFormats ?? req.AllowedFormats;

        switch (req.AppliesTo)
        {
            case RhshfRequirementAppliesTo.EachDirector:
                return Session.Directors.Select(d => new PersonSlot(d.FullName, req.Category, d.Id, null, req.AllowedFormats)).ToList();
            case RhshfRequirementAppliesTo.EachManagementStaff:
                return managers.Select(m => new PersonSlot(m.FullName, req.Category, null, m.Id, req.AllowedFormats)).ToList();
            case RhshfRequirementAppliesTo.ChiefPromoter:
                var active = Session.DocumentRequirements.Select(r => r.Category).ToHashSet();
                if (Session.Directors.FirstOrDefault(d => d.IsChiefPromoter) is { } pd
                    && !active.Contains(RhshfDocumentCategory.DirectorCv))
                    return [new PersonSlot(pd.FullName, RhshfDocumentCategory.DirectorCv, pd.Id, null, formatsFor(RhshfDocumentCategory.DirectorCv))];
                if (managers.FirstOrDefault(m => m.IsChiefPromoter) is { } pm
                    && !active.Contains(RhshfDocumentCategory.ManagementCv))
                    return [new PersonSlot(pm.FullName, RhshfDocumentCategory.ManagementCv, null, pm.Id, formatsFor(RhshfDocumentCategory.ManagementCv))];
                return [];
            default:
                return [];
        }
    }

    private async Task<bool> LoadSessionAsync(string reference, CancellationToken ct)
    {
        var result = await _sessionHandler.Handle(new GetRhshfProfilingSessionQuery(reference), ct);
        if (!result.IsSuccess)
            return false;

        Session = result.Data;

        // Only on the documents stage, and only while the slot is still empty — this is an extra
        // query, and offering a carry-over for something already attached would just be noise.
        var camRequirement = Session!.DocumentRequirements
            .FirstOrDefault(r => r.Category == RhshfDocumentCategory.CreditAppraisalMemorandum);
        if (Session.CurrentStage == RhshfProfilingStage.SupportingDocuments
            && camRequirement is not null && !camRequirement.IsSatisfied)
        {
            var reusable = await _reusableDocumentsHandler.Handle(
                new GetReusableRhshfDocumentsQuery(reference, RhshfDocumentCategory.CreditAppraisalMemorandum), ct);
            if (reusable.IsSuccess && reusable.Data is not null)
                ReusableCamDocuments = reusable.Data;
        }

        return true;
    }
}
