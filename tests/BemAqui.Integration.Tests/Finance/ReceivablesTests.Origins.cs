using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// MKT-00l0 CA 8, 9 e 11: com a tabela de características, o filtro "Origem" da lista e a visão padrão respondem como antes (ids comparados), as recusas de
/// cancelamento e de edição à mão têm os códigos de antes, por origem, e a coluna <c>origin</c> tem 32 caracteres nas duas tabelas.
/// </summary>
public partial class ReceivablesTests
{
    /// <summary>Um título de cada origem, com a mesma marca na descrição; devolve o id por origem.</summary>
    private async Task<(string Marker, Dictionary<DocumentOrigin, Guid> Ids)> OneOfEachOriginAsync(Guid party, Guid account)
    {
        var marker = "ORIG-" + Guid.NewGuid().ToString("N")[..10];
        var ids = await QueryAsync(async db =>
        {
            var rows = Enum.GetValues<DocumentOrigin>().Select(o => new Receivable
            {
                Number = "OR-" + Guid.NewGuid().ToString("N")[..12], PartyId = party, Description = marker + " " + o, AccountId = account, Amount = 10m,
                IssueDate = Today, DueDate = Today.AddDays(5), Status = BemAqui.Finance.Contracts.ReceivableStatus.Open, Origin = o, OriginId = Guid.CreateVersion7(),
                CreatedAt = DateTimeOffset.UtcNow,
            }).ToList();
            db.Receivables.AddRange(rows);
            await db.SaveChangesAsync();
            return rows.ToDictionary(r => r.Origin, r => r.Id);
        });
        return (marker, ids);
    }

    private static async Task<HashSet<Guid>> ListIdsAsync(HttpClient client, string marker, string? origin)
    {
        var url = $"/api/v1/finance/receivables?q={marker}&pageSize=100" + (origin is null ? string.Empty : "&origin=" + origin);
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await JsonAsync(response)).GetProperty("page").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToHashSet();
    }

    [Fact]
    public async Task Filtro_origem_e_visao_padrao_respondem_como_antes()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (marker, ids) = await OneOfEachOriginAsync(await CustomerAsync(owner), await RevenueAsync());

        // O código de antes (ReceivableService.Filter): "vendas" = Sale, CardSettlement, SalesOrder; "cartoes" = CardSettlement; sem filtro, tudo menos CardSettlement.
        // MKT-00l CA 15: o título contra o canal entra em "vendas" e fica fora da visão padrão.
        (await ListIdsAsync(owner, marker, "vendas")).Should().BeEquivalentTo([ids[DocumentOrigin.Sale], ids[DocumentOrigin.CardSettlement], ids[DocumentOrigin.SalesOrder], ids[DocumentOrigin.MarketplaceOrder]]);
        (await ListIdsAsync(owner, marker, "cartoes")).Should().BeEquivalentTo([ids[DocumentOrigin.CardSettlement]]);
        (await ListIdsAsync(owner, marker, null)).Should().BeEquivalentTo(ids.Where(i => i.Key is not (DocumentOrigin.CardSettlement or DocumentOrigin.MarketplaceOrder)).Select(i => i.Value));
    }

    private async Task<uint> VersionOfAsync(Guid id) => await QueryAsync(db => db.Receivables.Where(r => r.Id == id).Select(r => r.Version).SingleAsync());

    private static async Task<string?> CodeOrNullAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : body;
    }

    [Fact]
    public async Task Recusas_de_cancelar_a_mao_tem_os_codigos_de_antes_por_origem()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, ids) = await OneOfEachOriginAsync(await CustomerAsync(owner), await RevenueAsync());

        // O código de antes (ReceivableService.CancelAsync): venda e cartão → receivable_from_sales; pedido → receivable_from_sales_order; contrato ativo → receivable_contract.
        var expected = Enum.GetValues<DocumentOrigin>().ToDictionary(o => o, o => o switch
        {
            DocumentOrigin.Sale or DocumentOrigin.CardSettlement => "receivable_from_sales",
            DocumentOrigin.SalesOrder => "receivable_from_sales_order",
            DocumentOrigin.Contract => "receivable_contract",
            DocumentOrigin.MarketplaceOrder => "receivable_from_channel", // MKT-00l CA 18
            _ => null,
        });
        var actual = new Dictionary<DocumentOrigin, string?>();
        foreach (var (origin, id) in ids)
        {
            var response = await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{id}/cancel", new { reason = "Teste da origem", version = await VersionOfAsync(id) });
            actual[origin] = await CodeOrNullAsync(response);
        }

        actual.Should().BeEquivalentTo(expected);

        // Contrato: com o contrato cancelado, cancela (a regra condicionada ao documento de origem continua a de antes).
        var contract = ids[DocumentOrigin.Contract];
        CancelledContracts[await QueryAsync(db => db.Receivables.Where(r => r.Id == contract).Select(r => r.OriginId!.Value).SingleAsync())] = true;
        var cancelled = await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{contract}/cancel", new { reason = "Contrato cancelado", version = await VersionOfAsync(contract) });
        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Recusas_de_editar_a_mao_tem_os_codigos_de_antes_por_origem()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var account = await RevenueAsync();
        var (marker, ids) = await OneOfEachOriginAsync(await CustomerAsync(owner), account);

        // O código de antes (ReceivableService.UpdateAsync e ChangeDueDateAsync): aplicativo → receivable_from_partner_app (valor e vencimento); contrato → receivable_contract (valor).
        var amountExpected = Enum.GetValues<DocumentOrigin>().ToDictionary(o => o, o => o switch
        {
            DocumentOrigin.PartnerApp => "receivable_from_partner_app",
            DocumentOrigin.Contract => "receivable_contract",
            DocumentOrigin.MarketplaceOrder => "receivable_from_channel", // MKT-00l CA 18
            _ => null,
        });
        var amountActual = new Dictionary<DocumentOrigin, string?>();
        var dueActual = new Dictionary<DocumentOrigin, string?>();
        foreach (var (origin, id) in ids)
        {
            var update = await owner.PutAsJsonAsync($"/api/v1/finance/receivables/{id}",
                new { description = marker + " " + origin, accountId = account, costCenterId = (Guid?)null, projectId = (Guid?)null, amount = 11m, version = await VersionOfAsync(id) });
            amountActual[origin] = await CodeOrNullAsync(update);
            var due = await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{id}/due-date", new { dueDate = Iso(Today.AddDays(9)), reason = "Cliente pediu", version = await VersionOfAsync(id) });
            dueActual[origin] = await CodeOrNullAsync(due);
        }

        amountActual.Should().BeEquivalentTo(amountExpected);
        dueActual.Should().BeEquivalentTo(Enum.GetValues<DocumentOrigin>().ToDictionary(o => o, o => o switch
        {
            DocumentOrigin.PartnerApp => "receivable_from_partner_app",
            DocumentOrigin.MarketplaceOrder => "receivable_from_channel",
            _ => null,
        }));
    }

    [Fact]
    public async Task Coluna_origin_tem_32_caracteres_nas_duas_tabelas()
    {
        var lengths = await QueryAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT character_maximum_length AS \"Value\" FROM information_schema.columns WHERE table_schema = 'finance' AND table_name IN ('receivables', 'payables') AND column_name = 'origin'")
            .ToListAsync());
        lengths.Should().Equal([ReceivableOriginTraits.OriginColumnLength, ReceivableOriginTraits.OriginColumnLength]);
    }
}
