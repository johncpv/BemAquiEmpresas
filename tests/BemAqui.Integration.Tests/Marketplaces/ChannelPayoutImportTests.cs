using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Payouts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00m1, integração (Testcontainers, conector de teste e relatórios montados, nenhum canal real): importar pela fila e por arquivo enviado por pessoa, recusas do
/// arquivo (nada gravado), selo "arquivo enviado por", reimportar sem duplicar, casar pedido a pedido com a tolerância, tarifas finais ("realizado"), estorno vira
/// pendência, nada é baixado nem lançado, a visão por semana, os parâmetros com as duas permissões, a eliminação do anexo e o IDOR.
/// </summary>
public class ChannelPayoutImportTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private DateOnly Today => BusinessTime.Today(_h.Clock);

    private DateOnly Day => Today.AddDays(-1);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Conta pronta ("Onde o dinheiro cai" = o caixa do tenant) com um pedido pago de 300, tarifas de 60 e título de 240.</summary>
    private async Task<(Guid Account, string Seller, OrderScript Script, string OrderId, Guid MirrorId, Guid Bank)> ReadyOrderAsync(Tenant tenant, decimal tolerance = 0m)
    {
        var (account, seller, script) = await _h.AccountAsync(tenant);
        var (product, _) = await _h.ProductAsync(tenant, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)]);
        script.Fees[id] = new ChannelFeesData("BRL", 300m,
        [
            new ChannelFeeData(ChannelFeeKinds.Commission, 40m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
            new ChannelFeeData(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, "envio-1"),
        ], Today.AddDays(5));
        await _h.FetchAsync(tenant, account, id);
        var mirror = (await _h.MirrorAsync(tenant, account, id))!;
        mirror.ReceivableId.Should().NotBeNull();
        var bank = await _h.WithDbAsync(tenant, async db =>
        {
            var bankId = await db.BankAccounts.Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => b.Id).FirstAsync();
            var entity = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            entity.SetPayoutSettings(bankId, tolerance, 50m).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return bankId;
        });
        return (account, seller, script, id, mirror.Id, bank);
    }

    private PayoutLineRaw Release(string order, decimal net = 240m, string? reference = null) =>
        new(reference ?? "R" + order, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, order, net + 60m, 60m, net, Day);

    private async Task ImportByApiAsync(Tenant tenant, Guid account)
    {
        await _h.EnqueueAsync(tenant, account, PayoutSyncKinds.Import, PayoutSyncKinds.Key(Day));
        await _h.RunAsync(tenant, account);
    }

    private Task<List<PayoutImport>> ImportsAsync(Tenant tenant, Guid account) =>
        _h.WithDbAsync(tenant, db => db.PayoutImports.AsNoTracking().Where(i => i.AccountId == account).ToListAsync());

    private Task<List<PayoutRelease>> ReleasesAsync(Tenant tenant, Guid account) =>
        _h.WithDbAsync(tenant, db => db.PayoutReleases.AsNoTracking().Where(r => r.AccountId == account).OrderBy(r => r.ExternalRef).ToListAsync());

    private string File(string seller, params string[] lines) =>
        string.Join('\n', new[] { $"#repasses;{seller};BRL;{Day.ToString("yyyy-MM-dd", Inv)};{Day.ToString("yyyy-MM-dd", Inv)}" }.Concat(lines));

    private string FileLine(string order, decimal net = 240m, string? reference = null) =>
        string.Join(';', reference ?? "R" + order, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, order, (net + 60m).ToString(Inv), "60", net.ToString(Inv),
            Day.ToString("yyyy-MM-dd", Inv));

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid account, string content, string name = "repasses.csv") =>
        client.PostAsync($"/api/v1/marketplaces/accounts/{account}/payouts/file",
            new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } });

    // ---- CA 4, 9, 11 e 12: pela fila, casa pedido a pedido, grava as tarifas finais ("realizado"), sai o evento e nada é baixado.

    [Fact]
    public async Task Importacao_pela_fila_casa_o_pedido_grava_tarifas_finais_e_nao_baixa_o_titulo()
    {
        var (account, seller, script, id, mirrorId, _) = await ReadyOrderAsync(A);
        var receivableBefore = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.Id == db.ChannelOrders
            .Where(o => o.Id == mirrorId).Select(o => o.ReceivableId).Single()));
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day,
            [Release(id), new PayoutLineRaw("W" + id, PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, 240m, Day)]);

        await ImportByApiAsync(A, account);

        var import = (await ImportsAsync(A, account)).Should().ContainSingle().Subject;
        import.Number.Should().MatchRegex(@"^REP-\d{4}-\d{4}$");
        (import.Source, import.UploadedBy, import.Lines, import.TotalIn, import.TotalOut, import.TotalNet).Should().Be((PayoutSource.Api, (Guid?)null, 2, 240m, 240m, 0m));
        var releases = await ReleasesAsync(A, account);
        releases.Single(r => r.Kind == PayoutReleaseKinds.OrderRelease).Match.Should().Be(PayoutMatch.Matched);
        releases.Single(r => r.Kind == PayoutReleaseKinds.Withdrawal).Match.Should().Be(PayoutMatch.NoOrder);

        // CA 11: tarifa final gravada, o pedido vira "realizado" e o evento sai só com ids e valor.
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.FeesFinal.Should().Be(60m);
        mirror.Fees.Should().Contain(f => f.Stage == ChannelFeeStage.Final && f.Kind == ChannelFeeKinds.Commission && f.Amount == 60m);
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelPayoutImported")).Select(m => m.Payload).ToListAsync()))
            .Count(p => p.Contains(import.Id.ToString(), StringComparison.Ordinal)).Should().Be(1);

        // CA 12: o título não muda (nada baixado), nenhum lançamento.
        var receivableAfter = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivableBefore.Id));
        (receivableAfter.Status, receivableAfter.Amount, receivableAfter.Version).Should().Be((receivableBefore.Status, receivableBefore.Amount, receivableBefore.Version));

        // CA 13 e 14: a semana e o detalhe pela API.
        var (_, owner) = await _h.OwnerAsync(A);
        var weeks = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts/weeks?accountId={account}"));
        var week = weeks.EnumerateArray().Should().ContainSingle().Subject;
        week.GetProperty("weekStart").GetString().Should().Be(PayoutMatcher.WeekStart(Day).ToString("yyyy-MM-dd", Inv));
        (week.GetProperty("expected").GetDecimal(), week.GetProperty("released").GetDecimal(), week.GetProperty("difference").GetDecimal(), week.GetProperty("noDifference").GetInt32())
            .Should().Be((240m, 240m, 0m, 1));
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts/{import.Id}"));
        (detail.GetProperty("situation").GetString(), detail.GetProperty("source").GetString(), detail.GetProperty("requiresStatement").GetBoolean())
            .Should().Be(("NoDifference", "Api", false));
        detail.GetProperty("orders").EnumerateArray().Should().ContainSingle().Which.GetProperty("match").GetString().Should().Be("Matched");
        detail.GetProperty("expenses").EnumerateArray().Should().ContainSingle().Which.GetProperty("amount").GetDecimal().Should().Be(60m);
        detail.GetProperty("statementSearched").GetBoolean().Should().BeTrue();
        detail.GetProperty("statementLine").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "nenhuma linha do extrato de 240 no caixa");

        // CA 8: o mesmo relatório de novo não duplica nem muda nada.
        await ImportByApiAsync(A, account);
        (await ImportsAsync(A, account)).Should().ContainSingle().Which.Id.Should().Be(import.Id);
        (await ReleasesAsync(A, account)).Should().HaveCount(2);
    }

    // ---- CA 9: diferença acima da tolerância, dentro da tolerância (continua visível) e movimentação sem pedido.

    [Fact]
    public async Task Diferenca_respeita_a_tolerancia_da_conta_e_continua_visivel()
    {
        var zero = await ReadyOrderAsync(A);
        var tolerant = await ReadyOrderAsync(A, tolerance: 1m);
        zero.Script.Payouts[Day] = new PayoutReportRaw(zero.Seller, "BRL", Day, Day, [Release(zero.OrderId, 239.50m)]);
        tolerant.Script.Payouts[Day] = new PayoutReportRaw(tolerant.Seller, "BRL", Day, Day,
            [Release(tolerant.OrderId, 239.50m), Release("9" + ChannelOrderHarness.Number()[1..], 10m)]);

        await ImportByApiAsync(A, zero.Account);
        await ImportByApiAsync(A, tolerant.Account);

        var differs = (await ReleasesAsync(A, zero.Account)).Should().ContainSingle().Subject;
        (differs.Match, differs.ExpectedNet, differs.Difference).Should().Be((PayoutMatch.AmountDiffers, (decimal?)240m, (decimal?)-0.50m));
        var within = (await ReleasesAsync(A, tolerant.Account)).Single(r => r.ChannelOrderExternalId == tolerant.OrderId);
        (within.Match, within.Difference).Should().Be((PayoutMatch.WithinTolerance, (decimal?)-0.50m));
        (await ReleasesAsync(A, tolerant.Account)).Should().ContainSingle(r => r.Match == PayoutMatch.NoOrder);

        var (_, owner) = await _h.OwnerAsync(A);
        var importId = (await ImportsAsync(A, tolerant.Account)).Single().Id;
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts/{importId}"));
        detail.GetProperty("situation").GetString().Should().Be("WithDifference", "a movimentação sem pedido é diferença");
        detail.GetProperty("orders").EnumerateArray().Single().GetProperty("differenceText").GetString().Should().Contain("dentro da tolerância");
        detail.GetProperty("withoutOrder").GetArrayLength().Should().Be(1);
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts?accountId={zero.Account}&situation=WithDifference"));
        list.GetProperty("total").GetInt32().Should().Be(1);
    }

    // ---- CA 4, 5, 7 e 8: arquivo enviado por pessoa, o selo, o mesmo arquivo de novo e a API que não tira o selo; as recusas não gravam nada.

    [Fact]
    public async Task Arquivo_enviado_por_pessoa_leva_o_selo_e_nao_duplica()
    {
        var (account, seller, script, id, _, _) = await ReadyOrderAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var content = File(seller, FileLine(id));

        var created = await ChannelOrderHarness.JsonAsync(await UploadAsync(owner, account, content));
        created.GetProperty("outcome").GetString().Should().Be(PayoutImportOutcomes.Created);
        var import = (await ImportsAsync(A, account)).Should().ContainSingle().Subject;
        (import.Source, import.UploadedBy is not null, import.FileAttachmentId is not null, import.RequiresStatement, import.AttachmentPurgeAfter is not null)
            .Should().Be((PayoutSource.File, true, true, true, true));

        // O mesmo arquivo: "Este repasse já foi importado", com o id do existente.
        var again = await UploadAsync(owner, account, content);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain(ChannelPayoutImporter.AlreadyImportedCode).And.Contain(import.Id.ToString());

        // A leitura pela API do mesmo período com o mesmo conteúdo não tira o selo.
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day, [Release(id)]);
        await ImportByApiAsync(A, account);
        (await ImportsAsync(A, account)).Should().ContainSingle().Which.Source.Should().Be(PayoutSource.File);

        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts?accountId={account}"));
        var row = list.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        (row.GetProperty("source").GetString(), row.GetProperty("uploadedByName").GetString()).Should().Match<(string?, string?)>(r => r.Item1 == "File" && !string.IsNullOrEmpty(r.Item2));

        // Auditoria da importação.
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == import.Id.ToString()))).Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("outro_vendedor")]
    [InlineData("layout_desconhecido")]
    [InlineData("numero_invalido")]
    [InlineData("tipo_html")]
    [InlineData("vazio")]
    public async Task Arquivo_recusado_nao_grava_nada(string caso)
    {
        var (account, seller, _, id, _, _) = await ReadyOrderAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var content = caso switch
        {
            "outro_vendedor" => File("S-OUTRO", FileLine(id)),
            "layout_desconhecido" => "data;valor\n2026-12-01;10",
            "numero_invalido" => File(seller, FileLine(id).Replace(";240;", ";abc;", StringComparison.Ordinal)),
            "tipo_html" => "<html><body>repasses</body></html>",
            _ => string.Empty,
        };

        var response = await UploadAsync(owner, account, content);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(id, "a mensagem não repete o conteúdo");
        (await ImportsAsync(A, account)).Should().BeEmpty();
        (await ReleasesAsync(A, account)).Should().BeEmpty();
    }

    // ---- CA 3: sem "Onde o dinheiro cai", só a Previsão; nada é importado.

    [Fact]
    public async Task Conta_sem_onde_o_dinheiro_cai_nao_importa()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);

        var overview = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/payouts/overview"));
        var state = overview.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("accountId").GetGuid() == account);
        (state.GetProperty("ready").GetBoolean(), state.GetProperty("notReadyMessage").GetString()).Should().Be((false, ChannelPayoutImporter.NotReadyMessage));

        var upload = await UploadAsync(owner, account, File(seller));
        upload.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await owner.PostAsync($"/api/v1/marketplaces/accounts/{account}/payouts/import", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day, [Release("1" + ChannelOrderHarness.Number()[1..])]);
        await ImportByApiAsync(A, account);
        script.PayoutCalls.Should().Be(0, "conta sem conferência pronta não chama o canal");
        (await ImportsAsync(A, account)).Should().BeEmpty();
    }

    // ---- CA 16: estorno aponta o pedido e abre "Estorno no repasse"; a venda e o título não mudam.

    [Fact]
    public async Task Estorno_no_repasse_abre_pendencia_e_nao_mexe_no_titulo()
    {
        var (account, seller, script, id, _, _) = await ReadyOrderAsync(A);
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day,
            [Release(id), new PayoutLineRaw("E" + id, PayoutReleaseKinds.Refund, null, id, 0m, 0m, 100m, Day)]);

        await ImportByApiAsync(A, account);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.PayoutRefund && p.ResolvedAt == null && p.Amount == 100m);
        var releases = await ReleasesAsync(A, account);
        releases.Should().OnlyContain(r => r.Match == PayoutMatch.AmountDiffers && r.Difference == -100m, "o estorno conta contra o pedido");
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == mirror.ReceivableId))).Status.Should().Be(ReceivableStatus.Open);
    }

    // ---- CA 10: os parâmetros exigem marketplaces.edit e finance.edit; teto da plataforma; conta financeira do tenant.

    [Fact]
    public async Task Parametros_do_repasse_exigem_as_duas_permissoes_e_respeitam_o_teto()
    {
        var (account, _, _, _, _, bank) = await ReadyOrderAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var settings = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings"));
        var version = settings.GetProperty("version").GetUInt32();
        settings.GetProperty("receivingAccountId").GetGuid().Should().Be(bank);

        var onlyChannels = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await onlyChannels.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings", new { receivingAccountId = bank, tolerancePerOrder = 1m, version }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings", new { receivingAccountId = bank, tolerancePerOrder = 51m, version }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings", new { receivingAccountId = Guid.NewGuid(), tolerancePerOrder = 1m, version }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var saved = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings",
            new { receivingAccountId = bank, tolerancePerOrder = 1.5m, version }));
        saved.GetProperty("tolerancePerOrder").GetDecimal().Should().Be(1.5m);
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == account.ToString()).Select(a => a.Changes).ToListAsync()))
            .Should().Contain(c => c.Contains("tolerancePerOrder", StringComparison.OrdinalIgnoreCase), "a tolerância é auditada com antes e depois");
    }

    // ---- CA 17: o anexo sai no prazo contado da importação (confirmado ou não); as liberações ficam.

    [Fact]
    public async Task Anexo_do_relatorio_e_eliminado_no_prazo_e_as_liberacoes_ficam()
    {
        var (account, seller, _, id, _, _) = await ReadyOrderAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        (await UploadAsync(owner, account, File(seller, FileLine(id)))).StatusCode.Should().Be(HttpStatusCode.OK);
        var import = (await ImportsAsync(A, account)).Single();
        await _h.WithDbAsync(A, db => db.PayoutImports.Where(i => i.Id == import.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.AttachmentPurgeAfter, Today)));

        await using (var scope = await _h.ScopeAsync(A))
        {
            (await scope.ServiceProvider.GetRequiredService<PayoutAttachmentPurger>().RunAsync()).Should().BeGreaterThan(0);
        }

        var after = (await ImportsAsync(A, account)).Single();
        after.AttachmentPurgedAt.Should().NotBeNull();
        (await _h.WithDbAsync(A, db => db.Attachments.AsNoTracking().SingleAsync(a => a.Id == import.FileAttachmentId))).ContentRemovedAt.Should().NotBeNull();
        (await ReleasesAsync(A, account)).Should().ContainSingle();
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/payouts/{import.Id}"));
        detail.GetProperty("fileAttachmentId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    // ---- Revisão: relatório corrigido depois da eliminação volta a ter prazo; o anexo trocado sai depois do commit; quem enviou fica registrado.

    [Fact]
    public async Task Relatorio_corrigido_apos_a_eliminacao_tambem_e_eliminado_e_guarda_quem_enviou()
    {
        var (account, seller, _, id, _, _) = await ReadyOrderAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        (await UploadAsync(owner, account, File(seller, FileLine(id)))).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = (await ImportsAsync(A, account)).Single();
        await ForcePurgeAsync(first.Id);
        (await ImportsAsync(A, account)).Single().AttachmentPurgedAt.Should().NotBeNull();

        var other = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit,marketplaces.approve");
        (await UploadAsync(other, account, File(seller, FileLine(id, net: 239m)))).StatusCode.Should().Be(HttpStatusCode.OK);
        var corrected = (await ImportsAsync(A, account)).Single();
        corrected.FileAttachmentId.Should().NotBe(first.FileAttachmentId!.Value);
        corrected.AttachmentPurgedAt.Should().BeNull("o arquivo novo volta a contar o prazo");
        corrected.Uploaders.Should().HaveCount(2).And.Contain(first.UploadedBy!.Value);
        corrected.UploadedBy.Should().Be(first.UploadedBy);
        corrected.StaleAttachmentIds.Should().BeEmpty();

        await ForcePurgeAsync(corrected.Id);
        (await ImportsAsync(A, account)).Single().AttachmentPurgedAt.Should().NotBeNull();
        (await _h.WithDbAsync(A, db => db.Attachments.AsNoTracking().SingleAsync(a => a.Id == corrected.FileAttachmentId))).ContentRemovedAt.Should().NotBeNull();
    }

    private async Task ForcePurgeAsync(Guid importId)
    {
        await _h.WithDbAsync(A, db => db.PayoutImports.Where(i => i.Id == importId).ExecuteUpdateAsync(u => u.SetProperty(i => i.AttachmentPurgeAfter, Today)));
        await using var scope = await _h.ScopeAsync(A);
        (await scope.ServiceProvider.GetRequiredService<PayoutAttachmentPurger>().RunAsync()).Should().BeGreaterThan(0);
    }

    // ---- CA 18: ids de outro tenant respondem 404; quem só vê não envia arquivo.

    [Fact]
    public async Task Ids_de_outra_empresa_respondem_404_e_ver_nao_envia()
    {
        await _h.ReadyAsync(B);
        var (account, seller, script, id, _, _) = await ReadyOrderAsync(A);
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day, [Release(id)]);
        await ImportByApiAsync(A, account);
        var importId = (await ImportsAsync(A, account)).Single().Id;
        var (_, ownerB) = await _h.OwnerAsync(B);

        (await ownerB.GetAsync($"/api/v1/marketplaces/payouts/{importId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await UploadAsync(ownerB, account, File(seller, FileLine(id)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsync($"/api/v1/marketplaces/accounts/{account}/payouts/import", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.GetAsync($"/api/v1/marketplaces/accounts/{account}/payout-settings")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await UploadAsync(viewer, account, File(seller, FileLine(id)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var detail = await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/marketplaces/payouts/{importId}"));
        detail.GetProperty("expenses").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "sem finance.view, o bloco Despesas não sai");
    }
}
