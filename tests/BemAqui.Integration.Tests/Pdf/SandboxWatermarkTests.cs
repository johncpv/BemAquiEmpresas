using System.Text.RegularExpressions;
using BemAqui.Assets.Application;
using BemAqui.Assets.Domain;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Fiscal.Domain;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using FluentAssertions;
using QuestPDF.Infrastructure;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Pdf;

/// <summary>
/// INT-12b CA 8: todo PDF de empresa de teste sai do <see cref="IPdfRenderer"/> com a marca d'água "AMBIENTE DE TESTE" ("SEM VALOR FISCAL —
/// AMBIENTE DE TESTE" no DANFE) em todas as páginas; em empresa real ou sem tenant, sem marca. Um exemplar de cada tipo da lista conferida pelo
/// <c>PdfRenderingRulesTests</c>: os fora do frame (DANFE, etiqueta do patrimônio) e os do <see cref="PdfDocumentFrame"/> (exportação de listas,
/// caixa do PDV, seção de termos). Sem banco: só o renderer.
/// </summary>
public partial class SandboxWatermarkTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly PdfFrame Frame = new(new PdfCompany("Empresa Exemplo", "Empresa Exemplo Ltda", "11.222.333/0001-81", "Rua A, 1", null, null, true), "Fulano de Tal", At);

    private static readonly string Mark = Flat(SandboxPdfMark.Text);
    private static readonly string FiscalMark = Flat(SandboxPdfMark.FiscalText);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Flat(string text) => Spaces().Replace(text, string.Empty);

    private static TenantContextHolder Tenant(bool sandbox)
    {
        var holder = new TenantContextHolder();
        holder.Set(new ResolvedTenant(new TenantInfo(Guid.CreateVersion7(), sandbox ? "teste" : "real", TenantStatus.Active), "Empresa Exemplo Ltda", null, "x.localhost", "x")
        {
            IsSandbox = sandbox,
            Kind = sandbox ? BemAqui.SharedKernel.TenantKind.Sandbox : BemAqui.SharedKernel.TenantKind.Live,
        });
        return holder;
    }

    /// <summary>
    /// O texto de cada página, sem espaços, se a página está deitada e se as letras grandes (as da marca, maiores que qualquer texto dos
    /// documentos) estão no meio da página.
    /// </summary>
    private static async Task<IReadOnlyList<(string Text, bool Landscape, bool MarkCentered)>> PagesAsync(IDocument document, ITenantContext? tenant)
    {
        var pdf = await new QuestPdfRenderer(tenant).RenderAsync(document);
        using var read = PdfDocument.Open(pdf);
        return read.GetPages().Select(p =>
        {
            var big = p.Letters.Where(l => l.PointSize >= 18).ToList();
            var centered = big.Count > 0
                && Math.Abs(big.Average(l => l.BoundingBox.Centroid.X) - (p.Width / 2)) < p.Width * 0.15
                && Math.Abs(big.Average(l => l.BoundingBox.Centroid.Y) - (p.Height / 2)) < p.Height * 0.15;
            return (Flat(p.Text), p.Width > p.Height, centered);
        }).ToList();
    }

    public static TheoryData<string> Documents() => new(Samples.Keys);

    private static readonly IReadOnlyDictionary<string, Func<IDocument>> Samples = new Dictionary<string, Func<IDocument>>(StringComparer.Ordinal)
    {
        ["DanfePreviewDocument"] = Danfe,
        ["AssetLabelPdfDocument"] = () => new AssetLabelPdfDocument(new AssetLabelModel(
            [new AssetLabelItem("PAT-00001", "Furadeira de bancada", "https://x.localhost/b/PAT-00001")], "Empresa Exemplo", new LabelSize(50, 25), AssetLabelLayout.Label, At)),
        ["TabularPdfDocument"] = () => new TabularPdfDocument(Frame, Table(rows: 3, landscape: false)),
        ["TabularPdfDocument (paisagem, várias páginas)"] = () => new TabularPdfDocument(Frame, Table(rows: 120, landscape: true)),
        ["CashSessionPdfDocument"] = () => new CashSessionPdfDocument(Frame, CashSession(), managerCopy: true),
        ["TermsPdf (no frame)"] = () => new TermsSample(Frame),
    };

    [Theory]
    [MemberData(nameof(Documents))]
    public async Task Empresa_de_teste_leva_a_marca_em_todas_as_paginas(string name)
    {
        var document = Samples[name]();
        var expected = document is IFiscalPdfDocument ? FiscalMark : Mark;
        var pages = await PagesAsync(document, Tenant(sandbox: true));

        pages.Should().NotBeEmpty();
        pages.Should().OnlyContain(p => p.Text.Contains(expected, StringComparison.Ordinal), $"{name}: a marca em cada página (INT-12b CA 8)");
        if (name.Contains("paisagem", StringComparison.Ordinal))
        {
            pages.Should().HaveCountGreaterThan(1).And.OnlyContain(p => p.Landscape, "a marca também cobre a página deitada");
        }

        if (name.StartsWith("TabularPdfDocument", StringComparison.Ordinal))
        {
            pages.Should().OnlyContain(p => p.MarkCentered, "a marca fica no meio da página A4, em pé ou deitada");
        }
    }

    [Theory]
    [MemberData(nameof(Documents))]
    public async Task Empresa_real_e_sem_tenant_nao_levam_a_marca(string name)
    {
        foreach (var tenant in new ITenantContext?[] { Tenant(sandbox: false), new TenantContextHolder(), null })
        {
            var pages = await PagesAsync(Samples[name](), tenant);
            pages.Should().NotBeEmpty().And.OnlyContain(p => !p.Text.Contains(Mark, StringComparison.Ordinal), $"{name}: sem marca fora da empresa de teste");
        }
    }

    [Fact]
    public async Task DANFE_leva_a_marca_fiscal_e_os_outros_a_simples()
    {
        (await PagesAsync(Danfe(), Tenant(sandbox: true))).Should().OnlyContain(p => p.Text.Contains(FiscalMark, StringComparison.Ordinal));
        (await PagesAsync(new TabularPdfDocument(Frame, Table(3, false)), Tenant(sandbox: true))).Should().OnlyContain(p => !p.Text.Contains("SEMVALORFISCAL", StringComparison.Ordinal));
    }

    private static DanfePreviewDocument Danfe()
    {
        var invoice = OutgoingInvoice.Create(0m, At);
        invoice.NatureOfOperation = "Venda de produção do estabelecimento";
        invoice.RecipientName = "Cliente Exemplo";
        invoice.ApplyTotals(new InvoiceTotals(1_000m, 0m, 0m, 0m, [new TaxTotal("ICMS", 1_000m, 180m)], 1_000m, 0m), null);
        OutgoingInvoiceItem[] items =
        [
            new() { Sequence = 1, Code = "IT-01", Description = "Item de exemplo", Ncm = "84281000", Cfop = "5101", Quantity = 1m, Unit = "UN", UnitPrice = 1_000m, GrossAmount = 1_000m },
        ];
        return new DanfePreviewDocument(new DanfePreviewModel("Empresa Exemplo Ltda", "11.222.333/0001-81", "35261211222333000181550010000000011000000010", 1, 1, [], invoice, items, null));
    }

    private static ExportTable Table(int rows, bool landscape) => new(
        "Lista de exemplo",
        [new ExportColumn("Nome", ExportColumnType.Text), new ExportColumn("Código", ExportColumnType.Text)],
        [.. Enumerable.Range(1, rows).Select(i => (IReadOnlyList<object?>)[$"Linha {i}", $"C-{i}"])],
        [],
        "Fulano de Tal",
        At)
    {
        Landscape = landscape,
    };

    private static CashSessionDetail CashSession() => new(
        Guid.CreateVersion7(), Guid.CreateVersion7(), "Loja Exemplo", Guid.CreateVersion7(), 1, Guid.CreateVersion7(), "Operador", CashSessionStatus.Closed, "Fechado",
        At, At, "Operador", At, false, null,
        100m, 50m, 50m, 5m, [],
        [new CashSessionLineView(Guid.CreateVersion7(), "Dinheiro", "Cash", 150m, 150m, null, 0m, false)], new CashSessionSalesView(1, 0, 0, 50m, 0m, 0m), [], [],
        null, null, null, 0, null, null, null,
        true, false, false, 1);

    /// <summary>Documento do frame com a seção de termos (o <see cref="TermsPdf"/> não é um documento: entra nos do frame).</summary>
    private sealed class TermsSample(PdfFrame frame) : PdfDocumentFrame(frame, new PdfDocumentHeader("Contrato de exemplo", "CT-2026-0001", new DateOnly(2026, 12, 7)))
    {
        protected override void ComposeContent(IContainer container) => TermsPdf.Compose(container, "Cláusulas",
        [
            new TermsBlock(TermsBlockKind.Title, [new TermsSpan("Objeto")]),
            new TermsBlock(TermsBlockKind.Clause, [new TermsSpan("O fornecimento do item descrito.")], 1),
        ]);
    }
}
