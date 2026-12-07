using BemAqui.BuildingBlocks.Pdf;
using BemAqui.Commercial.Domain;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Commercial.Application.Documents;

/// <summary>
/// O que o PDF mostra (COM-03 CA 1 e 2): montado do DTO sem custo; não existe campo de custo, markup, margem, cargo ou
/// custo-hora aqui, para nenhum usuário.
/// </summary>
public sealed record QuotePdfModel(
    string Number, int Revision, DateOnly IssueDate, QuotePdfCustomer Customer, IReadOnlyList<QuotePdfItem> Items, decimal Total,
    IReadOnlyList<QuotePdfMilestone> Milestones, DateOnly? ValidUntil, int? DeliveryDays, string? Notes, PdfMark Mark = PdfMark.None, string? Notice = null,
    IReadOnlyList<SubscriptionPdfBlock>? Subscriptions = null, IReadOnlyList<BemAqui.BuildingBlocks.Terms.TermsBlock>? Terms = null);

/// <summary>Marca e faixa do PDF do orçamento pela situação da revisão (EXP-03 CA 8), sem banco.</summary>
public static class QuotePdf
{
    public const string RejectedNotice = "Orçamento recusado";

    /// <summary>Vencido: só a faixa com a data (sem marca d'água); recusado: "Cancelado" e a faixa; rascunho, enviado e aprovado: nada.</summary>
    public static (PdfMark Mark, string? Notice) Mark(QuoteStatus status, DateOnly? validUntil, DateTimeOffset? expiredAt) => status switch
    {
        QuoteStatus.Expired => (PdfMark.None,
            $"Validade vencida em {(validUntil is { } v ? PdfTheme.Date(v) : expiredAt is { } e ? PdfTheme.DateTime(e)[..10] : "—")}: reabra com uma nova revisão."),
        QuoteStatus.Rejected => (PdfMark.Cancelled, RejectedNotice),
        _ => (PdfMark.None, null),
    };
}

public sealed record QuotePdfCustomer(string Name, string? Document, string? SiteAddress, string? Contact);

/// <param name="Specification">Bloco "Especificação técnica" do memorial aplicado (CFG-03d CA 3); nulo sem memorial.</param>
public sealed record QuotePdfItem(int Sequence, string Description, decimal Quantity, string? Unit, decimal UnitPrice, decimal Total, SpecPdfBlock? Specification = null);

public sealed record QuotePdfMilestone(string Description, decimal Percent, decimal Amount, string When);

/// <summary>Bloco "Assinatura" do PDF do orçamento e do contrato (REC-01a CA 11): o plano e as cláusulas em linguagem clara; ausente sem plano.</summary>
public sealed record SubscriptionPdfBlock(string PlanName, IReadOnlyList<SubscriptionPdfClause> Clauses, string? Status = null);

public sealed record SubscriptionPdfClause(string Label, string Text);

/// <summary>Montagem do bloco a partir das condições (sem banco).</summary>
public static class SubscriptionPdf
{
    public static SubscriptionPdfBlock Block(string planName, SubscriptionTerms terms, ExecutionKind kind, string? stageName, string? status = null,
        decimal? quantity = null, decimal? unitPrice = null) =>
        new(planName, SubscriptionTexts.Clauses(terms, kind, stageName, quantity, unitPrice).Select(c => new SubscriptionPdfClause(c.Label, c.Text)).ToList(), status);

    /// <summary>O bloco no corpo do PDF: um quadro por plano, com o rótulo de cada cláusula em destaque.</summary>
    public static void Compose(IContainer container, IReadOnlyList<SubscriptionPdfBlock> blocks) => container.Column(col =>
    {
        col.Spacing(6);
        foreach (var block in blocks)
        {
            col.Item().Background(PdfTheme.Surface).Padding(8).Column(inner =>
            {
                inner.Item().Text("Plano: " + block.PlanName + (block.Status is { } s ? " · " + s : string.Empty)).SemiBold();
                foreach (var clause in block.Clauses)
                {
                    inner.Item().Text(t =>
                    {
                        t.Span(clause.Label + ": ").SemiBold();
                        t.Span(clause.Text);
                    });
                }
            });
        }
    });
}
