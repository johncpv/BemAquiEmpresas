using System.Net;
using System.Net.Http.Json;
using BemAqui.Finance.Application;
using BemAqui.Identity.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// FIN-10b CA 1 e 3: a autoconfirmação da conciliação nasce desligada (R$ 1.000,00 de máximo) e muda só pelo Proprietário, com o código do
/// autenticador (um só para as duas regras), modo visto, auditoria e aviso aos outros Proprietários. Fica aqui porque reusa o Proprietário
/// com TOTP da FIN-10a.
/// </summary>
public partial class PaymentOrderTests
{
    private Task<decimal> StoredAsync(string key) => WithDbAsync(db => db.FinanceParameters.Where(p => p.Key == key).Select(p => p.Value).SingleAsync());

    private Task<int> ResetSelfConfirmAsync() => WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE finance.parameters SET value = CASE key WHEN {FinanceParametersService.ReconciliationSelfConfirm} THEN 0 WHEN {FinanceParametersService.ReconciliationSelfConfirmDailyCap} THEN 5000 ELSE 1000 END WHERE key IN ({FinanceParametersService.ReconciliationSelfConfirm}, {FinanceParametersService.ReconciliationSelfConfirmCap}, {FinanceParametersService.ReconciliationSelfConfirmDailyCap})"));

    private static readonly string[] RuleKeys =
    [
        FinanceParametersService.OwnerCanApproveOwn, FinanceParametersService.ReconciliationSelfConfirm, FinanceParametersService.ReconciliationSelfConfirmCap,
        FinanceParametersService.ReconciliationSelfConfirmDailyCap,
    ];

    /// <summary>O xmin das linhas das regras que só o Proprietário muda: igual = ninguém reescreveu.</summary>
    private Task<List<uint>> RuleVersionsAsync() => WithDbAsync(db => db.FinanceParameters.Where(p => RuleKeys.Contains(p.Key)).OrderBy(p => p.Key).Select(p => p.Version).ToListAsync());

    [Fact]
    public async Task Autoconfirmacao_da_conciliacao_nasce_desligada_e_muda_so_pelo_Proprietario_com_codigo()
    {
        await ResetSelfConfirmAsync();
        var (authorId, author, code) = await OwnerWithTotpAsync();
        var (otherOwnerId, _) = await ActorAsync(Group.OwnerSeedKey);
        var (_, outsider, _) = await ApproverOutsideOwnerAsync(settingsEdit: true);
        try
        {
            // CA 1: o seeder grava "Nunca" e R$ 1.000,00 (nenhum provisionamento liga).
            var limits = await JsonAsync(await author.GetAsync(Parameters));
            limits.GetProperty("reconciliationSelfConfirm").GetString().Should().Be("Never");
            limits.GetProperty("reconciliationSelfConfirmCap").GetDecimal().Should().Be(1000m);
            limits.GetProperty("reconciliationSelfConfirmDailyCap").GetDecimal().Should().Be(5000m, "5 vezes o máximo por par (achado A2)");

            // B1 e A2: o máximo por par vai até R$ 10.000,00 e o do dia até R$ 50.000,00 (validação antes do código).
            Code(await JsonAsync(await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirmCap", 10_000.01m), ("code", "000000")))))
                .Should().Be("validation");
            Code(await JsonAsync(await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirmDailyCap", 50_000.01m), ("code", "000000")))))
                .Should().Be("validation");
            Code(await JsonAsync(await outsider.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirmDailyCap", 9000m))))).Should().Be("forbidden");

            // CA 3: fora do Proprietário não muda o modo nem o máximo; sem código e com código errado, nada grava.
            Code(await JsonAsync(await outsider.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirm", "AnyApprover"), ("code", await code()))))).Should().Be("forbidden");
            Code(await JsonAsync(await outsider.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirmCap", 5000m))))).Should().Be("forbidden");
            Code(await JsonAsync(await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirm", "OwnerOnly"))))).Should().Be("two_factor_required");
            Code(await JsonAsync(await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirmCap", 5000m), ("code", "000000"))))).Should().Be("two_factor_invalid");
            (await StoredAsync(FinanceParametersService.ReconciliationSelfConfirm)).Should().Be(0m);
            (await StoredAsync(FinanceParametersService.ReconciliationSelfConfirmCap)).Should().Be(1000m);

            // Modo visto desatualizado: 409.
            var stale = await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirm", "OwnerOnly"), ("reconciliationSelfConfirmSeen", "AnyApprover"), ("code", await code())));
            stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

            // Com o código: grava, avisa só os outros Proprietários e audita.
            var on = await author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("reconciliationSelfConfirm", "OwnerOnly"), ("reconciliationSelfConfirmSeen", "Never"),
                ("reconciliationSelfConfirmCap", 2500m), ("code", await code())));
            on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync());
            var saved = await JsonAsync(on);
            saved.GetProperty("reconciliationSelfConfirm").GetString().Should().Be("OwnerOnly");
            saved.GetProperty("reconciliationSelfConfirmCap").GetDecimal().Should().Be(2500m);
            saved.GetProperty("selfApprovalMode").GetString().Should().Be(limits.GetProperty("selfApprovalMode").GetString(), "a regra da OP não muda junto");
            const string title = "mudou \"Quem importou o extrato pode confirmar a conciliação dele?\" de Nunca para Só o Proprietário (até R$";
            (await WithDbAsync(db => db.Notifications.CountAsync(n => n.UserId == otherOwnerId && n.Title.Contains(title)))).Should().Be(1);
            (await WithDbAsync(db => db.Notifications.CountAsync(n => n.UserId == authorId && n.Title.Contains("Quem importou o extrato")))).Should().Be(0);
            var parameterId = await WithDbAsync(db => db.FinanceParameters.Where(p => p.Key == FinanceParametersService.ReconciliationSelfConfirm).Select(p => p.Id).SingleAsync());
            (await WithDbAsync(db => db.AuditEntries.CountAsync(a => a.Entity == "FinanceParameter" && a.EntityId == parameterId.ToString() && a.UserId == authorId))).Should().BeGreaterThan(0);

            // "Salvar limites" sem mexer nas duas regras não pede código (quem não é Proprietário salva).
            var plain = await outsider.PutAsJsonAsync(Parameters, LimitsBody(saved, ("backdateDays", 9)));
            plain.StatusCode.Should().Be(HttpStatusCode.OK, await plain.Content.ReadAsStringAsync());
            (await StoredAsync(FinanceParametersService.ReconciliationSelfConfirm)).Should().Be(1m);
        }
        finally
        {
            await ResetSelfConfirmAsync();
        }
    }

    [Fact]
    public async Task Salvar_limites_nao_reescreve_as_regras_do_Proprietario_nem_na_corrida()
    {
        await ResetSelfConfirmAsync();
        var (_, author, code) = await OwnerWithTotpAsync();
        var (_, editor, _) = await ApproverOutsideOwnerAsync(settingsEdit: true);
        try
        {
            var limits = await JsonAsync(await author.GetAsync(Parameters));
            var mode = await StoredAsync(FinanceParametersService.OwnerCanApproveOwn);

            // M3: sem mexer nas regras, quem salva os limites não toca nas linhas delas (nem com o mesmo valor).
            var versions = await RuleVersionsAsync();
            (await editor.PutAsJsonAsync(Parameters, LimitsBody(limits, ("backdateDays", 8)))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await RuleVersionsAsync()).Should().Equal(versions);

            // Corrida: o Proprietário liga a regra enquanto outros salvam os limites que leram antes; a troca dele fica.
            var ownerCode = await code();
            var owner = author.PutAsJsonAsync(Parameters, LimitsBody(limits, ("backdateDays", 8), ("reconciliationSelfConfirm", "AnyApprover"), ("reconciliationSelfConfirmSeen", "Never"),
                ("reconciliationSelfConfirmDailyCap", 3000m), ("code", ownerCode)));
            var others = Enumerable.Range(0, 8).Select(_ => editor.PutAsJsonAsync(Parameters, LimitsBody(limits, ("backdateDays", 8)))).ToList();
            var all = await Task.WhenAll(others.Prepend(owner));
            all[0].StatusCode.Should().Be(HttpStatusCode.OK, await all[0].Content.ReadAsStringAsync());
            all.Skip(1).Should().AllSatisfy(r => r.StatusCode.Should().Be(HttpStatusCode.OK));
            (await StoredAsync(FinanceParametersService.ReconciliationSelfConfirm)).Should().Be(2m);
            (await StoredAsync(FinanceParametersService.ReconciliationSelfConfirmDailyCap)).Should().Be(3000m);
            (await StoredAsync(FinanceParametersService.OwnerCanApproveOwn)).Should().Be(mode, "a regra da OP não muda junto");
        }
        finally
        {
            await ResetSelfConfirmAsync();
        }
    }
}
