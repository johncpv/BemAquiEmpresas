using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.Platform.Domain;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Como o item é conferido (plano §8, coluna "Conferido por").</summary>
public enum PartnerChecklistKind
{
    /// <summary>Pelo sistema, pelos registros da empresa de teste.</summary>
    Automatic,

    /// <summary>Sistema + teste guiado: a parte do sistema e a marca do super admin.</summary>
    Guided,

    /// <summary>Declaração do parceiro ou conferência da plataforma: só a marca do super admin.</summary>
    Manual,
}

/// <summary>Situação do item (INT-17 CA 1): Cumprido, Pendente, Manual (falta a marca do super admin) ou Não se aplica.</summary>
public enum PartnerChecklistState
{
    Fulfilled,
    Pending,
    Manual,
    NotApplicable,
}

/// <summary>Uma evidência do item: quando e a chamada ou o registro que prova.</summary>
public sealed record PartnerChecklistEvidence(DateTimeOffset At, string Text);

/// <summary>A marca do super admin num item manual (CA 3).</summary>
public sealed record PartnerChecklistMarkView(DateTimeOffset At, string? By, string Note);

/// <summary>Item do checklist na tela (CA 1): o que falta vem em <paramref name="Missing"/>.</summary>
public sealed record PartnerChecklistItem(
    string Code, string Title, string CheckedBy, string Kind, string State, IReadOnlyList<PartnerChecklistEvidence> Evidence, IReadOnlyList<string> Missing,
    PartnerChecklistMarkView? Mark, bool CanMark);

/// <summary>Empresa de teste lida (ou não, quando fora do ar) para montar a evidência.</summary>
public sealed record PartnerChecklistSandbox(string Key, string Name, bool Read);

/// <summary>
/// Aba Homologação (INT-17): os itens do plano §8 com a evidência, as empresas de teste lidas e se dá para promover. <paramref name="PromoteBlockedReason"/> é o
/// motivo do botão "Promover a Homologado" desabilitado (CA 4).
/// </summary>
public sealed record PartnerAppChecklistView(
    string ClientId, string Status, int WindowDays, DateTimeOffset CheckedAt, IReadOnlyList<PartnerChecklistSandbox> Sandboxes, IReadOnlyList<PartnerChecklistItem> Items,
    int Pending, bool CanPromote, string? PromoteBlockedReason, uint Version);

public sealed record PartnerChecklistMarkRequest(string? Note);

/// <summary>O que um item automático pede: o fato, o texto do passo quando falta e os escopos que tornam o passo exigível (nenhum = sempre).</summary>
public sealed record PartnerChecklistRequirement(string Evidence, string Step, IReadOnlyList<string> AnyScope, bool NeedsWebhook = false);

/// <summary>Definição de um item do plano §8.</summary>
public sealed record PartnerChecklistDefinition(string Code, string Title, string CheckedBy, PartnerChecklistKind Kind, IReadOnlyList<PartnerChecklistRequirement> Requirements);

/// <summary>
/// Regras puras do checklist de homologação v1 (INT-17, plano §8). Item automático vira Cumprido quando todos os fatos exigíveis estão na janela, sem ação humana
/// (CA 2); item manual é Manual até o super admin marcar (CA 3); o guiado pede as duas partes. Passo cujo escopo o aplicativo não tem não é exigido; item sem
/// nenhum passo exigível é "Não se aplica". Promover só com tudo Cumprido ou Não se aplica (CA 4).
/// </summary>
public static class PartnerAppChecklist
{
    /// <summary>Janela da evidência: a mesma retenção dos tokens, da idempotência e das recusas (30 dias).</summary>
    public const int WindowDays = 30;

    /// <summary>Item 10: "nos últimos 7 dias de teste".</summary>
    public const int PersonalDataDays = 7;

    public const string PersonalDataItem = "10";
    public const string RateLimitItem = "9";

    /// <summary>Motivo de empresa de teste não lida (M4 da revisão): pendência do item 10 e bloqueio da promoção.</summary>
    public static string UnreadReason(string sandboxName) => "A empresa de teste " + sandboxName + " não foi lida; tente de novo.";
    public const string SubscriptionUsageItem = "7";
    public const string SubscriptionUsageScope = "subscriptions.edit";

    private static readonly string[] Parties = ["parties.create", "parties.edit"];
    private static readonly string[] Contracts = ["projects.register_external"];
    private static readonly string[] FinanceWrite = ["finance.create", "finance.edit"];
    private static readonly string[] FinanceEdit = ["finance.edit"];
    private static readonly string[] FinanceCreate = ["finance.create"];
    private static readonly string[] AnyWrite = ["parties.create", "parties.edit", "projects.register_external", "finance.create", "finance.edit", "subscriptions.edit"];

    public static readonly IReadOnlyList<PartnerChecklistDefinition> Items =
    [
        new("1", "Conectou e desconectou, e tratou app.disconnected", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.ConnectionRevoked, "Desconectar o aplicativo na empresa de teste", []),
            new(PartnerEvidenceCodes.DisconnectedDelivered, "Receber o aviso app.disconnected (resposta 2xx)", [], NeedsWebhook: true),
        ]),
        new("2", "Renovou o token e sobreviveu a um 401", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.TokenRefreshedAfterExpiry, "Renovar o token (refresh_token) depois de o token de acesso vencer", []),
        ]),
        new("3", "Reenviou a mesma escrita com a mesma Idempotency-Key sem duplicar", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.IdempotencyReplayed, "Reenviar uma escrita com a mesma Idempotency-Key e o mesmo corpo", AnyWrite),
        ]),
        new("4", "Enviou cliente, contrato e título, e alterou e cancelou um título", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.PartySent, "Enviar um cliente (PUT /parties)", Parties),
            new(PartnerEvidenceCodes.ContractSent, "Enviar um contrato (PUT /contracts)", Contracts),
            new(PartnerEvidenceCodes.ReceivableSent, "Enviar um título (PUT /receivables)", FinanceWrite),
            new(PartnerEvidenceCodes.ReceivableAltered, "Alterar um título já enviado", FinanceWrite),
            new(PartnerEvidenceCodes.ReceivableCancelled, "Cancelar um título (POST /receivables/{externalId}/cancel)", FinanceEdit),
            new(PartnerEvidenceCodes.ReceivablePendingApproval, "Tratar uma baixa acima do teto (202 pending_approval; reler em GET /pending-operations/{id})", FinanceEdit),
        ]),
        new("5", "Enviou lote de liquidação, reenviou um corrigido e usou ajuste", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.BatchSent, "Enviar um lote de liquidação", FinanceCreate),
            new(PartnerEvidenceCodes.BatchReplaced, "Reenviar o mesmo lote corrigido (mesmo externalId)", FinanceCreate),
            new(PartnerEvidenceCodes.BatchAdjustment, "Enviar uma linha do tipo ajuste", FinanceCreate),
        ]),
        new("6", "Teve um fechamento recusado, corrigiu e teve um aceito", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.ClosingRefused, "Ter um fechamento recusado", FinanceCreate),
            new(PartnerEvidenceCodes.ClosingAccepted, "Ter um fechamento aceito", FinanceCreate),
        ]),
        new(SubscriptionUsageItem, "Enviou uso de assinatura (se usar)", "Sistema", PartnerChecklistKind.Manual, []),
        new("8", "Validou a assinatura dos avisos e respondeu em até 10 s", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.WebhookDelivered, "Responder 2xx a um aviso em até 10 s (o aviso só conta com a assinatura conferida pelo aplicativo)", [],
                NeedsWebhook: true),
        ]),
        new("8b", "Releu avisos por GET /events depois de uma falha simulada, e não bloqueou cliente sem conferir o título", "Sistema + teste guiado",
            PartnerChecklistKind.Guided,
        [
            new(PartnerEvidenceCodes.WebhookFailed, "Ter uma entrega de aviso com falha (a falha simulada)", [], NeedsWebhook: true),
        ]),
        new("9", "Recebeu 429 e respeitou o Retry-After", "Sistema", PartnerChecklistKind.Automatic,
        [
            new(PartnerEvidenceCodes.RateLimited, "Receber um 429 do limite de chamadas", []),
            new(PartnerEvidenceCodes.RateLimitRespected, "Esperar o Retry-After antes de chamar de novo", []),
        ]),
        new(PersonalDataItem, "Nenhuma recusa por personal_data_not_allowed nos últimos 7 dias de teste", "Sistema", PartnerChecklistKind.Automatic, []),
        new("11", "Tem fila de envio: a operação dele não para com o ERP fora", "Declaração do parceiro + teste guiado", PartnerChecklistKind.Manual, []),
        new("12", "Termo de parceiro e contato de segurança", "Plataforma", PartnerChecklistKind.Manual, []),
    ];

    public static PartnerChecklistDefinition? Find(string? code) => Items.FirstOrDefault(i => string.Equals(i.Code, code, StringComparison.Ordinal));

    /// <summary>O tipo efetivo do item para este aplicativo: o 7 é Manual só com <c>subscriptions.edit</c> (até a rota de uso existir), senão não se aplica.</summary>
    public static bool IsApplicable(PartnerChecklistDefinition item, IReadOnlyCollection<string> scopes)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(scopes);
        return item.Code != SubscriptionUsageItem || scopes.Contains(SubscriptionUsageScope);
    }

    /// <summary>Marcar só vale para item manual ou guiado aplicável, com o aplicativo Em teste ou Em homologação.</summary>
    public static bool CanMark(PartnerChecklistDefinition item, PartnerAppStatus status, IReadOnlyCollection<string> scopes) =>
        item.Kind != PartnerChecklistKind.Automatic && IsApplicable(item, scopes) && status is PartnerAppStatus.Testing or PartnerAppStatus.Certifying;

    /// <summary>Monta os itens (pura). <paramref name="facts"/> já é o mais recente por código, de todas as empresas de teste.</summary>
    public static IReadOnlyList<PartnerChecklistItem> Evaluate(PartnerAppStatus status, IReadOnlyCollection<string> scopes, bool hasWebhook,
        IReadOnlyList<PartnerEvidence> facts, IReadOnlyDictionary<string, PartnerChecklistMarkView> marks, DateTimeOffset now,
        IReadOnlyList<string>? unreadSandboxes = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(marks);
        var byCode = facts.GroupBy(f => f.Code).ToDictionary(g => g.Key, g => g.MaxBy(f => f.At)!, StringComparer.Ordinal);
        var result = new List<PartnerChecklistItem>();
        foreach (var item in Items)
        {
            var mark = marks.GetValueOrDefault(item.Code);
            var canMark = CanMark(item, status, scopes);
            if (!IsApplicable(item, scopes))
            {
                result.Add(Row(item, PartnerChecklistState.NotApplicable, [], ["O aplicativo não tem o escopo de uso de assinatura."], null, false));
                continue;
            }

            if (item.Code == PersonalDataItem)
            {
                result.Add(PersonalData(item, byCode, now, unreadSandboxes ?? []));
                continue;
            }

            var evidence = new List<PartnerChecklistEvidence>();
            var missing = new List<string>();
            var required = item.Requirements.Where(r => (!r.NeedsWebhook || hasWebhook) && (r.AnyScope.Count == 0 || r.AnyScope.Any(scopes.Contains))).ToList();
            foreach (var requirement in required)
            {
                if (byCode.TryGetValue(requirement.Evidence, out var fact))
                {
                    evidence.Add(new PartnerChecklistEvidence(fact.At, fact.Detail));
                }
                else
                {
                    missing.Add(requirement.Step);
                }
            }

            if (item.Code == RateLimitItem)
            {
                // M1 da revisão: um 429 antes do Retry-After (em qualquer empresa de teste) ou a leitura cortada deixam o item pendente, com o motivo.
                foreach (var blocker in new[] { PartnerEvidenceCodes.RateLimitViolated, PartnerEvidenceCodes.RateLimitUnchecked })
                {
                    if (byCode.TryGetValue(blocker, out var fact))
                    {
                        evidence.Add(new PartnerChecklistEvidence(fact.At, fact.Detail));
                        missing.Add(blocker == PartnerEvidenceCodes.RateLimitViolated
                            ? "O aplicativo chamou de novo antes do Retry-After (em " + fact.At.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                              + " UTC); sem nova violação na janela de " + WindowDays.ToString(CultureInfo.InvariantCulture) + " dias o item é cumprido"
                            : "Respostas 429 demais na janela para conferir o Retry-After; diminua o laço e tente de novo");
                    }
                }
            }

            var state = item.Kind switch
            {
                not PartnerChecklistKind.Manual when item.Requirements.Count > 0 && required.Count == 0 => PartnerChecklistState.NotApplicable,
                PartnerChecklistKind.Automatic => missing.Count == 0 ? PartnerChecklistState.Fulfilled : PartnerChecklistState.Pending,
                PartnerChecklistKind.Guided when missing.Count > 0 => PartnerChecklistState.Pending,
                _ => mark is null ? PartnerChecklistState.Manual : PartnerChecklistState.Fulfilled,
            };
            if (state == PartnerChecklistState.NotApplicable)
            {
                missing = ["O aplicativo não tem os escopos que este item confere."];
            }
            else if (item.Kind != PartnerChecklistKind.Automatic && mark is null)
            {
                missing.Add("Marcar como conferido, com a observação do que foi visto");
            }

            result.Add(Row(item, state, evidence.OrderByDescending(e => e.At).ToList(), missing, item.Kind == PartnerChecklistKind.Automatic ? null : mark,
                canMark && state != PartnerChecklistState.NotApplicable));
        }

        return result;
    }

    /// <summary>Item 10 (pura): alguma atividade nos últimos 7 dias e nenhuma recusa por dado pessoal nesse período.</summary>
    private static PartnerChecklistItem PersonalData(PartnerChecklistDefinition item, Dictionary<string, PartnerEvidence> byCode, DateTimeOffset now,
        IReadOnlyList<string> unreadSandboxes)
    {
        var since = now.AddDays(-PersonalDataDays);
        if (unreadSandboxes.Count > 0)
        {
            // M4 da revisão: sem ler todas as empresas de teste, não dá para dizer que não houve recusa.
            return Row(item, PartnerChecklistState.Pending, [], [UnreadReason(unreadSandboxes[0])], null, false);
        }

        if (byCode.TryGetValue(PartnerEvidenceCodes.RefusalsCapped, out var capped) && capped.At >= since)
        {
            // M2 da revisão: com o teto de recusas atingido, recusas deixaram de ser gravadas; não se decide sobre o que não ficou registrado.
            return Row(item, PartnerChecklistState.Pending, [new PartnerChecklistEvidence(capped.At, capped.Detail)],
                ["O teto diário de recusas foi atingido em " + capped.At.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                 + "; algumas recusas não foram gravadas. Fique 7 dias sem atingir o teto"], null, false);
        }

        if (byCode.TryGetValue(PartnerEvidenceCodes.PersonalDataRefused, out var refused) && refused.At >= since)
        {
            return Row(item, PartnerChecklistState.Pending, [new PartnerChecklistEvidence(refused.At, refused.Detail + " → personal_data_not_allowed")],
                ["Ficar 7 dias de teste sem recusa por dado pessoal (a última foi em " + refused.At.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ")"], null, false);
        }

        var activity = byCode.Values.Where(f => f.Code != PartnerEvidenceCodes.PersonalDataRefused && f.At >= since).MaxBy(f => f.At);
        return activity is null
            ? Row(item, PartnerChecklistState.Pending, [], ["Usar a API na empresa de teste nos últimos 7 dias"], null, false)
            : Row(item, PartnerChecklistState.Fulfilled, [new PartnerChecklistEvidence(activity.At, "Sem recusa por dado pessoal; última atividade: " + activity.Detail)], [], null,
                false);
    }

    private static PartnerChecklistItem Row(PartnerChecklistDefinition item, PartnerChecklistState state, IReadOnlyList<PartnerChecklistEvidence> evidence,
        IReadOnlyList<string> missing, PartnerChecklistMarkView? mark, bool canMark) =>
        new(item.Code, item.Title, item.CheckedBy, item.Kind.ToString(), state.ToString(), evidence, missing, mark, canMark);

    /// <summary>Promover só Em homologação e com tudo Cumprido ou Não se aplica (CA 4). Devolve o motivo do bloqueio, ou null.</summary>
    public static string? PromoteBlocked(PartnerAppStatus status, IReadOnlyList<PartnerChecklistItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (status != PartnerAppStatus.Certifying)
        {
            return "Só aplicativo Em homologação é promovido a Homologado.";
        }

        var pending = items.Where(i => i.State is not (nameof(PartnerChecklistState.Fulfilled) or nameof(PartnerChecklistState.NotApplicable))).Select(i => i.Code).ToList();
        return pending.Count switch
        {
            0 => null,
            1 => "Falta cumprir o item " + pending[0] + " do checklist.",
            _ => "Falta cumprir os itens " + string.Join(", ", pending.Take(pending.Count - 1)) + " e " + pending[^1] + " do checklist.",
        };
    }

    /// <summary>Foto do checklist para a auditoria da promoção: código, situação e a evidência mais recente, sem texto livre além da observação do item manual.</summary>
    public static object Snapshot(IReadOnlyList<PartnerChecklistItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(i => new { item = i.Code, state = i.State, evidence = i.Evidence.Count > 0 ? i.Evidence[0].At : (DateTimeOffset?)null, markedAt = i.Mark?.At, markedBy = i.Mark?.By }).ToList();
    }
}
