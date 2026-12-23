using CRMS.Application.Common;
using CRMS.Application.Rhshf.Interfaces;
using CRMS.Application.Rhshf.Services;

namespace CRMS.Application.Rhshf.Commands;

/// <summary>The credit paper as a PDF, for anyone who can open the case. <paramref name="PaperId"/>
/// picks an earlier version; null prints the current cycle's paper, marked as a draft until frozen.</summary>
public record GenerateRhshfCreditPaperPdfCommand(
    string Reference, Guid? PaperId, string GeneratedByUserName, string BankName) : IRequest<ApplicationResult<byte[]>>;

public class GenerateRhshfCreditPaperPdfHandler : IRequestHandler<GenerateRhshfCreditPaperPdfCommand, ApplicationResult<byte[]>>
{
    private readonly RhshfCreditPaperPrintLoader _loader;
    private readonly IRhshfCreditPaperPdfGenerator _generator;

    public GenerateRhshfCreditPaperPdfHandler(RhshfCreditPaperPrintLoader loader, IRhshfCreditPaperPdfGenerator generator)
    {
        _loader = loader;
        _generator = generator;
    }

    public async Task<ApplicationResult<byte[]>> Handle(GenerateRhshfCreditPaperPdfCommand request, CancellationToken ct = default)
    {
        var print = await _loader.LoadAsync(request.Reference, request.PaperId, frozenOnly: false,
            request.GeneratedByUserName, request.BankName, ct);
        return print is null
            ? ApplicationResult<byte[]>.Failure("There is no credit paper to print.")
            : ApplicationResult<byte[]>.Success(_generator.Generate(print));
    }
}
