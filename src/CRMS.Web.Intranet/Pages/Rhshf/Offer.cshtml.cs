using CRMS.Application.Rhshf.Commands;
using CRMS.Application.Rhshf.DTOs;
using CRMS.Application.Rhshf.Queries;
using CRMS.Domain.Aggregates.Rhshf;
using CRMS.Domain.Enums;
using CRMS.Domain.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace CRMS.Web.Intranet.Pages.Rhshf;

/// <summary>
/// FAC offer-acceptance page (design doc §3.6/§6 #10, Phase 7) — its own page, not folded into the
/// profiling wizard (different shape of interaction). Shares token/cookie-session auth with
/// Profiling.cshtml via RhshfPublicPageModel.
/// </summary>
public class OfferModel : RhshfPublicPageModel
{
    private readonly GetRhshfCaseWorkspaceHandler _workspaceHandler;
    private readonly GetRhshfOfferHandler _offerHandler;
    private readonly UploadSignedOfferHandler _uploadHandler;
    private readonly RemoveSignedOfferDocumentHandler _removeHandler;
    private readonly DownloadRhshfOfferDocumentHandler _downloadSignedHandler;
    private readonly AcceptRhshfOfferHandler _acceptHandler;
    private readonly RejectRhshfOfferHandler _rejectHandler;
    private readonly GetRhshfLoanRecommendationHandler _recommendationHandler;
    private readonly IFileStorageService _fileStorage;

    public OfferModel(
        VerifyRhshfProfilingTokenHandler verifyHandler,
        GetRhshfCaseWorkspaceHandler workspaceHandler,
        GetRhshfOfferHandler offerHandler,
        UploadSignedOfferHandler uploadHandler,
        RemoveSignedOfferDocumentHandler removeHandler,
        DownloadRhshfOfferDocumentHandler downloadSignedHandler,
        AcceptRhshfOfferHandler acceptHandler,
        RejectRhshfOfferHandler rejectHandler,
        GetRhshfLoanRecommendationHandler recommendationHandler,
        IFileStorageService fileStorage)
        : base(verifyHandler)
    {
        _recommendationHandler = recommendationHandler;
        _workspaceHandler = workspaceHandler;
        _offerHandler = offerHandler;
        _uploadHandler = uploadHandler;
        _removeHandler = removeHandler;
        _downloadSignedHandler = downloadSignedHandler;
        _acceptHandler = acceptHandler;
        _rejectHandler = rejectHandler;
        _fileStorage = fileStorage;
    }

    public RhshfCaseWorkspaceDto? Workspace { get; private set; }
    public RhshfOfferDto? Offer { get; private set; }

    /// <summary>The bank's reduction of the EOPs, when the offer is for the reduced amount; null when
    /// the offer is for the EOP as sent. The FAC accepts here, so it sees what changed and why
    /// (CRMSQA#25).</summary>
    public RhshfRecommendationBreakdown? Reduction { get; private set; }

    /// <summary>The farmers this offer finances: the recommendation's when the EOPs were reduced, as
    /// the offer letter prints them, else the portal's count (CRMSQA#25).</summary>
    public int? FarmersFinanced => Reduction is { } r
        ? r.Eops.Where(e => !e.Excluded).Select(e => e.Farmers).Aggregate((int?)0, (sum, f) => f is null ? sum : sum + f)
        : Workspace?.FarmersFinanced;

    /// <summary>Nigeria keeps West Africa Time all year (UTC+1, no daylight saving). The host runs on
    /// UTC, so ToLocalTime() showed the FAC a time an hour behind the portal's (CRMSQA#25).</summary>
    public static string Wat(DateTime utc, string format) => utc.AddHours(1).ToString(format) + " WAT";

    // Display-state flags, kept here so the Razor page stays free of code-block logic.
    public bool KfsIssued => !string.IsNullOrEmpty(Offer?.KfsDocumentPath);
    public bool IsDecided => Offer is not null && Offer.Status != RhshfOfferStatus.Generated;
    public bool HasSignedLetter => Offer?.SignedDocuments
        .Any(d => d.Kind is RhshfOfferDocumentKind.SignedOfferLetter or RhshfOfferDocumentKind.Other) ?? false;
    public bool HasSignedKfs => Offer?.SignedDocuments.Any(d => d.Kind == RhshfOfferDocumentKind.SignedKfs) ?? false;
    /// <summary>Mirror of RhshfOffer.Accept()'s precondition — a signed offer letter, plus a signed KFS
    /// when one was issued.</summary>
    public bool CanAccept => HasSignedLetter && (!KfsIssued || HasSignedKfs);

    [TempData]
    public string? ErrorMessage { get; set; }

    [TempData]
    public string? SuccessMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(string reference, string? token, CancellationToken ct)
    {
        var entryResult = await TryEnterAsync(reference, token, ct);
        if (entryResult is not null)
            return entryResult;

        await LoadAsync(reference, ct);
        if (Workspace is null)
        {
            IsExpired = true;
            return Page();
        }

        return Page();
    }

    /// <summary>GET /rhshf/offer/{reference}?handler=Download — streams the generated offer PDF,
    /// gated by the same cookie session as everything else on this page.</summary>
    public async Task<IActionResult> OnGetDownloadAsync(string reference, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var offerResult = await _offerHandler.Handle(new GetRhshfOfferQuery(reference), ct);
        if (!offerResult.IsSuccess)
            return NotFound();

        var bytes = await _fileStorage.DownloadAsync(offerResult.Data!.OfferDocumentPath, ct);
        return File(bytes, "application/pdf", $"{reference}-offer.pdf");
    }

    /// <summary>GET /rhshf/offer/{reference}?handler=DownloadKfs — the Key Facts Statement.</summary>
    public async Task<IActionResult> OnGetDownloadKfsAsync(string reference, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var offerResult = await _offerHandler.Handle(new GetRhshfOfferQuery(reference), ct);
        if (!offerResult.IsSuccess || string.IsNullOrEmpty(offerResult.Data!.KfsDocumentPath))
            return NotFound();

        var bytes = await _fileStorage.DownloadAsync(offerResult.Data.KfsDocumentPath, ct);
        return File(bytes, "application/pdf", $"{reference}-kfs.pdf");
    }

    /// <summary>GET /rhshf/offer/{reference}?handler=DownloadSigned&amp;documentId=… — lets the FAC
    /// retrieve a signed copy they uploaded. The id is verified against this case's own offer so a
    /// session scoped to one reference can't pull another case's document.</summary>
    public async Task<IActionResult> OnGetDownloadSignedAsync(string reference, Guid documentId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var offerResult = await _offerHandler.Handle(new GetRhshfOfferQuery(reference), ct);
        if (!offerResult.IsSuccess || offerResult.Data!.SignedDocuments.All(d => d.Id != documentId))
            return NotFound();

        var fileResult = await _downloadSignedHandler.Handle(new DownloadRhshfOfferDocumentQuery(documentId), ct);
        if (!fileResult.IsSuccess)
            return NotFound();

        return File(fileResult.Data!.Content, fileResult.Data.ContentType, fileResult.Data.FileName);
    }

    public async Task<IActionResult> OnPostUploadAsync(
        string reference, IFormFile? file, CRMS.Domain.Enums.RhshfOfferDocumentKind kind, CancellationToken ct)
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
            new UploadSignedOfferCommand(reference, file.FileName, file.ContentType, ms.ToArray(), kind), ct);

        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = $"\"{file.FileName}\" uploaded.";

        return RedirectToPage(new { reference });
    }

    /// <summary>Removes a signed upload the FAC got wrong, so they can re-upload the right file.
    /// Only works while the offer is undecided (enforced in the domain).</summary>
    public async Task<IActionResult> OnPostRemoveDocumentAsync(string reference, Guid documentId, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _removeHandler.Handle(new RemoveSignedOfferDocumentCommand(reference, documentId), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;
        else
            SuccessMessage = "File removed. You can upload a replacement.";

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostAcceptAsync(string reference, string? notes, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _acceptHandler.Handle(new AcceptRhshfOfferCommand(reference, notes), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    public async Task<IActionResult> OnPostRejectAsync(string reference, string? notes, CancellationToken ct)
    {
        if (!await IsAuthorizedForReferenceAsync(reference))
            return RedirectToPage("SessionExpired");

        var result = await _rejectHandler.Handle(new RejectRhshfOfferCommand(reference, notes), ct);
        if (!result.IsSuccess)
            ErrorMessage = result.Error;

        return RedirectToPage(new { reference });
    }

    private async Task LoadAsync(string reference, CancellationToken ct)
    {
        var workspaceResult = await _workspaceHandler.Handle(new GetRhshfCaseWorkspaceQuery(reference), ct);
        Workspace = workspaceResult.IsSuccess ? workspaceResult.Data : null;

        var offerResult = await _offerHandler.Handle(new GetRhshfOfferQuery(reference), ct);
        Offer = offerResult.IsSuccess ? offerResult.Data : null;

        // Only the recommendation the offer was made on: reduced, and for the amount offered.
        if (Offer is null)
            return;
        var recommendationResult = await _recommendationHandler.Handle(new GetRhshfLoanRecommendationQuery(reference), ct);
        if (recommendationResult.IsSuccess
            && recommendationResult.Data!.Current is { IsReduced: true } current
            && current.RecommendedLoanAmount == Offer.ApprovedAmount)
            Reduction = current.Breakdown;
    }
}
