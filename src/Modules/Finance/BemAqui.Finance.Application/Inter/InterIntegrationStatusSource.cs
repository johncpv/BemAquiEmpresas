using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Inter;

/// <summary>
/// O que a Central precisa saber de uma conta 077 (sem segredo, sem client id, sem titular nem URL do aviso). ITG-03: as anotações dos passos de fora
/// (<see cref="Notes"/>, já com a adoção da "sem conta"), a cobrança conferida (multa e juros, da empresa), o primeiro boleto emitido e o último extrato do banco.
/// </summary>
public sealed record InterAccountFacts(
    Guid AccountId,
    string Name,
    bool Connected,
    BankEnvironment? Environment,
    DateTimeOffset? CertificateNotAfter,
    BankTestOutcome? LastTest,
    bool NoticeActive,
    DateTimeOffset? NoticeSince,
    DateTimeOffset? LastNoticeAt,
    bool SlipIssuedInWindow,
    IReadOnlyDictionary<string, DateOnly>? Notes = null,
    bool BillingReviewed = false,
    bool FirstSlipIssued = false,
    DateTimeOffset? LastStatementAt = null);

/// <summary>
/// Cartão "Banco Inter" da Central (ITG-02, decisão 6 do PO): um cartão para todas as contas 077 ("2 contas · 1 vencendo") e uma linha por conta no expansor.
/// Situação só do dado: integração, certificado (30 dias, decisão 3), teste, ambiente, liberação da cobrança real (LIB-01) e aviso de pagamento. "Aviso sem
/// chegar" (decisão 2): conta em Produção com a cobrança liberada e o aviso ativo há mais de 3 dias úteis, boleto emitido nesse período e nenhum aviso do Inter
/// na janela (feriado não conta como dia não útil: a janela é de segunda a sexta).
/// Checklist guiado (ITG-03): os passos de fora vêm das anotações por conta (a "sem conta" vai para a primeira conta do Inter), com a espera do Inter em dias
/// úteis (15 sugere cobrar o gerente; passados 30, alerta e pauta); depois de funcionando, a validade do certificado, o último aviso e o último extrato.
/// </summary>
public sealed class InterIntegrationStatusSource(IFinanceDb db, BemAquiDbContext shared, IProductionReleaseSnapshots releases, TimeProvider clock) : IIntegrationStatusSource
{
    public const string Base = "/app/configuracoes/integracoes/inter";

    /// <summary>Onde fica o checklist (expansor Passos da Central): o motivo da pauta "Inter sem resposta" leva para lá.</summary>
    public const string CentralLink = "/app/configuracoes/integracoes";

    public const string BankWaitingStall = "inter_bank_request_overdue";

    public IReadOnlyList<string> Keys => [IntegrationCatalog.Inter];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Simulated)
        {
            return [Simulated()]; // decisão 7: na empresa de teste o banco é o simulado (banco 999), sem Inter e sem liberação
        }

        var now = clock.GetUtcNow();
        var window = IntegrationOverviewRules.BusinessWindowStart(request.Today, IntegrationCatalog.SilentBusinessDays);
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(a => a.Kind == BankAccountKind.Bank && a.IsActive && a.BankCode == BankIntegrationService.InterBankCode)
            .OrderBy(a => a.Name).Select(a => new { a.Id, a.Name, a.CreatedAt }).ToListAsync(cancellationToken);
        var notes = await db.IntegrationOutsideSteps.AsNoTracking().Where(s => s.IntegrationKey == IntegrationCatalog.Inter)
            .Select(s => new InterOutsideNote(s.StepKey, s.BankAccountId, s.DoneOn)).ToListAsync(cancellationToken);
        var first = accounts.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefault();
        var notesByAccount = InterOutsideSteps.Resolve(notes, first);
        if (accounts.Count == 0)
        {
            return [Status([], null, now, request.Simulated, today: request.Today, orphanNotes: notesByAccount.GetValueOrDefault(Guid.Empty))];
        }

        var ids = accounts.Select(a => a.Id).ToList();
        var integrations = await db.BankIntegrations.AsNoTracking().Where(i => ids.Contains(i.BankAccountId)).ToDictionaryAsync(i => i.BankAccountId, cancellationToken);
        var scopes = integrations.Values.Where(i => i.WebhookActive).Select(i => i.Id).ToList();
        var lastNotices = scopes.Count == 0
            ? []
            : await shared.WebhookEvents.AsNoTracking().Where(e => e.Provider == InterWebhook.ProviderCode && scopes.Contains(e.ScopeId))
                .GroupBy(e => e.ScopeId).Select(g => new { ScopeId = g.Key, At = g.Max(e => e.ReceivedAt) }).ToDictionaryAsync(x => x.ScopeId, x => (DateTimeOffset?)x.At, cancellationToken);
        var noticeAccounts = integrations.Values.Where(i => i.WebhookActive).Select(i => i.BankAccountId).ToList();
        var issued = noticeAccounts.Count == 0
            ? []
            : await db.BillingSlips.AsNoTracking().Where(s => noticeAccounts.Contains(s.BankAccountId) && s.IssuedAt >= window).Select(s => s.BankAccountId).Distinct().ToListAsync(cancellationToken);
        var everIssued = await db.BillingSlips.AsNoTracking().Where(s => ids.Contains(s.BankAccountId) && s.IssuedAt != null).Select(s => s.BankAccountId).Distinct().ToListAsync(cancellationToken);
        var statements = await db.BankStatementBatches.AsNoTracking().Where(b => ids.Contains(b.BankAccountId) && b.Source == StatementSource.Api && b.UndoneAt == null)
            .GroupBy(b => b.BankAccountId).Select(g => new { AccountId = g.Key, At = g.Max(b => b.ImportedAt) }).ToDictionaryAsync(x => x.AccountId, x => (DateTimeOffset?)x.At, cancellationToken);
        var reviewKeys = BillingSettingsService.Reviewable.Select(r => r.Key).ToArray();
        var reviewed = await db.FinanceParameters.AsNoTracking().CountAsync(p => reviewKeys.Contains(p.Key) && p.ReviewState == ParameterReviewState.Confirmed, cancellationToken)
            >= reviewKeys.Length;

        var facts = accounts.Select(a =>
        {
            var integration = integrations.GetValueOrDefault(a.Id);
            var active = integration is { IsActive: true };
            return new InterAccountFacts(a.Id, a.Name, active, active ? integration!.Environment : null, active ? integration!.CertificateNotAfter : null,
                active ? integration!.LastTestOutcome : null, integration?.WebhookActive == true, integration?.WebhookRegisteredAt,
                integration is null ? null : lastNotices.GetValueOrDefault(integration.Id), issued.Contains(a.Id),
                notesByAccount.GetValueOrDefault(a.Id), reviewed, everIssued.Contains(a.Id), statements.GetValueOrDefault(a.Id));
        }).ToList();

        // A liberação é do tenant (ADR 0064); só vale ler o catálogo com alguma conta em Produção.
        var release = facts.Any(f => f.Connected && f.Environment == BankEnvironment.Production) && !request.Simulated
            ? await releases.CurrentAsync(ProductionReleaseKinds.Bank, cancellationToken)
            : null;
        return [Status(facts, release, now, request.Simulated, window, request.Today)];
    }

    /// <summary>Empresa de teste: o cartão mostra o banco simulado, sem passo de liberação.</summary>
    public static IntegrationStatus Simulated() =>
        new(IntegrationCatalog.Inter, IntegrationTone.Ok, "Simulado", "Banco simulado da empresa de teste: boleto, pagamento e extrato sem banco de verdade.", null, null,
            IntegrationCatalog.Steps(IntegrationCatalog.Inter, new Dictionary<string, bool?>()), [], []);

    /// <summary>
    /// Cartão agregado: o tom mais grave das contas, o próximo passo e o botão da conta mais grave e o resumo por contagem. Sem conta, o checklist do cartão
    /// leva as anotações "sem conta" (<paramref name="orphanNotes"/>).
    /// </summary>
    public static IntegrationStatus Status(IReadOnlyList<InterAccountFacts> accounts, ProductionReleaseSnapshot? release, DateTimeOffset now, bool simulated,
        DateTimeOffset? window = null, DateOnly? today = null, IReadOnlyDictionary<string, DateOnly>? orphanNotes = null)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var day = today ?? DateOnly.FromDateTime(BusinessTime.ToBusiness(now).DateTime);
        if (accounts.Count == 0)
        {
            var outside = InterOutsideSteps.Evaluate(orphanNotes ?? new Dictionary<string, DateOnly>(), connected: false, day);
            var done = new Dictionary<string, bool?>(outside.Done) { ["account"] = false };
            var steps = IntegrationCatalog.Steps(IntegrationCatalog.Inter, done, outside.DoneOn, outside.Waits);
            var wait = outside.Waits.GetValueOrDefault(IntegrationCatalog.InterBankApproval);
            var next = wait is null
                ? "Cadastre a conta do Banco Inter (banco 077) em Financeiro → Contas."
                : WaitText(wait) + " Enquanto espera, cadastre a conta do Banco Inter (banco 077) em Financeiro → Contas.";
            IReadOnlyList<IntegrationStall> stalls = wait is { Overdue: true } ? [WaitStall(wait, "Banco Inter")] : [];
            return new IntegrationStatus(IntegrationCatalog.Inter, wait is { Overdue: true } ? IntegrationTone.Warning : IntegrationTone.NotStarted, "Sem conta do Inter", next, null,
                new IntegrationAction("Cadastrar conta", "/app/financeiro/contas"), steps, [], stalls);
        }

        var evaluated = accounts.Select(a => Evaluate(a, release, now, simulated, window ?? now, day)).ToList();
        var worst = evaluated.OrderBy(e => (int)e.Item.Tone).First();
        var tone = IntegrationOverviewRules.Worst(evaluated.Select(e => e.Item.Tone));
        var multiple = accounts.Count > 1;
        var nextStep = multiple ? worst.Item.Name + ": " + worst.Next : worst.Next;
        var fileNextStep = worst.FileNext is { } fixedText ? (multiple ? worst.Item.Name + ": " + fixedText : fixedText) : null;
        return new IntegrationStatus(IntegrationCatalog.Inter, tone, worst.Item.Label, nextStep, Summary(evaluated.Select(e => e.Kind).ToList()), worst.Action,
            multiple ? [] : worst.Item.Steps, [.. evaluated.Select(e => e.Item)], [.. evaluated.SelectMany(e => e.Stalls)], fileNextStep);
    }

    /// <summary>"Pedido ao Inter há N dias úteis; o Inter informa até 30." (ITG-03 CA 3), com o prazo vencido dito com todas as letras.</summary>
    public static string WaitText(IntegrationStepWait wait)
    {
        ArgumentNullException.ThrowIfNull(wait);
        var days = wait.BusinessDays == 1 ? "1 dia útil" : wait.BusinessDays.ToString(CultureInfo.InvariantCulture) + " dias úteis";
        var limit = wait.Limit.ToString(CultureInfo.InvariantCulture);
        return wait.Overdue
            ? "Pedido ao Inter há " + days + ", e o Inter informa até " + limit + ". Cobre o gerente do Inter com o texto pronto dos Passos."
            : "Pedido ao Inter há " + days + "; o Inter informa até " + limit + "." + (wait.Chase ? " Já vale cobrar o gerente: o texto pronto está nos Passos." : string.Empty);
    }

    private static IntegrationStall WaitStall(IntegrationStepWait wait, string name) =>
        new(BankWaitingStall, "Pedido ao Inter sem resposta: " + name, WaitText(wait), CentralLink);

    /// <summary>"2 contas · 1 vencendo · 1 sem conexão" (decisão 6).</summary>
    public static string Summary(IReadOnlyList<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var parts = new List<string> { kinds.Count == 1 ? "1 conta" : kinds.Count.ToString(CultureInfo.InvariantCulture) + " contas" };
        void Add(string kind, string one, string many)
        {
            var count = kinds.Count(k => k == kind);
            if (count > 0)
            {
                parts.Add(count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many));
            }
        }

        Add(Kinds.Expired, "vencida", "vencidas");
        Add(Kinds.Expiring, "vencendo", "vencendo");
        Add(Kinds.Blocked, "com pendência", "com pendência");
        Add(Kinds.NotConnected, "sem conexão", "sem conexão");
        return string.Join(" · ", parts);
    }

    private static class Kinds
    {
        public const string Ok = "ok";
        public const string Expired = "expired";
        public const string Expiring = "expiring";
        public const string Blocked = "blocked";
        public const string NotConnected = "not_connected";
        public const string Waiting = "waiting";
    }

    private sealed record Evaluation(IntegrationItem Item, string Next, IntegrationAction? Action, IReadOnlyList<IntegrationStall> Stalls, string Kind, string? FileNext = null);

    /// <summary>
    /// Dados da conta funcionando (ITG-03 CA 7): validade do certificado, último aviso do Inter e último extrato buscado no banco (a conferência diária). Só
    /// com a conta ligada em Produção; o que ainda não aconteceu não aparece.
    /// </summary>
    private static List<IntegrationFact> Facts(InterAccountFacts a)
    {
        var facts = new List<IntegrationFact>();
        if (!a.Connected || a.Environment != BankEnvironment.Production)
        {
            return facts;
        }

        if (a.CertificateNotAfter is { } notAfter)
        {
            facts.Add(new IntegrationFact("certificate_not_after", "Certificado válido até", notAfter));
        }

        if (a.LastNoticeAt is { } notice)
        {
            facts.Add(new IntegrationFact("last_notice", "Último aviso de pagamento", notice));
        }

        if (a.LastStatementAt is { } statement)
        {
            facts.Add(new IntegrationFact("last_statement", "Última conferência do extrato", statement));
        }

        return facts;
    }

    private static Evaluation Evaluate(InterAccountFacts a, ProductionReleaseSnapshot? release, DateTimeOffset now, bool simulated, DateTimeOffset window, DateOnly today)
    {
        var link = Base + "/" + a.AccountId.ToString();
        var production = a.Environment == BankEnvironment.Production;
        var released = simulated ? (bool?)null : release is not null && ProductionReleaseStateCodes.IsReleased(release.State);
        var outside = InterOutsideSteps.Evaluate(a.Notes ?? new Dictionary<string, DateOnly>(), a.Connected, today);
        var done = new Dictionary<string, bool?>(outside.Done)
        {
            ["account"] = true,
            ["credentials"] = a.Connected,
            ["test"] = a.Connected && a.LastTest == BankTestOutcome.Ok,
            ["release"] = a.Environment == BankEnvironment.Simulated ? null : released,
            ["payment_notice"] = a.NoticeActive,
            ["billing_reviewed"] = a.BillingReviewed,
            ["first_slip"] = a.FirstSlipIssued && production,
        };
        var steps = IntegrationCatalog.Steps(IntegrationCatalog.Inter, done, outside.DoneOn, outside.Waits);
        var facts = Facts(a);
        // Revisão de segurança da ITG-06 (M1): fileNext é o texto fixo do PDF quando next traz o motivo livre da recusa ou da suspensão.
        Evaluation Make(IntegrationTone tone, string label, string next, IntegrationAction? action, string kind, IntegrationStall? stall = null, string? fileNext = null) =>
            new(new IntegrationItem(a.Name, tone, label, next, link, steps, a.AccountId, facts, fileNext), next, action, stall is null ? [] : [stall], kind, fileNext);

        if (!a.Connected)
        {
            var configure = new IntegrationAction("Configurar", link);
            if (done[IntegrationCatalog.InterBankApproval] == true)
            {
                return Make(IntegrationTone.NotStarted, "Aprovada no Inter", "Baixe o certificado e as chaves no Internet Banking e salve a credencial nesta conta.",
                    configure, Kinds.NotConnected);
            }

            if (outside.Waits.GetValueOrDefault(IntegrationCatalog.InterBankApproval) is { } wait)
            {
                return wait.Overdue
                    ? Make(IntegrationTone.Warning, "Inter sem resposta", WaitText(wait), null, Kinds.Blocked, WaitStall(wait, a.Name))
                    : Make(IntegrationTone.Info, "Aguardando o Inter", WaitText(wait), null, Kinds.Waiting);
            }

            return Make(IntegrationTone.NotStarted, "Não conectada", "Peça a integração no Internet Banking do Inter e salve a credencial e o certificado.",
                configure, Kinds.NotConnected);
        }

        if (a.Environment == BankEnvironment.Simulated)
        {
            return Make(IntegrationTone.Ok, "Simulado", "Banco simulado da empresa de teste: nenhum boleto é cobrança real.", null, Kinds.Ok);
        }

        if (a.CertificateNotAfter is { } notAfter)
        {
            var days = (int)Math.Floor((notAfter - now).TotalDays);
            var rotate = new IntegrationAction("Trocar credenciais", link + "?acao=trocar");
            if (notAfter <= now)
            {
                var why = "O certificado do Inter venceu: boleto, aviso e extrato param até trocar as credenciais.";
                return Make(IntegrationTone.Critical, "Certificado vencido", why, rotate, Kinds.Expired, new IntegrationStall("inter_certificate", "Certificado do Inter vencido: " + a.Name, why, link + "?acao=trocar"));
            }

            if (days <= IntegrationCatalog.ExpiringDays)
            {
                var why = "O certificado do Inter " + IntegrationOverviewRules.ExpiryText(days) + ". Gere o novo no Internet Banking e troque as credenciais.";
                return Make(IntegrationTone.Warning, "Certificado " + IntegrationOverviewRules.ExpiryText(days), why, rotate, Kinds.Expiring,
                    new IntegrationStall("inter_certificate", "Certificado do Inter vencendo: " + a.Name, why, link + "?acao=trocar"));
            }
        }

        if (a.LastTest is null)
        {
            return Make(IntegrationTone.Warning, "Aguardando o teste", "Teste a conexão com o Inter.", new IntegrationAction("Testar conexão", link), Kinds.Waiting);
        }

        if (a.LastTest != BankTestOutcome.Ok)
        {
            return Make(IntegrationTone.Critical, "Recusada no teste", "O Inter recusou o último teste. Confira a credencial e os escopos e teste de novo.",
                new IntegrationAction("Testar conexão", link), Kinds.Blocked);
        }

        if (!production)
        {
            return Make(IntegrationTone.Info, "Sandbox", "Sandbox é só teste: nenhum boleto é cobrança real. Troque para Produção com a credencial de produção.",
                new IntegrationAction("Trocar credenciais", link + "?acao=trocar"), Kinds.Waiting);
        }

        switch (release?.State)
        {
            case ProductionReleaseStateCodes.Refused:
            {
                var why = "O BemAqui recusou a liberação da cobrança real" + (release.Reason is { Length: > 0 } r ? ": " + r : ".") + " Corrija e peça de novo.";
                return Make(IntegrationTone.Critical, "Liberação recusada", why, new IntegrationAction("Pedir de novo", link, OwnerOnly: true, RequestsRelease: true), Kinds.Blocked,
                    new IntegrationStall("bank_release_refused", "Liberação da cobrança real recusada", why, link), IntegrationFileText.Refused);
            }

            case ProductionReleaseStateCodes.Suspended:
            {
                var why = "O BemAqui suspendeu a cobrança real" + (release.Reason is { Length: > 0 } r ? ": " + r : ".") + " Boleto, aviso e extrato estão parados.";
                return Make(IntegrationTone.Critical, "Liberação suspensa", why, new IntegrationAction("Ver a liberação", link), Kinds.Blocked,
                    new IntegrationStall("bank_release_suspended", "Cobrança real suspensa", why, link), IntegrationFileText.Suspended);
            }

            case ProductionReleaseStateCodes.Pending:
                return Make(IntegrationTone.Info, "Liberação pedida", "Aguardando o BemAqui conferir o pedido de liberação da cobrança real.", null, Kinds.Waiting);

            case null or ProductionReleaseStateCodes.NotReleased:
                return Make(IntegrationTone.Info, "Aguardando liberação", "Peça ao BemAqui a liberação da cobrança real.",
                    new IntegrationAction("Pedir liberação", link, OwnerOnly: true, RequestsRelease: true), Kinds.Waiting);
        }

        if (!a.NoticeActive)
        {
            return Make(IntegrationTone.Warning, "Aviso de pagamento desligado", "Ative o aviso de pagamento para a baixa do boleto ser automática.",
                new IntegrationAction("Ativar aviso", link), Kinds.Blocked);
        }

        if (a.NoticeSince < window && (a.LastNoticeAt is null || a.LastNoticeAt < window) && a.SlipIssuedInWindow)
        {
            var why = "Nenhum aviso do Inter em " + IntegrationCatalog.SilentBusinessDays.ToString(CultureInfo.InvariantCulture)
                + " dias úteis, com boleto emitido no período. Confira o aviso de pagamento.";
            return Make(IntegrationTone.Warning, "Aviso sem chegar", why, new IntegrationAction("Conferir aviso", link), Kinds.Blocked,
                new IntegrationStall("bank_notice_silent", "Aviso de pagamento sem chegar: " + a.Name, why, link));
        }

        return Make(IntegrationTone.Ok, "Funcionando", "Cobrança real e aviso de pagamento funcionando.", null, Kinds.Ok);
    }
}
