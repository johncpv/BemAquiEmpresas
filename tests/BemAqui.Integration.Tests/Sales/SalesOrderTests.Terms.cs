using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// COM-10b no pedido de venda: sem modelo, o pedido nasce e confirma sem termos (regressão da Konebras); com o padrão, nasce com o texto, a aba só muda
/// no rascunho e o texto congela na confirmação.
/// </summary>
public sealed partial class SalesOrderTests
{
    [Fact]
    public async Task Termos_do_pedido_sem_modelo_nada_muda_e_com_o_padrao_congelam_na_confirmacao()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 20m);
        try
        {
            // Regressão da Konebras: sem modelo, nada é gravado.
            var plain = await DraftAsync(s, product, 1m);
            (await ConfirmAsync(s.Owner, plain)).StatusCode.Should().Be(HttpStatusCode.OK);
            var stored = await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().SingleAsync(o => o.Id == Id(plain)));
            (stored.TermsTemplateId, stored.TermsText, stored.TermsFrozen).Should().Be((null, null, null));

            var created = await s.Owner.PostAsJsonAsync("/api/v1/settings/terms-templates",
                new { documentType = "sales_order", name = "Venda", profile = (string?)null, text = "## Venda\nPedido {pedido} de **{cliente}**.", isDefault = true });
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var order = await DraftAsync(s, product, 1m);
            var number = order.GetProperty("number").GetString()!;
            var view = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}/terms"));
            view.GetProperty("editable").GetBoolean().Should().BeTrue();
            view.GetProperty("text").GetString().Should().Contain("{pedido}");

            // O texto de outro tipo de campo é recusado; ajuste válido grava e sobe a versão do pedido.
            (await s.Owner.PutAsJsonAsync($"{Orders}/{Id(order)}/terms", new { templateId = (Guid?)null, text = "Fornecedor {fornecedor}", version = Version(order) }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var saved = await Ok(await s.Owner.PutAsJsonAsync($"{Orders}/{Id(order)}/terms", new { templateId = (Guid?)null, text = "Entrega do pedido {pedido}.", version = Version(order) }));
            saved.GetProperty("templateId").ValueKind.Should().Be(JsonValueKind.Null);

            order = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}"));
            (await ConfirmAsync(s.Owner, order)).StatusCode.Should().Be(HttpStatusCode.OK);
            var frozen = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}/terms"));
            frozen.GetProperty("frozen").GetBoolean().Should().BeTrue();
            frozen.GetProperty("editable").GetBoolean().Should().BeFalse();
            frozen.GetProperty("blocks")[0].GetProperty("spans")[0].GetProperty("text").GetString().Should().Be($"Entrega do pedido {number}.");
        }
        finally
        {
            await fixture.QueryAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM shared.terms_templates"));
        }
    }
}
