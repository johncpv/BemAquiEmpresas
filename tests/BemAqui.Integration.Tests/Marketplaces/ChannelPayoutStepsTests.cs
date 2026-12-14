using System.Globalization;
using System.Net;
using System.Text;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Payouts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01h, integração (Testcontainers, conector de teste, relatórios montados, nenhum canal real): o relatório gerado sob pedido em passos retomáveis da fila, sem
/// prender o worker (CA 7), o aviso "ainda sendo gerado" na tela (CA 20), a origem que não se forja (CA 10) e o arquivo sem vendedor conferido pelos pedidos da
/// conta (CA 11), com a recusa que não grava nada.
/// </summary>
public class ChannelPayoutStepsTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private DateOnly Today => BusinessTime.Today(_h.Clock);

    private DateOnly Day => Today.AddDays(-1);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Conta pronta com um pedido pago de 300, tarifas de 60 e título de 240 (como na MKT-00m1).</summary>
    private async Task<(Guid Account, string Seller, OrderScript Script, string OrderId)> ReadyOrderAsync()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)]);
        script.Fees[id] = new ChannelFeesData("BRL", 300m, [new ChannelFeeData(ChannelFeeKinds.Commission, 60m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)]);
        await _h.FetchAsync(A, account, id);
        await _h.WithDbAsync(A, async db =>
        {
            var bankId = await db.BankAccounts.Where(b => b.IsActive).OrderBy(b => b.Name).Select(b => b.Id).FirstAsync();
            var entity = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            entity.SetPayoutSettings(bankId, 0m, 50m).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return bankId;
        });
        return (account, seller, script, id);
    }

    /// <summary>Mais pedidos pagos na mesma conta (a conferência de dono do arquivo pede um mínimo de pedidos encontrados).</summary>
    private async Task<List<string>> MoreOrdersAsync(Guid account, string seller, OrderScript script, int count)
    {
        var ids = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var (product, _) = await _h.ProductAsync(A, 20);
            var listing = "L" + ChannelOrderHarness.Number();
            await _h.LinkAsync(A, account, listing, product);
            var id = ChannelOrderHarness.Number();
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)]);
            script.Fees[id] = new ChannelFeesData("BRL", 300m, [new ChannelFeeData(ChannelFeeKinds.Commission, 60m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)]);
            await _h.FetchAsync(A, account, id);
            ids.Add(id);
        }

        return ids;
    }

    private PayoutLineRaw Release(string order) => new("R" + order, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, order, 300m, 60m, 240m, Day);

    private string File(string seller, params string[] orders) => FileOn(Day, seller, "240", orders);

    private static string FileOn(DateOnly day, string seller, string net, params string[] orders) =>
        string.Join('\n', new[] { $"#repasses;{seller};BRL;{day.ToString("yyyy-MM-dd", Inv)};{day.ToString("yyyy-MM-dd", Inv)}" }
            .Concat(orders.Select(o => string.Join(';', "R" + o, PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, o, "300",
                (300m - decimal.Parse(net, Inv)).ToString(Inv), net, day.ToString("yyyy-MM-dd", Inv)))));

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid account, string content, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "repasses.csv" } };
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        return client.PostAsync($"/api/v1/marketplaces/accounts/{account}/payouts/file", form);
    }

    private Task<List<PayoutImport>> ImportsAsync(Guid account) =>
        _h.WithDbAsync(A, db => db.PayoutImports.AsNoTracking().Where(i => i.AccountId == account).ToListAsync());

    private Task<bool> GeneratingAsync(Guid account) =>
        _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ImportPayoutsExecutor.GeneratingKind && h.ResolvedAt == null));

    [Fact]
    public async Task Relatorio_que_demora_e_lido_em_passos_da_fila_sem_prender_o_worker()
    {
        var (account, seller, script, id) = await ReadyOrderAsync();
        var (_, owner) = await _h.OwnerAsync(A);
        script.GeneratingSteps = 2;
        script.Payouts[Day] = new PayoutReportRaw(seller, "BRL", Day, Day, [Release(id)]);

        // Pedir: o canal começa a gerar; o executor termina e deixa o próximo passo na fila, com a marca e a espera, sem importar nada.
        await _h.EnqueueAsync(A, account, PayoutSyncKinds.Import, PayoutSyncKinds.Key(Day));
        await _h.RunAsync(A, account);
        (await ImportsAsync(account)).Should().BeEmpty();
        var next = (await _h.RequestsAsync(A, account)).Where(r => r.Kind == PayoutSyncKinds.Import && r.Status == SyncRequestStatus.Pending).Should().ContainSingle().Subject;
        (next.Key, next.NotBefore > _h.Clock.GetUtcNow()).Should().Be((PayoutSyncKinds.Key(Day), true));
        SyncPayload.Read(next.Payload).Should().Contain(ImportPayoutsExecutor.PollsKey, "1");
        (await GeneratingAsync(account)).Should().BeTrue();
        var overview = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/payouts/overview"));
        overview.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("accountId").GetGuid() == account).GetProperty("reportGenerating").GetBoolean().Should().BeTrue();

        // Consultar e baixar: a fila volta depois da espera; cada passo recebe a marca do anterior; o repasse nasce da API.
        for (var step = 0; step < 2; step++)
        {
            _h.Clock.Advance(TimeSpan.FromMinutes(11));
            await _h.RunAsync(A, account);
        }

        script.PendingSeen.Should().Equal(string.Empty, "gerando-1", "gerando-2");
        (await ImportsAsync(account)).Should().ContainSingle().Which.Source.Should().Be(PayoutSource.Api);
        (await GeneratingAsync(account)).Should().BeFalse("o aviso fecha quando o relatório chega");
    }

    [Fact]
    public async Task Relatorio_que_nunca_fica_pronto_desiste_com_aviso_e_o_job_nao_falha()
    {
        var (account, _, script, _) = await ReadyOrderAsync();
        script.GeneratingSteps = 1000;

        await _h.EnqueueAsync(A, account, PayoutSyncKinds.Import, PayoutSyncKinds.Key(Day));
        for (var step = 0; step < 14; step++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(11));
        }

        script.PendingSeen.Count.Should().Be(13, "o primeiro passo e as 12 voltas da configuração");
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == PayoutSyncKinds.Import && r.Status != SyncRequestStatus.Done);
        (await GeneratingAsync(account)).Should().BeFalse();
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ImportPayoutsExecutor.HealthKind && h.ResolvedAt == null)))
            .Should().BeTrue();
        (await ImportsAsync(account)).Should().BeEmpty();
    }

    [Fact]
    public async Task Arquivo_sem_vendedor_e_conferido_pelos_pedidos_e_a_origem_nao_se_forja()
    {
        var (account, seller, script, id) = await ReadyOrderAsync();
        var (_, owner) = await _h.OwnerAsync(A);
        var orders = new List<string> { id };
        orders.AddRange(await MoreOrdersAsync(account, seller, script, 2));

        // Revisão M2: enviar o arquivo exige também aprovar repasses (o arquivo aplica as tarifas finais nos pedidos).
        var onlyEdit = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await UploadAsync(onlyEdit, account, File(string.Empty, [.. orders]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Revisão M2: um pedido só da conta não basta (mínimo de pedidos encontrados).
        (await UploadAsync(owner, account, File(string.Empty, id))).StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);

        // CA 11: relatório de outra conta (os pedidos não existem nesta): recusado, nada gravado.
        var other = await UploadAsync(owner, account, File(string.Empty, "9" + ChannelOrderHarness.Number()[1..], "8" + ChannelOrderHarness.Number()[1..]));
        other.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        (await other.Content.ReadAsStringAsync()).Should().Contain(PayoutOwnership.Code).And.Contain(PayoutOwnership.Message);
        (await ImportsAsync(account)).Should().BeEmpty();

        // CA 10: o relatório desta conta entra com origem "arquivo", mesmo com um campo pedindo "Api" (a origem é do caminho de entrada).
        var accepted = await UploadAsync(owner, account, File(string.Empty, [.. orders]), ("source", "Api"), ("origin", "Api"));
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        var import = (await ImportsAsync(account)).Should().ContainSingle().Subject;
        (import.Source, import.RequiresStatement, import.UploadedBy is not null).Should().Be((PayoutSource.File, true, true));
    }

    [Fact]
    public async Task Mesma_movimentacao_em_outro_repasse_com_outros_valores_recusa_o_relatorio()
    {
        var (account, seller, script, id) = await ReadyOrderAsync();
        var (_, owner) = await _h.OwnerAsync(A);
        var orders = new List<string> { id };
        orders.AddRange(await MoreOrdersAsync(account, seller, script, 2));
        (await UploadAsync(owner, account, FileOn(Day, seller, "240", [.. orders]))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Revisão A1: outro relatório (outro dia) com a mesma referência e outro valor: recusado inteiro, nada some calado.
        var changed = await UploadAsync(owner, account, FileOn(Day.AddDays(-1), seller, "220", [.. orders]));
        changed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await changed.Content.ReadAsStringAsync()).Should().Contain(ChannelPayoutImporter.RefConflictCode);
        (await ImportsAsync(account)).Should().ContainSingle();
    }
}
