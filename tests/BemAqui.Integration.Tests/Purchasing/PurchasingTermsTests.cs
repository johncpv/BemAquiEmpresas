using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>
/// COM-10b no Compras com PostgreSQL real: sem modelo, o pedido e a cotação saem como antes (regressão da Konebras); com o padrão, nascem com o texto,
/// a aba ajusta e a prévia usa os dados reais; o pedido congela na primeira aprovação e a cotação na primeira resposta; o texto sai nos PDFs. Banco
/// desta classe: os modelos são apagados no fim de cada teste.
/// </summary>
public partial class PurchasingTermsTests(TenancyFixture tenancy) : RfqTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private const string Templates = "/api/v1/settings/terms-templates";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Flat(string text) => Spaces().Replace(text, string.Empty);

    private static async Task<string> PdfTextAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return Flat(string.Join(" ", document.GetPages().Select(p => p.Text)));
    }

    private Task<int> ClearTemplatesAsync() => WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM shared.terms_templates"));

    private static async Task<Guid> TemplateAsync(HttpClient owner, string type, string text, bool isDefault = true)
    {
        var created = await owner.PostAsJsonAsync(Templates, new { documentType = type, name = Unique("Modelo"), profile = (string?)null, text, isDefault });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private static string Texts(JsonElement view) =>
        string.Join("|", view.GetProperty("blocks").EnumerateArray().SelectMany(b => b.GetProperty("spans").EnumerateArray()).Select(s => s.GetProperty("text").GetString()));

    [Fact]
    public async Task Sem_modelo_pedido_e_cotacao_saem_como_antes()
    {
        var (_, owner) = await ActorAsync("owner");
        var (_, approver) = await ActorAsync("owner"); // outro Proprietário: quem pede não aprova o próprio pedido
        var supplier = await SupplierAsync(owner);
        var item = await ItemAsync();
        var order = await CreateAsync(owner, OrderBody(supplier, null, null, (item, 1m, 500m, null)));
        var id = order.GetProperty("id").GetGuid();

        var view = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
        view.GetProperty("text").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("blocks").GetArrayLength().Should().Be(0);
        view.GetProperty("editable").GetBoolean().Should().BeTrue();

        var approved = await DecideAsync(approver, await SubmitAsync(owner, order), true);
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        var saved = await WithDbAsync(db => db.PurchaseOrders.AsNoTracking().SingleAsync(o => o.Id == id));
        (saved.TermsTemplateId, saved.TermsText, saved.TermsFrozen).Should().Be((null, null, null));
        (await PdfTextAsync(await owner.GetAsync($"{Base}/{id}/pdf"))).Should().NotContain("Condiçõesgeraisdecompra");

        var rfq = await CreateTypedRfqAsync(owner, [(item, 2m)], [supplier]);
        rfq = await RespondAsync(owner, rfq, SupplierRow(rfq, supplier), [new Quote(LineOf(rfq, item), 10m)]);
        var savedRfq = await WithDbAsync(db => db.Rfqs.AsNoTracking().SingleAsync(r => r.Id == Id(rfq)));
        (savedRfq.TermsText, savedRfq.TermsFrozen).Should().Be((null, null));
        (await PdfTextAsync(await owner.GetAsync($"{Rfqs}/{Id(rfq)}/suppliers/{SupplierRow(rfq, supplier)}/pdf"))).Should().NotContain("Condiçõesdacotação");
    }

    [Fact]
    public async Task Pedido_nasce_com_o_padrao_ajusta_e_congela_na_primeira_aprovacao()
    {
        var (_, owner) = await ActorAsync("owner");
        var (_, approver) = await ActorAsync("owner"); // outro Proprietário: quem pede não aprova o próprio pedido
        try
        {
            var templateId = await TemplateAsync(owner, "purchase_order", "## Fornecimento\nPedido {pedido} para **{fornecedor}**.");
            var quoteTemplate = await TemplateAsync(owner, "quote", "Texto do orçamento");
            var supplier = await SupplierAsync(owner);
            var order = await CreateAsync(owner, OrderBody(supplier, null, null, (await ItemAsync(), 1m, 500m, null)));
            var id = order.GetProperty("id").GetGuid();
            var number = order.GetProperty("number").GetString()!;

            var view = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
            view.GetProperty("templateId").GetGuid().Should().Be(templateId);
            view.GetProperty("frozen").GetBoolean().Should().BeFalse();
            Texts(view).Should().Contain(number);

            // Segurança: HTML, campo de outro tipo e modelo de outro tipo são recusados; nada é gravado.
            (await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { templateId, text = "<b>x</b>", version = Version(view) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { templateId, text = "Olá {cliente}", version = Version(view) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { templateId = quoteTemplate, text = (string?)null, version = Version(view) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.GetAsync($"{Base}/{Guid.CreateVersion7()}/terms")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // Valor de campo com marcação entra literal (o fornecedor se chama como o cadastro; aqui só confere a prévia com dado real).
            var preview = await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/terms/preview", new { text = "Pedido {pedido}, valor {valor}." }));
            Texts(preview).Should().Contain(number).And.Contain("R$");

            var updated = await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { templateId, text = "## Entrega\nEntregar o pedido {pedido} até {entrega_prevista}.", version = Version(view) });
            updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

            // Em aprovação, a aba é só leitura (409); aprovado, o texto congela com os dados daquele momento.
            var submitted = await SubmitAsync(owner, await GetAsync(owner, id));
            var locked = await owner.PutAsJsonAsync($"{Base}/{id}/terms", new { templateId, text = "Outro texto", version = Version(submitted) });
            locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await JsonAsync(locked)).GetProperty("code").GetString().Should().Be("terms_not_editable");
            (await DecideAsync(approver, submitted, true)).StatusCode.Should().Be(HttpStatusCode.OK);

            var frozen = await JsonAsync(await owner.GetAsync($"{Base}/{id}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            frozen.GetProperty("editable").GetBoolean().Should().BeFalse();
            Texts(frozen).Should().Contain("Entregar o pedido " + number);
            (await PdfTextAsync(await owner.GetAsync($"{Base}/{id}/pdf"))).Should().Contain("Condiçõesgeraisdecompra").And.Contain(Flat("Entregar o pedido " + number));
        }
        finally
        {
            await ClearTemplatesAsync();
        }
    }

    [Fact]
    public async Task Cotacao_congela_na_primeira_resposta_e_sai_no_pedido_de_cotacao()
    {
        var (_, owner) = await ActorAsync("owner");
        try
        {
            await TemplateAsync(owner, "rfq", "## Proposta\nResponder a cotação {cotacao} com preço e prazo.");
            var supplier = await SupplierAsync(owner);
            var item = await ItemAsync();
            var rfq = await CreateTypedRfqAsync(owner, [(item, 3m)], [supplier]);
            var number = rfq.GetProperty("number").GetString()!;
            var view = await JsonAsync(await owner.GetAsync($"{Rfqs}/{Id(rfq)}/terms"));
            view.GetProperty("editable").GetBoolean().Should().BeTrue();
            Texts(view).Should().Contain(number);

            rfq = await RespondAsync(owner, rfq, SupplierRow(rfq, supplier), [new Quote(LineOf(rfq, item), 10m)]);
            var frozen = await JsonAsync(await owner.GetAsync($"{Rfqs}/{Id(rfq)}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            (await owner.PutAsJsonAsync($"{Rfqs}/{Id(rfq)}/terms", new { templateId = (Guid?)null, text = "Outro", version = Version(rfq) })).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await PdfTextAsync(await owner.GetAsync($"{Rfqs}/{Id(rfq)}/suppliers/{SupplierRow(rfq, supplier)}/pdf"))).Should().Contain("Condiçõesdacotação");
        }
        finally
        {
            await ClearTemplatesAsync();
        }
    }

    /// <summary>
    /// Revisão de segurança M2: o fornecedor recebe o pedido de cotação com a cotação aberta, então o primeiro PDF congela as condições, e a aba
    /// passa a 409; o segundo PDF sai com o mesmo texto. B2: a cotação cancelada sem PDF guarda o texto do cancelamento.
    /// </summary>
    [Fact]
    public async Task Cotacao_congela_no_primeiro_pedido_de_cotacao_e_no_cancelamento()
    {
        var (_, owner) = await ActorAsync("owner");
        try
        {
            await TemplateAsync(owner, "rfq", "## Proposta\nResponder a cotação {cotacao} com preço e prazo.");
            var supplier = await SupplierAsync(owner);
            var item = await ItemAsync();
            var rfq = await CreateTypedRfqAsync(owner, [(item, 3m)], [supplier]);
            var number = rfq.GetProperty("number").GetString()!;
            var pdf = $"{Rfqs}/{Id(rfq)}/suppliers/{SupplierRow(rfq, supplier)}/pdf";

            (await PdfTextAsync(await owner.GetAsync(pdf))).Should().Contain("Condiçõesdacotação").And.Contain(Flat("Responder a cotação " + number));
            var frozen = await JsonAsync(await owner.GetAsync($"{Rfqs}/{Id(rfq)}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            frozen.GetProperty("editable").GetBoolean().Should().BeFalse();
            var locked = await owner.PutAsJsonAsync($"{Rfqs}/{Id(rfq)}/terms", new { templateId = (Guid?)null, text = "Outro", version = Version(frozen) });
            locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await JsonAsync(locked)).GetProperty("code").GetString().Should().Be("terms_not_editable");
            (await PdfTextAsync(await owner.GetAsync(pdf))).Should().Contain(Flat("Responder a cotação " + number));

            // Depois do PDF, a cotação segue (a versão mudou; a tela recarrega).
            rfq = await GetRfqAsync(owner, rfq);
            await RespondAsync(owner, rfq, SupplierRow(rfq, supplier), [new Quote(LineOf(rfq, item), 10m)]);

            var other = await CreateTypedRfqAsync(owner, [(item, 1m)], [supplier]);
            var cancelled = await owner.PostAsJsonAsync($"{Rfqs}/{Id(other)}/cancel", new { reason = "Compra adiada", version = Version(other) });
            cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
            var otherId = Id(other);
            (await WithDbAsync(db => db.Rfqs.AsNoTracking().SingleAsync(r => r.Id == otherId))).TermsFrozen.Should().NotBeNull();
        }
        finally
        {
            await ClearTemplatesAsync();
        }
    }
}
