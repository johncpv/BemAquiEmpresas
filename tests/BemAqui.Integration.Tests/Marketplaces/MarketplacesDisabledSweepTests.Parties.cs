using System.Net;
using System.Net.Http.Json;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Marketplaces;

public partial class MarketplacesDisabledSweepTests
{
    /// <summary>
    /// MKT-00j2 CA 1: sem <c>marketplaces</c>, criar e editar terceiro dá a mesma resposta de hoje e a trilha é a do cadastro (com o nome mascarado pela S-7);
    /// nenhum terceiro com origem de canal, nenhum parâmetro de pedidos e nenhuma pendência nascem. PDV e pedido pelo backoffice seguem nas suítes deles.
    /// </summary>
    private async Task PartiesUntouchedAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (_, client) = await _harness.OwnerAsync(tenant);
            var cpf = BuyerDocs.Cpf();
            var created = await client.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = cpf, legalName = "Terceiro Varredura", roles = new[] { "Customer" } });
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var id = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();
            var edited = await client.PutAsJsonAsync("/api/v1/parties/" + id, new
            {
                kind = "PF", document = cpf, legalName = "Terceiro Varredura Editado", tradeName = (string?)null, roles = new[] { "Customer" }, stateRegistration = (string?)null,
                municipalRegistration = (string?)null, taxRegime = "NotInformed",
            });
            edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
            await _harness.WithDbAsync(tenant, async db =>
            {
                var audit = await db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Party" && a.EntityId == id.ToString()).Select(a => a.Changes).ToListAsync();
                audit.Should().NotBeEmpty("a trilha do cadastro continua");
                audit.Should().NotContain(a => a != null && a.Contains("Terceiro Varredura"), "nome é dado pessoal (S-7): mascarado na auditoria");
                (await db.Parties.AsNoTracking().CountAsync(p => p.Origin != null)).Should().Be(0, "nenhum comprador de canal");
                (await db.ChannelOrderSettings.AsNoTracking().CountAsync()).Should().Be(0);
                (await db.ChannelOrderPendings.AsNoTracking().CountAsync()).Should().Be(0);
                return 0;
            });
        }
    }

    /// <summary>
    /// MKT-00o CA 1: sem <c>marketplaces</c>, o terceiro comum sai inteiro em todas as rotas de leitura (a máscara é só do comprador criado pelo módulo de canais).
    /// </summary>
    private async Task CommonPartyUnmaskedAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (_, client) = await _harness.OwnerAsync(tenant);
            var cpf = BuyerDocs.Cpf();
            const string Name = "Terceiro Comum Inteiro";
            var created = await client.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = cpf, legalName = Name, roles = new[] { "Customer" } });
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var id = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("id").GetGuid();

            var detail = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/parties/" + id);
            detail.GetProperty("legalName").GetString().Should().Be(Name);
            detail.GetProperty("buyerDataProtected").GetBoolean().Should().BeFalse();
            BemAqui.SharedKernel.BrazilianDocuments.Normalize(detail.GetProperty("document").GetString()).Should().Be(cpf);

            var list = await client.GetStringAsync("/api/v1/parties?q=" + Uri.EscapeDataString(Name));
            list.Should().Contain(Name).And.NotContain("\"buyerDataProtected\":true");
            var search = await client.GetStringAsync("/api/v1/parties/search?q=" + Uri.EscapeDataString(Name));
            search.Should().Contain(Name);
            var export = await client.GetAsync("/api/v1/parties/export?format=csv&q=" + Uri.EscapeDataString(Name));
            (await export.Content.ReadAsStringAsync()).Should().Contain(Name);
        }
    }
}
