using CRMS.Application.Rhshf.Services;

namespace CRMS.Application.Rhshf.Interfaces;

/// <summary>The MCC credit paper as a PDF: its sections in order, the officer's formatted text, its
/// tables, and the sign-off block filled from the people recorded on the case.</summary>
public interface IRhshfCreditPaperPdfGenerator
{
    byte[] Generate(RhshfCreditPaperPrint print);
}
