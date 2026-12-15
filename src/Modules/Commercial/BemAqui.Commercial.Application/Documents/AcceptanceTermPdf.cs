using BemAqui.BuildingBlocks.Pdf;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Commercial.Application.Documents;

/// <summary>Item do checklist no termo (EXE-06 CA 1): texto e situação por extenso.</summary>
public sealed record AcceptanceTermCheck(string Text, string Result);

/// <summary>Etapa no termo (EXE-06 CA 1): letra, nome, papel e situação por extenso, data da conclusão e o checklist. Sem horas nem responsável.</summary>
public sealed record AcceptanceTermStage(string Code, string Name, string Role, string Status, DateOnly? CompletedOn, IReadOnlyList<AcceptanceTermCheck> Checklist);

/// <summary>Entregável no termo (EXE-06 CA 1): o item do projeto, só descrição e quantidade (sem preço).</summary>
public sealed record AcceptanceTermItem(int Sequence, string Description, decimal Quantity);

/// <summary>
/// O que o termo de aceite mostra (EXE-06 CA 1 e 2): projeto, contrato, cliente, entrega, etapas com checklist, entregáveis e observações. Nada de
/// custo, preço, horas, responsável ou dado pessoal de aceite anterior: o modelo nem tem esses campos.
/// </summary>
public sealed record AcceptanceTermPdfModel(
    string ProjectNumber, string ProjectName, string ContractNumber, string CustomerName, string? CustomerDocument, DateOnly? DeliveredOn, DateOnly IssueDate,
    IReadOnlyList<AcceptanceTermStage> Stages, IReadOnlyList<AcceptanceTermItem> Items, string? Notes);

/// <summary>Regras puras do termo (EXE-06 CA 1): textos por extenso e o limite das observações.</summary>
public static class AcceptanceTermPdf
{
    public const int NotesMaxLength = 2000;

    public static string StatusText(ProjectStageStatus status) => status switch
    {
        ProjectStageStatus.Done => "Concluída",
        ProjectStageStatus.InProgress => "Em andamento",
        ProjectStageStatus.AwaitingApproval => "Aguardando aprovação",
        ProjectStageStatus.Ready => "Pronta para começar",
        _ => "Aguardando",
    };

    public static string RoleText(StageRole role) => role switch
    {
        StageRole.Delivery => "Entrega",
        StageRole.Acceptance => "Aceite do cliente",
        _ => "Execução",
    };

    public static string CheckText(StageChecklistResult? result) => result switch
    {
        StageChecklistResult.Done => "Feito",
        StageChecklistResult.NotApplicable => "Não se aplica",
        _ => "Pendente",
    };

    /// <summary>Nome do arquivo: <c>TERMO-{projeto}-{n}.pdf</c>, com n = termos já gerados + 1.</summary>
    public static string FileName(string projectNumber, int sequence) => $"TERMO-{projectNumber}-{sequence}.pdf";
}

/// <summary>Termo de aceite no modelo único (ADR 0045, padrão dos PDFs de contrato e projeto), com as assinaturas em branco.</summary>
public sealed class AcceptanceTermPdfDocument(PdfFrame frame, AcceptanceTermPdfModel model)
    : PdfDocumentFrame(frame, new PdfDocumentHeader("Termo de aceite", model.ProjectNumber, model.IssueDate))
{
    protected override void ComposeContent(IContainer container) => container.Column(col =>
    {
        var m = model;
        col.Spacing(8);
        col.Item().Element(c => Fields(c, 3,
            ("Projeto", $"{m.ProjectNumber} · {m.ProjectName}"),
            ("Contrato", m.ContractNumber),
            ("Entrega", m.DeliveredOn is { } d ? PdfTheme.Date(d) : null),
            ("Cliente", m.CustomerName),
            ("CPF/CNPJ", m.CustomerDocument)));
        col.Item().Text("Pelo presente termo, o cliente declara ter recebido os serviços e entregáveis abaixo, nas condições do contrato.");

        col.Item().Element(c => Section(c, "Etapas"));
        if (m.Stages.Count == 0)
        {
            col.Item().Text("O projeto não tem etapas.").FontColor(PdfTheme.Muted);
        }

        foreach (var stage in m.Stages)
        {
            col.Item().Element(c => Stage(c, stage));
        }

        col.Item().Element(c => Section(c, "Entregáveis"));
        col.Item().Element(Items);
        if (!string.IsNullOrWhiteSpace(m.Notes))
        {
            col.Item().Element(c => Section(c, "Observações"));
            col.Item().Text(m.Notes);
        }

        col.Item().PaddingTop(16).Text("Aceite do cliente").SemiBold();
        col.Item().PaddingTop(12).Row(row =>
        {
            row.RelativeItem().Element(e => Signature(e, "Nome"));
            row.ConstantItem(16);
            row.RelativeItem().Element(e => Signature(e, "Cargo"));
            row.ConstantItem(16);
            row.ConstantItem(110).Element(e => Signature(e, "Data"));
        });
        col.Item().PaddingTop(20).Row(row =>
        {
            row.RelativeItem().Element(e => Signature(e, "Cliente: " + m.CustomerName));
            row.ConstantItem(24);
            row.RelativeItem().Element(e => Signature(e, "Contratada: " + Frame.Company.LegalName));
        });
    });

    private static void Stage(IContainer c, AcceptanceTermStage stage) => c.Column(col =>
    {
        var done = stage.CompletedOn is { } on ? $" em {PdfTheme.Date(on)}" : string.Empty;
        col.Item().Text($"{stage.Code} · {stage.Name} ({stage.Role}) — {stage.Status}{done}").SemiBold();
        foreach (var check in stage.Checklist)
        {
            col.Item().PaddingLeft(12).Row(r =>
            {
                r.RelativeItem().Text(check.Text);
                r.ConstantItem(90).AlignRight().Text(check.Result).FontColor(PdfTheme.Muted);
            });
        }
    });

    private void Items(IContainer c)
    {
        if (model.Items.Count == 0)
        {
            c.Text("O projeto não tem itens.").FontColor(PdfTheme.Muted);
            return;
        }

        c.Table(table =>
        {
            table.ColumnsDefinition(cols =>
            {
                cols.ConstantColumn(24);
                cols.RelativeColumn();
                cols.ConstantColumn(60);
            });
            table.Header(h =>
            {
                HeaderCell(h.Cell()).Text("#").SemiBold();
                HeaderCell(h.Cell()).Text("Descrição").SemiBold();
                HeaderCell(h.Cell()).AlignRight().Text("Qtd.").SemiBold();
            });
            foreach (var i in model.Items)
            {
                BodyCell(table.Cell()).Text(i.Sequence.ToString(PdfTheme.PtBr));
                BodyCell(table.Cell()).Text(i.Description);
                BodyCell(table.Cell()).AlignRight().Text(PdfTheme.Quantity(i.Quantity));
            }
        });
    }
}
