using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00j2 CA 2 a 6, 18 e 19, integração (Testcontainers e conector de teste, nenhum dado real): o comprador com o mínimo de dado. Terceiro existente só é
/// referenciado (nada muda nele, nem papel); o dado do canal fica no pedido; sem terceiro, nasce com o mínimo; sem documento, o provisório com "Completar o
/// cadastro do comprador"; telefone e e-mail nunca gravados; nome e endereço mascarados na auditoria.
/// </summary>
public class ChannelBuyerTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Street = "Rua Canario Teste";
    private const string Phone = "11966665555";
    private const string Email = "comprador.canario@exemplo.invalid";

    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static ChannelBuyerData Buyer(string externalId, string? name, string? document, string city = "São Paulo") =>
        new(externalId, "APELIDO" + externalId[..4], name, document, new ChannelBuyerAddressData("01001000", Street, "100", "Ap 1", "Centro", city, "SP", "3550308"), Phone, Email);

    private async Task<(Guid Account, string Seller, OrderScript Script, string Listing)> LinkedAsync()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        return (account, seller, script, listing);
    }

    [Fact]
    public async Task Terceiro_existente_e_referenciado_sem_mudar_nada_e_o_dado_diferente_do_canal_fica_no_pedido()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var (_, owner) = await _h.OwnerAsync(A);
        var cpf = BuyerDocs.Cpf();
        // Só fornecedor: a S-8 manda não acrescentar nem o papel Cliente; o pedido pago fora aceita o terceiro ativo.
        var created = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = cpf, legalName = "Cadastro Original", roles = new[] { "Supplier" } });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var partyId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var before = await PartyStateAsync(partyId);
        var audits = await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == partyId.ToString()));

        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + id, "Nome Diferente Canal", cpf, "Campinas"));
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        mirror.BuyerPartyId.Should().Be(partyId);
        (await _h.WithDbAsync(A, db => db.SalesOrders.AsNoTracking().Where(o => o.Id == mirror.SalesOrderId).Select(o => o.CustomerId).SingleAsync())).Should().Be(partyId);
        (await PartyStateAsync(partyId)).Should().Be(before, "o terceiro existente não muda: nem campo vazio, nem papel, nem endereço (S-8)");
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == partyId.ToString()))).Should().Be(audits);

        // CA 4: o dado do canal fica no pedido; a tela recebe só a marca, a cidade e a UF.
        (mirror.BuyerName, mirror.BuyerDocument, mirror.BuyerAddressStreet, mirror.BuyerAddressCity, mirror.BuyerDiffersFromRegistry)
            .Should().Be(("Nome Diferente Canal", cpf, Street, "Campinas", true));
        mirror.OpenPendingKinds().Should().NotContain(ChannelOrderPendingKinds.BuyerDataMissing);
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}"));
        detail.GetProperty("buyerDiffersFromRegistry").GetBoolean().Should().BeTrue();
        (detail.GetProperty("buyerCity").GetString(), detail.GetProperty("buyerState").GetString()).Should().Be(("Campinas", "SP"));
        detail.ToString().Should().NotContainAny("Nome Diferente Canal", cpf, Street);
    }

    [Fact]
    public async Task Documento_valido_sem_terceiro_cria_com_o_minimo_sem_telefone_nem_email_e_auditoria_mascarada()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var id = ChannelOrderHarness.Number();
        var cpf = BuyerDocs.Cpf();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + id, "Comprador Canario Novo", cpf));
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        var party = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().Include(p => p.Roles).Include(p => p.Addresses).Include(p => p.Contacts)
            .SingleAsync(p => p.Id == mirror.BuyerPartyId));
        (party.Kind, party.Document, party.LegalName, party.Origin, party.OriginChannel, party.OriginExternalId)
            .Should().Be((BemAqui.Parties.Contracts.PartyKind.PF, cpf, "Comprador Canario Novo", "marketplace", ChannelOrderHarness.Channel, "B" + id));
        party.Roles.Select(r => r.Role).Should().Equal(BemAqui.Parties.Contracts.PartyRoleKind.Customer);
        party.Addresses.Should().ContainSingle().Which.City.Should().Be("São Paulo");
        (party.Email, party.Phone, party.Contacts.Count).Should().Be((null, null, 0), "telefone e e-mail do canal nunca são gravados (D-11)");

        var texts = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == party.Id.ToString() || a.EntityId == mirror.Id.ToString()
            || db.PartyAddresses.Any(x => x.PartyId == party.Id && a.EntityId == x.Id.ToString())).Select(a => a.Changes).ToListAsync());
        texts.Should().NotBeEmpty();
        texts.Should().NotContain(t => t != null && (t.Contains("Comprador Canario Novo") || t.Contains(Street) || t.Contains(cpf) || t.Contains(Phone) || t.Contains(Email)));
        var outbox = await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Select(m => m.Payload).ToListAsync());
        outbox.Should().NotContain(t => t.Contains("Comprador Canario Novo") || t.Contains(Street) || t.Contains(cpf));
        var requests = await _h.RequestsAsync(A, account);
        requests.Should().NotContain(r => (r.Payload + r.LastError).Contains(cpf));
    }

    [Fact]
    public async Task Sem_documento_ou_com_digito_invalido_fica_o_provisorio_com_a_saida_completar_o_cadastro()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + id, "Nome Sem Doc", "12345678900"));
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported, "o pedido entra com o comprador provisório");
        mirror.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.BuyerDataMissing);
        mirror.BuyerDocument.Should().BeNull("documento com dígito inválido é tratado como sem documento");
        var provisional = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().SingleAsync(p => p.Id == mirror.BuyerPartyId));
        (provisional.Document, provisional.LegalName).Should().Be((null, ChannelBuyerLabels.LegalName));

        // "Completar o cadastro do comprador": o dado vai ao cadastro criado pelo módulo e ao pedido; a pendência fecha com quem e quando.
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var cpf = BuyerDocs.Cpf();
        var invalid = await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer", new { name = "Nome Completo", document = "11111111111" });
        invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await invalid.Content.ReadAsStringAsync());
        await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer", new
        {
            name = "Nome Completo", document = cpf, zip = "01001000", street = "Rua Completa", number = "5", city = "São Paulo", state = "SP", ibgeCode = "3550308",
        }));
        var party = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().SingleAsync(p => p.Id == mirror.BuyerPartyId));
        (party.Document, party.LegalName).Should().Be((cpf, "Nome Completo"));
        var after = (await _h.MirrorAsync(A, account, id))!;
        after.BuyerDocument.Should().Be(cpf);
        var pending = after.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing);
        (pending.ResolvedAt is not null, pending.ResolvedBy).Should().Be((true, (Guid?)ownerId));

        // O pedido seguinte do mesmo comprador, com documento, reaproveita o cadastro (nenhum terceiro novo).
        var second = ChannelOrderHarness.Number();
        script.Orders[second] = _h.Order(second, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + id, "Nome Completo", cpf));
        await _h.FetchAsync(A, account, second);
        (await _h.MirrorAsync(A, account, second))!.BuyerPartyId.Should().Be(party.Id);
    }

    [Fact]
    public async Task Provisorio_do_comprador_e_completado_pelo_pedido_seguinte_com_documento()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var first = ChannelOrderHarness.Number();
        var buyerId = "B" + first;
        script.Orders[first] = _h.Order(first, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer(buyerId, null, null));
        await _h.FetchAsync(A, account, first);
        var provisional = (await _h.MirrorAsync(A, account, first))!.BuyerPartyId;

        var second = ChannelOrderHarness.Number();
        var cnpj = BuyerDocs.Cnpj();
        script.Orders[second] = _h.Order(second, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer(buyerId, "Empresa Compradora", cnpj));
        await _h.FetchAsync(A, account, second);

        var mirror = (await _h.MirrorAsync(A, account, second))!;
        mirror.BuyerPartyId.Should().Be(provisional, "completa o comprador provisório daquele comprador");
        var party = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().SingleAsync(p => p.Id == provisional));
        (party.Kind, party.Document, party.LegalName).Should().Be((BemAqui.Parties.Contracts.PartyKind.PJ, cnpj, "Empresa Compradora"));
    }

    [Fact]
    public async Task Completar_o_cadastro_so_alcanca_o_terceiro_criado_pelo_modulo_e_responde_404_para_outra_empresa()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + id, null, null));
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;

        await _h.ReadyAsync(tenancy.TenantB);
        var (_, other) = await _h.OwnerAsync(tenancy.TenantB);
        var body = new { name = "Nome Qualquer", document = BuyerDocs.Cpf() };
        (await other.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer", body)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsJsonAsync($"/api/v1/marketplaces/orders/{Guid.NewGuid()}/buyer", body)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Terceiro que já existia (criado à mão) nunca é alcançado pelo contrato, mesmo pelo id.
        var (_, owner) = await _h.OwnerAsync(A);
        var created = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = BuyerDocs.Cpf(), legalName = "Alheio", roles = new[] { "Customer" } });
        var foreign = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var scope = await _h.ScopeAsync(A);
        var result = await scope.ServiceProvider.GetRequiredService<IChannelBuyers>().CompleteAsync(foreign, new ChannelBuyerFiscal("Outro Nome", BuyerDocs.Cpf(), null, null, null, null, null, null, null, null));
        result.Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.NotFound);
        (await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().Where(p => p.Id == foreign).Select(p => p.LegalName).SingleAsync())).Should().Be("Alheio");
    }

    // ---- Revisão M6: completar exige parties.edit, fecha a pendência em todos os pedidos do mesmo comprador e não sobrescreve quem já tem documento (409).

    [Fact]
    public async Task Completar_o_cadastro_exige_editar_terceiros_fecha_todos_os_pedidos_do_comprador_e_nao_sobrescreve_documento()
    {
        var (account, seller, script, listing) = await LinkedAsync();
        var buyerId = "B" + ChannelOrderHarness.Number();
        var ids = new[] { ChannelOrderHarness.Number(), ChannelOrderHarness.Number() };
        foreach (var id in ids)
        {
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer(buyerId, null, null));
            await _h.FetchAsync(A, account, id);
        }

        var first = (await _h.MirrorAsync(A, account, ids[0]))!;
        var second = (await _h.MirrorAsync(A, account, ids[1]))!;
        second.BuyerPartyId.Should().Be(first.BuyerPartyId, "o mesmo comprador provisório");
        second.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.BuyerDataMissing);

        var cpf = BuyerDocs.Cpf();
        var body = new { name = "Comprador Completo", document = cpf };
        var noParties = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await noParties.PostAsJsonAsync($"/api/v1/marketplaces/orders/{first.Id}/buyer", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().Where(p => p.Id == first.BuyerPartyId).Select(p => p.Document).SingleAsync())).Should().BeNull();

        var (ownerId, owner) = await _h.OwnerAsync(A);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{first.Id}/buyer", body));
        foreach (var id in ids)
        {
            var mirror = (await _h.MirrorAsync(A, account, id))!;
            mirror.BuyerDocument.Should().Be(cpf);
            var pending = mirror.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing);
            (pending.ResolvedAt is not null, pending.ResolvedBy).Should().Be((true, (Guid?)ownerId), "o cadastro é um só: fecha em todos os pedidos dele");
        }

        // Comprador provisório que ganhou documento por outro caminho (tela de terceiros): o contrato responde 409 e não sobrescreve.
        var third = ChannelOrderHarness.Number();
        script.Orders[third] = _h.Order(third, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: Buyer("B" + third, null, null));
        await _h.FetchAsync(A, account, third);
        var mirrorThird = (await _h.MirrorAsync(A, account, third))!;
        var existing = BuyerDocs.Cpf();
        await _h.WithDbAsync(A, db => db.Parties.Where(p => p.Id == mirrorThird.BuyerPartyId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Document, existing)));
        var conflict = await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirrorThird.Id}/buyer", new { name = "Outro Nome", document = BuyerDocs.Cpf() });
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict, await conflict.Content.ReadAsStringAsync());
        (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("buyer_has_document");
        (await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().Where(p => p.Id == mirrorThird.BuyerPartyId).Select(p => p.Document).SingleAsync())).Should().Be(existing);
    }

    private Task<string> PartyStateAsync(Guid id) => _h.WithDbAsync(A, async db =>
    {
        var p = await db.Parties.AsNoTracking().Include(x => x.Roles).Include(x => x.Addresses).Include(x => x.Contacts).SingleAsync(x => x.Id == id);
        return JsonSerializer.Serialize(new
        {
            p.Kind, p.Document, p.LegalName, p.TradeName, p.Email, p.Phone, p.Notes, p.IsActive, p.Origin, p.OriginChannel, p.OriginExternalId,
            Roles = p.Roles.Select(r => r.Role.ToString()).Order().ToList(), Addresses = p.Addresses.Count, Contacts = p.Contacts.Count,
        });
    });
}
