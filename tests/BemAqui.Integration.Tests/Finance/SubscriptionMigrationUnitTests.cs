using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>REC-01c, sem banco: sugestão do vínculo (mês e valor), padrões do assistente, piso da cobrança e o job respeitando o piso.</summary>
public class SubscriptionMigrationUnitTests
{
    private static readonly DateOnly Today = new(2026, 11, 29);

    private static MigrationTitleFacts T(Guid id, int year, int month, int day, decimal amount, bool eligible = true) => new(id, new DateOnly(year, month, day), amount, eligible);

    [Fact]
    public void Sugestao_pelo_mes_do_vencimento_e_no_mesmo_mes_fica_o_valor_mais_proximo()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid(), e = Guid.NewGuid();
        var suggested = SubscriptionMigrationRules.Suggest(
            [T(a, 2026, 9, 10, 450m), T(b, 2026, 10, 10, 450m), T(c, 2026, 10, 25, 120m), T(d, 2026, 11, 10, 450m, eligible: false), new MigrationTitleFacts(e, null, 450m, true)], 450m);

        suggested.Should().HaveCount(2);
        suggested[a].Should().Be(new DateOnly(2026, 9, 1));
        suggested[b].Should().Be(new DateOnly(2026, 10, 1));
        suggested.Should().NotContainKey(c, "o outro título do mesmo mês fica sem sugestão");
        suggested.Should().NotContainKey(d, "título inelegível nunca é sugerido");
        suggested.Should().NotContainKey(e, "sem vencimento não há mês");
    }

    [Fact]
    public void Padroes_do_assistente_sao_o_valor_e_o_dia_mais_comuns()
    {
        SubscriptionMigrationDefaults.MostCommon([450m, 450m, 225m]).Should().Be(450m);
        SubscriptionMigrationDefaults.MostCommon([225m, 450m]).Should().Be(450m, "empate: a mensalidade cheia");
        SubscriptionMigrationDefaults.MostCommon([]).Should().BeNull();
        SubscriptionMigrationDefaults.MostCommonDay([new(2026, 1, 10), new(2026, 2, 10), new(2026, 3, 5)]).Should().Be(10);
        SubscriptionMigrationDefaults.MostCommonDay([new(2026, 1, 31)]).Should().Be(28, "dia 29 a 31 vira 28, como na assinatura");
    }

    [Fact]
    public void Piso_e_a_primeira_competencia_sem_titulo_e_sem_vencimento_passado()
    {
        var start = new DateOnly(2026, 6, 1);
        HashSet<DateOnly> covered = [new(2026, 12, 1), new(2027, 1, 1), new(2027, 2, 1)];

        // Novembro vence dia 10 (já passou): o piso pula para dezembro, que está coberto, e para em março.
        SubscriptionMigrationRules.BillingStart(start, 10, covered, Today).Should().Be(new DateOnly(2027, 3, 1));
        // Dia 28 com hoje em 20/11: novembro ainda não venceu e não tem título, então é o piso.
        SubscriptionMigrationRules.BillingStart(start, 28, [], new DateOnly(2026, 11, 20)).Should().Be(new DateOnly(2026, 11, 1));
        // Os meses passados sem título não são gerados: a prévia os lista.
        SubscriptionMigrationRules.Skipped(start, new DateOnly(2027, 3, 1), covered).Should().Equal(
            new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1), new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1));
    }

    [Fact]
    public void Piso_com_meses_cobertos_no_meio_deixa_o_buraco_futuro_para_o_job()
    {
        // Migrar parcial: dezembro e fevereiro têm título, janeiro não. O piso é janeiro; fevereiro o job pula pela cobertura.
        var start = new DateOnly(2026, 12, 1);
        SubscriptionMigrationRules.BillingStart(start, 10, [new(2026, 12, 1), new(2027, 2, 1)], Today).Should().Be(new DateOnly(2027, 1, 1));
    }

    [Fact]
    public void Job_nunca_gera_competencia_antes_do_piso()
    {
        var start = new DateOnly(2026, 1, 1);
        var charges = SubscriptionSchedule.DueUntil(450m, 10, start, 0, false, new DateOnly(2026, 6, 5), 10, billFrom: new DateOnly(2026, 5, 1)).ToList();
        charges.Select(c => c.Competence).Should().Equal(new DateOnly(2026, 5, 1), new DateOnly(2026, 6, 1));
        charges.Should().OnlyContain(c => c.Kind == SubscriptionInvoiceKind.Regular && c.Amount == 450m);

        // Sem piso (assinatura do orçamento), tudo desde o início, como na REC-01b.
        SubscriptionSchedule.DueUntil(450m, 10, start, 0, false, new DateOnly(2026, 6, 5), 10).Should().HaveCount(6);
    }

    [Fact]
    public void Assinatura_migrada_nasce_ativa_com_o_inicio_passado_e_agendada_com_o_futuro()
    {
        var terms = SubscriptionTerms.Defaults(450m, 10) with { StartMode = SubscriptionStartMode.Date, StartDate = new DateOnly(2026, 6, 1) };
        var active = ContractSubscription.Migrated(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Plano", terms, new DateOnly(2027, 3, 1), Today, DateTimeOffset.UtcNow);
        active.Status.Should().Be(SubscriptionStatus.Active);
        active.StartedOn.Should().Be(new DateOnly(2026, 6, 1));
        active.Source.Should().Be(SubscriptionSource.Migration);
        active.BillingStartCompetence.Should().Be(new DateOnly(2027, 3, 1));
        active.FreeMonths.Should().Be(0);

        var future = ContractSubscription.Migrated(Guid.NewGuid(), Guid.NewGuid(), null, "Plano", terms with { StartDate = new DateOnly(2027, 1, 1) }, new DateOnly(2027, 1, 1), Today,
            DateTimeOffset.UtcNow);
        future.Status.Should().Be(SubscriptionStatus.Scheduled);
        future.StartMode.Should().Be(SubscriptionStartMode.Date);

        active.UndoMigration().Should().BeTrue();
        active.Status.Should().Be(SubscriptionStatus.Cancelled);
        active.UndoMigration().Should().BeFalse("desfazer vale uma vez");
    }
}
