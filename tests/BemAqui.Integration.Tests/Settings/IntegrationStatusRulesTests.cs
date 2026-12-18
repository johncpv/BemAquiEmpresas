using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.Finance.Application.Inter;
using BemAqui.Finance.Domain;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>ITG-02 CA 2 (unidade, sem banco): situação e próximo passo do Inter e do fiscal calculados do dado, com as decisões 2, 3 e 6 do PO.</summary>
public class IntegrationStatusRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Window = Now.AddDays(-5);
    private static readonly ProductionReleaseSnapshot Released = new("bank", ProductionReleaseStateCodes.Released, null, Now.AddDays(-30));

    private static InterAccountFacts Account(string name = "Inter", int certDays = 200, BankEnvironment env = BankEnvironment.Production, bool notice = true,
        DateTimeOffset? lastNotice = null, bool issued = false, BankTestOutcome? test = BankTestOutcome.Ok) =>
        new(Guid.NewGuid(), name, true, env, Now.AddDays(certDays).AddHours(1), test, notice, Now.AddDays(-60), lastNotice, issued, BillingReviewed: true, FirstSlipIssued: true);

    [Fact]
    public void Inter_funcionando_sem_acao()
    {
        var status = InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-1), issued: true)], Released, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Ok);
        status.Action.Should().BeNull();
        status.Stalls.Should().BeEmpty();
        status.Steps.Where(s => s.Origin == IntegrationStepOrigin.Data).Should().OnlyContain(s => s.Done == true);
    }

    [Fact]
    public void Duas_contas_um_cartao_com_a_mais_grave_e_o_resumo()
    {
        var status = InterIntegrationStatusSource.Status([Account("Matriz"), Account("Filial", certDays: 12)], Released, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Warning);
        status.Summary.Should().Be("2 contas · 1 vencendo");
        status.NextStep.Should().StartWith("Filial: ");
        status.Items.Should().HaveCount(2);
        status.Action!.Label.Should().Be("Trocar credenciais");
        status.Stalls.Should().ContainSingle(s => s.Code == "inter_certificate");
    }

    [Theory]
    [InlineData(30, IntegrationTone.Warning)] // decisão 3: 30 dias já é "vencendo"
    [InlineData(31, IntegrationTone.Ok)]
    [InlineData(-1, IntegrationTone.Critical)]
    public void Certificado_vencendo_em_30_dias(int days, IntegrationTone tone) =>
        InterIntegrationStatusSource.Status([Account(certDays: days)], Released, Now, false, Window).Tone.Should().Be(tone);

    [Fact]
    public void Aviso_sem_chegar_so_com_boleto_emitido_na_janela()
    {
        var silent = InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-10), issued: true)], Released, Now, false, Window);
        silent.Label.Should().Be("Aviso sem chegar");
        silent.Stalls.Should().ContainSingle(s => s.Code == "bank_notice_silent");

        InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-10), issued: false)], Released, Now, false, Window).Tone.Should().Be(IntegrationTone.Ok,
            "sem boleto emitido no período, silêncio não é problema");
    }

    [Fact]
    public void Liberacao_recusada_e_critica_com_o_motivo_e_pedido_so_do_proprietario()
    {
        var refused = new ProductionReleaseSnapshot("bank", ProductionReleaseStateCodes.Refused, "Credencial de outro CNPJ.", Now);
        var status = InterIntegrationStatusSource.Status([Account()], refused, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Critical);
        status.NextStep.Should().Contain("Credencial de outro CNPJ.");
        status.Action!.OwnerOnly.Should().BeTrue();
        status.Action.RequestsRelease.Should().BeTrue();
        status.Stalls.Should().ContainSingle(s => s.Code == "bank_release_refused");
    }

    /// <summary>
    /// Revisão de segurança da ITG-06 (M1): o motivo livre da recusa ou da suspensão continua na tela, e o texto do PDF repassado (<c>File*</c>) é fixo,
    /// sem o motivo (que pode trazer nome, telefone ou e-mail).
    /// </summary>
    [Fact]
    public void Motivo_livre_da_liberacao_fica_na_tela_e_o_arquivo_usa_o_texto_fixo()
    {
        const string reason = "Ligue para Ana no (11) 98765-4321 ou escreva para analista@bemaqui.com.br.";
        var refused = new ProductionReleaseSnapshot("bank", ProductionReleaseStateCodes.Refused, reason, Now);
        var suspended = refused with { State = ProductionReleaseStateCodes.Suspended };

        var one = InterIntegrationStatusSource.Status([Account()], refused, Now, false, Window);
        one.NextStep.Should().Contain(reason);
        one.FileNextStep.Should().Be(IntegrationFileText.Refused);
        one.Items.Single().Detail.Should().Contain(reason);
        one.Items.Single().FileDetail.Should().Be(IntegrationFileText.Refused);
        InterIntegrationStatusSource.Status([Account("Matriz"), Account("Filial")], suspended, Now, false, Window).FileNextStep.Should()
            .Be("Matriz: " + IntegrationFileText.Suspended);
        InterIntegrationStatusSource.Status([Account()], Released, Now, false, Window).FileNextStep.Should().BeNull("sem texto livre, o arquivo usa o da tela");

        var homologation = Fiscal(allowance: FiscalEnvironmentAllowance.Homologation, env: FiscalEnvironment.Homologation, company: FiscalEnvironment.Homologation);
        var fiscal = FiscalIntegrationStatusSource.Status(homologation, refused with { Kind = "fiscal" }, Now, false);
        fiscal.NextStep.Should().Contain(reason);
        fiscal.FileNextStep.Should().Be(IntegrationFileText.Refused);
        FiscalStep(fiscal, "release").Should().Match<IntegrationStepState>(s => s.Note!.Contains(reason) && s.FileNote == IntegrationFileText.Refused);
        var fiscalSuspended = FiscalIntegrationStatusSource.Status(homologation, suspended with { Kind = "fiscal" }, Now, false);
        fiscalSuspended.FileNextStep.Should().Be(IntegrationFileText.Suspended);
        FiscalStep(fiscalSuspended, "release").FileNote.Should().Be(IntegrationFileText.Suspended);
    }

    [Fact]
    public void Sem_conta_do_inter_nao_comecou_e_leva_ao_cadastro()
    {
        var status = InterIntegrationStatusSource.Status([], null, Now, false);
        status.Tone.Should().Be(IntegrationTone.NotStarted);
        status.Action!.Link.Should().Be("/app/financeiro/contas");
    }

    /// <summary>ITG-03: conta sem conexão com o pedido anotado espera o Inter; com 15 dias úteis sugere cobrar; passados 30, alerta com motivo na pauta.</summary>
    [Theory]
    [InlineData(10, IntegrationTone.Info, "Aguardando o Inter", false)]
    [InlineData(16, IntegrationTone.Info, "Aguardando o Inter", false)]
    [InlineData(31, IntegrationTone.Warning, "Inter sem resposta", true)]
    public void Pedido_ao_Inter_anotado_conta_os_dias_uteis(int businessDays, IntegrationTone tone, string label, bool stall)
    {
        var today = new DateOnly(2026, 12, 16);
        var requested = today;
        for (var counted = 0; counted < businessDays;)
        {
            requested = requested.AddDays(-1);
            if (requested.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                counted++;
            }
        }

        var account = new InterAccountFacts(Guid.NewGuid(), "Inter", false, null, null, null, false, null, null, false,
            new Dictionary<string, DateOnly> { [IntegrationCatalog.InterBankRequest] = requested });
        var status = InterIntegrationStatusSource.Status([account], null, Now, false, Window, today);

        status.Tone.Should().Be(tone);
        status.Label.Should().Be(label);
        status.NextStep.Should().Contain("há " + businessDays + " dias úteis").And.Contain("até 30");
        status.Stalls.Any(s => s.Code == InterIntegrationStatusSource.BankWaitingStall).Should().Be(stall);
        var approval = status.Steps.Single(s => s.Code == IntegrationCatalog.InterBankApproval);
        approval.Done.Should().BeFalse();
        approval.Wait!.Chase.Should().Be(businessDays >= 15);
        status.Steps.Single(s => s.Code == IntegrationCatalog.InterBankRequest).DoneOn.Should().Be(requested);
        status.Items.Single().SubjectId.Should().Be(account.AccountId, "o checklist é por conta (CA 6)");
    }

    [Fact]
    public void Credencial_salva_prova_os_passos_de_fora_e_funcionando_mostra_os_dados()
    {
        var notice = Now.AddDays(-1);
        var status = InterIntegrationStatusSource.Status([Account(lastNotice: notice, issued: true) with { LastStatementAt = Now.AddHours(-3) }], Released, Now, false, Window);

        status.Steps.Where(s => s.Origin == IntegrationStepOrigin.Outside).Should().OnlyContain(s => s.Done == true && s.DoneOn == null && s.Wait == null);
        status.Items.Single().Facts!.Select(f => f.Code).Should().Equal("certificate_not_after", "last_notice", "last_statement");
    }

    [Fact]
    public void Anotacao_sem_conta_vai_para_a_primeira_conta_do_Inter()
    {
        var first = Guid.NewGuid();
        var on = new DateOnly(2026, 12, 1);
        var notes = new[] { new InterOutsideNote(IntegrationCatalog.InterBankRequest, null, on), new InterOutsideNote(IntegrationCatalog.InterBankFiles, null, on),
            new InterOutsideNote(IntegrationCatalog.InterBankFiles, first, on.AddDays(3)) };

        var resolved = InterOutsideSteps.Resolve(notes, first);

        resolved[first].Should().Equal(new Dictionary<string, DateOnly> { [IntegrationCatalog.InterBankRequest] = on, [IntegrationCatalog.InterBankFiles] = on.AddDays(3) },
            "a da conta vale sobre a sem conta");
        InterOutsideSteps.Resolve(notes.Take(1), null)[Guid.Empty].Should().ContainKey(IntegrationCatalog.InterBankRequest, "sem conta do Inter, fica no cartão");
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, InterOutsideStepService.FutureMessage)]
    [InlineData(-366, null)]
    [InlineData(-367, InterOutsideStepService.TooOldMessage)]
    public void Data_do_passo_de_fora_nao_futura_nem_de_mais_de_um_ano(int offset, string? message)
    {
        var today = new DateOnly(2026, 12, 16);
        (InterOutsideStepService.DateRefusal(today.AddDays(offset), today)?.Message).Should().Be(message);
    }

    private static FiscalIntegrationFacts Fiscal(bool configured = true, bool active = true, int? certDays = 200, FiscalEnvironmentAllowance allowance = FiscalEnvironmentAllowance.Production,
        FiscalEnvironment? env = FiscalEnvironment.Production, string? test = "ok", int pendingFields = 0, IReadOnlyDictionary<string, DateOnly>? notes = null,
        int pendingRules = 0, bool firstInvoice = true, FiscalEnvironment company = FiscalEnvironment.Production, int? pendingCritical = null) =>
        new(configured, active, test, env, certDays is { } d ? Now.AddDays(d).AddHours(1) : null, allowance, notes, pendingFields, NfseConfirmed: pendingFields == 0,
            CnaeConfirmed: pendingFields == 0, PendingRules: pendingRules, CompanyEnvironment: company, FirstInvoice: firstInvoice,
            PendingCriticalFields: pendingCritical ?? pendingFields);

    [Fact]
    public void Fiscal_do_nao_configurado_ao_emitindo()
    {
        FiscalIntegrationStatusSource.Status(Fiscal(configured: false, active: false), null, Now, false).Tone.Should().Be(IntegrationTone.NotStarted);
        FiscalIntegrationStatusSource.Status(Fiscal(active: false, test: "refused"), null, Now, false).Tone.Should().Be(IntegrationTone.Critical);
        FiscalIntegrationStatusSource.Status(Fiscal(certDays: null), null, Now, false).Label.Should().Be("Falta o certificado A1");
        FiscalIntegrationStatusSource.Status(Fiscal(certDays: 20), null, Now, false).Label.Should().Be("Certificado A1 vence em 20 dias");
        FiscalIntegrationStatusSource.Status(Fiscal(allowance: FiscalEnvironmentAllowance.Homologation, env: FiscalEnvironment.Homologation, company: FiscalEnvironment.Homologation), null, Now, false)
            .Action!.RequestsRelease
            .Should().BeTrue();
        FiscalIntegrationStatusSource.Status(Fiscal(env: FiscalEnvironment.Homologation, company: FiscalEnvironment.Homologation), null, Now, false).Label.Should().Be("Liberada");
        FiscalIntegrationStatusSource.Status(Fiscal(), null, Now, false).Tone.Should().Be(IntegrationTone.Ok);
        FiscalIntegrationStatusSource.Status(Fiscal(), null, Now, simulated: true).Label.Should().Be("Simulado");
    }

    /// <summary>Revisão de segurança da ITG-04 (M1): Emissor em produção e Configurações → Fiscal em homologação = nota real sem financeiro; crítico e para.</summary>
    [Fact]
    public void Fiscal_emissor_em_producao_e_empresa_em_homologacao_e_critico_e_para()
    {
        var status = FiscalIntegrationStatusSource.Status(Fiscal(company: FiscalEnvironment.Homologation, certDays: 20), null, Now, false);

        status.Tone.Should().Be(IntegrationTone.Critical, "vem antes do A1 vencendo");
        status.NextStep.Should().Be(FiscalIntegrationStatusSource.IssuerAheadText);
        status.Action!.Link.Should().Be(FiscalIntegrationStatusSource.SettingsLink);
        status.Stalls.Should().ContainSingle(s => s.Code == "fiscal_environment_mismatch" && s.Link == FiscalIntegrationStatusSource.SettingsLink);
        FiscalStep(status, "production_on").Should().Match<IntegrationStepState>(s => s.Done == false && s.Note == FiscalIntegrationStatusSource.IssuerAheadText);
    }

    /// <summary>M1, a direção inversa: a empresa ligou a produção, o emitente segue em homologação no Emissor; alerta, sem parar, com quem faz.</summary>
    [Fact]
    public void Fiscal_empresa_em_producao_e_emissor_em_homologacao_e_alerta()
    {
        var status = FiscalIntegrationStatusSource.Status(Fiscal(env: FiscalEnvironment.Homologation), null, Now, false);

        status.Tone.Should().Be(IntegrationTone.Warning);
        status.NextStep.Should().Be(FiscalIntegrationStatusSource.CompanyAheadText + " Quem faz: o suporte do BemAqui.");
        status.Stalls.Should().BeEmpty();
        FiscalStep(status, "production_on").Done.Should().BeFalse();
    }

    /// <summary>B2: a ação segue os críticos de NF-e da LIB-02; o texto mantém o total que falta.</summary>
    [Fact]
    public void Fiscal_sem_critico_pendente_pede_liberacao_mesmo_com_campos_a_conferir()
    {
        var status = FiscalIntegrationStatusSource.Status(Fiscal(allowance: FiscalEnvironmentAllowance.Homologation, env: FiscalEnvironment.Homologation,
            company: FiscalEnvironment.Homologation, pendingFields: 2, pendingCritical: 0), null, Now, false);

        status.Action!.RequestsRelease.Should().BeTrue();
        status.NextStep.Should().StartWith("Faltam 2 campos a conferir com a contadora");
    }

    private static IntegrationStepState FiscalStep(IntegrationStatus status, string code) => status.Steps.Single(s => s.Code == code);

    /// <summary>ITG-04 CA 1 a 4: os passos de fora e de dentro, na ordem, com o que falta conferir, quem faz a chave e a liberação da LIB-02.</summary>
    [Fact]
    public void Checklist_do_fiscal_na_ordem_com_os_campos_que_faltam()
    {
        var status = FiscalIntegrationStatusSource.Status(Fiscal(allowance: FiscalEnvironmentAllowance.Homologation, env: FiscalEnvironment.Homologation, pendingFields: 3,
            pendingRules: 2, firstInvoice: false, company: FiscalEnvironment.Homologation), null, Now, false);

        status.Steps.Select(s => s.Code).Should().Equal(IntegrationCatalog.FiscalCertificateBought, IntegrationCatalog.FiscalAccountant, IntegrationCatalog.FiscalCityHall,
            IntegrationCatalog.FiscalCnae, "emitter_key", "connection", "settings_confirmed", "certificate", "tax_rules", "release", "production_on", "first_invoice");
        FiscalStep(status, IntegrationCatalog.FiscalAccountant).Should().Match<IntegrationStepState>(s => s.Done == false && s.Pending == 3);
        FiscalStep(status, "settings_confirmed").Should().Match<IntegrationStepState>(s => s.Done == false && s.Pending == 3 && s.Note!.StartsWith("Faltam 3 campos", StringComparison.Ordinal));
        FiscalStep(status, "tax_rules").Should().Match<IntegrationStepState>(s => s.Done == false && s.Pending == 2);
        FiscalStep(status, IntegrationCatalog.FiscalCertificateBought).Done.Should().BeTrue("o A1 enviado prova o A1 comprado");
        FiscalStep(status, "emitter_key").Should().Match<IntegrationStepState>(s => s.Who == IntegrationCatalog.BemAquiSupport && s.Done == true && s.Note!.Contains("salva", StringComparison.Ordinal));
        status.Label.Should().Be("Homologação");
        status.NextStep.Should().StartWith("Faltam 3 campos a conferir com a contadora");
        status.Action!.Link.Should().Be(FiscalIntegrationStatusSource.SettingsLink, "o próximo passo leva direto a Configurações → Fiscal");
    }

    [Fact]
    public void Checklist_do_fiscal_sem_chave_anotacoes_e_liberacao()
    {
        var notes = new Dictionary<string, DateOnly> { [IntegrationCatalog.FiscalAccountant] = new(2026, 12, 10) };
        var pending = new ProductionReleaseSnapshot("fiscal", ProductionReleaseStateCodes.Pending, null, Now.AddDays(-1));

        var empty = FiscalIntegrationStatusSource.Status(Fiscal(configured: false, active: false, certDays: null, pendingFields: 1, notes: notes), null, Now, false);
        var asked = FiscalIntegrationStatusSource.Checklist(Fiscal(allowance: FiscalEnvironmentAllowance.Homologation), pending, certificateOk: true);
        var on = FiscalIntegrationStatusSource.Status(Fiscal(firstInvoice: false), null, Now, false);

        FiscalStep(empty, "emitter_key").Should().Match<IntegrationStepState>(s => s.Done == false && s.Note!.StartsWith("Aguardando a chave do suporte do BemAqui", StringComparison.Ordinal));
        FiscalStep(empty, IntegrationCatalog.FiscalAccountant).Should().Match<IntegrationStepState>(s => s.Done == true && s.DoneOn == new DateOnly(2026, 12, 10) && s.Pending == 1);
        FiscalStep(empty, IntegrationCatalog.FiscalCertificateBought).Done.Should().BeFalse("sem anotação e sem A1 enviado");
        asked.Single(s => s.Code == "release").Note.Should().Be("Pedido enviado: aguardando o BemAqui conferir.");
        FiscalStep(on, "production_on").Done.Should().BeTrue();
        FiscalStep(on, "first_invoice").Done.Should().BeFalse();
        on.NextStep.Should().Contain("primeira nota real");
        FiscalIntegrationStatusSource.PendingFieldsText(1).Should().Be("Falta 1 campo a conferir com a contadora");
    }
}
