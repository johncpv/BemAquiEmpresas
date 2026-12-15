using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Receita pelo título (FIN-08 CA 3 e 5, ADR 0028 §4), o "provisório" de antes das notas reais: os recebíveis não cancelados, não
/// previstos e fora da implantação, pelo valor, na conta do título, na data de emissão. O sinal (marco com gatilho Assinatura),
/// com o parâmetro <see cref="DreParametersService.DownPaymentAsAdvance"/> ligado (padrão da D4), fica em "Adiantamentos de
/// clientes" e entra na receita no primeiro romaneio expedido do projeto ou, sem romaneio, junto com o título do marco seguinte.
/// Agregação no banco por conta, projeto e dia; consultas do EF com parâmetros.
/// </summary>
public sealed class TitleRevenueRecognition(IFinanceDb db, DreParametersService parameters, IProjectShipments shipments) : IRevenueRecognition
{
    /// <summary>Origens cuja receita entra pelo próprio título (MKT-00l0).</summary>
    private static readonly DocumentOrigin[] ByTitle = ReceivableOriginTraits.OriginsWhere(t => t.RevenueByTitle);

    public RevenueBasis Basis => RevenueBasis.Title;

    public async Task<RevenueRecognitionResult> RecognizeAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? projectIds, CancellationToken cancellationToken = default)
    {
        var advance = await parameters.DownPaymentAsAdvanceAsync(cancellationToken);
        var query = Included(advance, projectIds).Where(r => r.IssueDate >= from && r.IssueDate <= to);
        var grouped = await query.GroupBy(r => new { r.AccountId, r.ProjectId, r.IssueDate, r.CostCenterId })
            .Select(g => new { g.Key.AccountId, g.Key.ProjectId, g.Key.IssueDate, g.Key.CostCenterId, Sum = g.Sum(r => r.Amount) }).ToListAsync(cancellationToken);
        var amounts = grouped.Select(g => new RevenueAmount(g.AccountId, g.ProjectId, g.IssueDate, g.Sum, g.CostCenterId)).ToList();
        if (projectIds is null)
        {
            amounts.AddRange((await SubscriptionTitlesAsync(null, from, to, cancellationToken)).GroupBy(t => new { t.AccountId, t.Competence, t.CostCenterId })
                .Select(g => new RevenueAmount(g.Key.AccountId, null, g.Key.Competence, g.Sum(t => t.Amount), g.Key.CostCenterId)));
        }

        // INT-08a CA 8: o título do aplicativo entra pelas partes (conta e centro do mapa), no mês da competência; o repasse a terceiros fica na conta Fora da DRE.
        amounts.AddRange((await PartnerTitlesAsync(null, projectIds, from, to, cancellationToken)).GroupBy(t => new { t.AccountId, t.ProjectId, t.Competence, t.CostCenterId })
            .Select(g => new RevenueAmount(g.Key.AccountId, g.Key.ProjectId, g.Key.Competence, g.Sum(t => t.Amount), g.Key.CostCenterId)));

        var advances = advance ? await DownPaymentsAsync(to, projectIds, cancellationToken) : [];
        amounts.AddRange(advances.Where(a => a.RecognizedOn is { } on && on >= from && on <= to).Select(a => new RevenueAmount(a.AccountId, a.ProjectId, a.RecognizedOn!.Value, a.Amount, a.CostCenterId)));
        return new RevenueRecognitionResult(amounts, advances.Where(a => a.RecognizedOn is null || a.RecognizedOn >= from).ToList());
    }

    public async Task<IReadOnlyList<RevenueDocument>> DocumentsAsync(IReadOnlyCollection<Guid> accountIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        var advance = await parameters.DownPaymentAsAdvanceAsync(cancellationToken);
        var ids = accountIds.ToList();
        var titles = await Included(advance, null).Where(r => ids.Contains(r.AccountId) && r.IssueDate >= from && r.IssueDate <= to)
            .Select(r => new { r.Id, r.Number, r.PartyId, r.AccountId, r.ProjectId, r.IssueDate, r.Amount, r.CostCenterId }).ToListAsync(cancellationToken);
        var documents = titles.Select(r => new RevenueDocument("Receivable", r.Id, r.Number, r.PartyId, r.AccountId, r.ProjectId, r.IssueDate, r.Amount, null, Link(r.Id), r.CostCenterId)).ToList();
        documents.AddRange((await SubscriptionTitlesAsync(ids, from, to, cancellationToken))
            .Select(t => new RevenueDocument("Receivable", t.Id, t.Number, t.PartyId, t.AccountId, null, t.Competence, t.Amount, "Mensalidade reconhecida na competência", Link(t.Id), t.CostCenterId)));
        documents.AddRange((await PartnerTitlesAsync(ids, null, from, to, cancellationToken))
            .Select(t => new RevenueDocument("Receivable", t.Id, t.Number, t.PartyId, t.AccountId, t.ProjectId, t.Competence, t.Amount, PartnerNote(t.Nature), Link(t.Id), t.CostCenterId)));
        if (advance)
        {
            documents.AddRange((await DownPaymentsAsync(to, null, cancellationToken))
                .Where(a => ids.Contains(a.AccountId) && a.RecognizedOn is { } on && on >= from && on <= to)
                .Select(a => new RevenueDocument("DownPayment", a.ReceivableId, a.Number, a.PartyId, a.AccountId, a.ProjectId, a.RecognizedOn!.Value, a.Amount, a.Note, Link(a.ReceivableId), a.CostCenterId)));
        }

        return documents;
    }

    private static string Link(Guid id) => "/app/financeiro/receber/" + id;

    /// <summary>Recebíveis que entram (CA 3); com o sinal como adiantamento, o sinal sai daqui e vai para <see cref="DownPaymentsAsync"/>.</summary>
    private IQueryable<Receivable> Included(bool advance, IReadOnlyCollection<Guid>? projectIds)
    {
        // VND-01: o recebível de venda vale o líquido da adquirente; a receita das vendas entra pelo ISalesRevenue (SalesRevenueSource), sem contar duas vezes.
        // VND-02a CA 23: o pedido entra pela venda. REC-01b CA 12: a mensalidade entra no mês da competência (SubscriptionTitlesAsync). INT-08a CA 8: o título do
        // aplicativo entra pelas partes do mapa (PartnerTitlesAsync). A implantação fica fora (FIN-00). Quem entra pelo título: a tabela de características (MKT-00l0).
        var query = db.Receivables.AsNoTracking().Where(r => !DreRules.ExcludedReceivableStatuses.Contains(r.Status) && ByTitle.Contains(r.Origin));
        if (projectIds is not null)
        {
            var projects = projectIds.ToList();
            query = query.Where(r => r.ProjectId != null && projects.Contains(r.ProjectId.Value));
        }

        return advance ? query.Where(r => !(r.Origin == DocumentOrigin.Contract && r.TriggerEvent == TriggerEvent.Signature)) : query;
    }

    /// <summary>
    /// Mensalidades das assinaturas (REC-01b CA 12): reconhecidas no mês da competência (dia 1), não na emissão, que sai até <c>lead_days</c> antes; sem
    /// projeto. Decisão do maintainer, a confirmar com a contadora.
    /// </summary>
    private async Task<List<SubscriptionTitle>> SubscriptionTitlesAsync(IReadOnlyCollection<Guid>? accountIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accounts = accountIds?.ToList();
        return await db.Receivables.AsNoTracking()
            .Where(r => r.Origin == DocumentOrigin.Subscription && !DreRules.ExcludedReceivableStatuses.Contains(r.Status) && (accounts == null || accounts.Contains(r.AccountId)))
            .Join(db.SubscriptionInvoices.AsNoTracking().Where(i => i.Competence >= from && i.Competence <= to), r => r.OriginId, i => (Guid?)i.Id,
                (r, i) => new SubscriptionTitle(r.Id, r.Number, r.PartyId, r.AccountId, i.Competence, r.Amount, r.CostCenterId))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Títulos dos aplicativos parceiros (INT-08a CA 1b e 8): cada parte vigente (a da versão atual do título) na conta e no centro do mapa, no mês da competência (dia 1).
    /// A <c>receita_propria</c> vai para receita; o <c>repasse_terceiros</c>, para a conta Fora da DRE (o DRE não o conta como resultado).
    /// </summary>
    private async Task<List<PartnerTitle>> PartnerTitlesAsync(IReadOnlyCollection<Guid>? accountIds, IReadOnlyCollection<Guid>? projectIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accounts = accountIds?.ToList();
        var projects = projectIds?.ToList();
        return await (from part in db.PartnerReceivableParts.AsNoTracking()
                      join p in db.PartnerReceivables.AsNoTracking() on new { Id = part.PartnerReceivableId, part.Revision } equals new { p.Id, p.Revision }
                      join r in db.Receivables.AsNoTracking() on p.ReceivableId equals r.Id
                      where p.Competence >= @from && p.Competence <= to && !DreRules.ExcludedReceivableStatuses.Contains(r.Status)
                          && (accounts == null || accounts.Contains(part.AccountId)) && (projects == null || (r.ProjectId != null && projects.Contains(r.ProjectId.Value)))
                      select new PartnerTitle(r.Id, r.Number, r.PartyId, part.AccountId, r.ProjectId, p.Competence, part.Amount, part.CostCenterId, part.Nature)).ToListAsync(ct);
    }

    private static string PartnerNote(string nature) => nature == PartnerReceivablePart.PassThrough ? "Título do aplicativo: repasse a terceiros" : "Título do aplicativo: receita própria na competência";

    private sealed record PartnerTitle(Guid Id, string Number, Guid PartyId, Guid AccountId, Guid? ProjectId, DateOnly Competence, decimal Amount, Guid? CostCenterId, string Nature);

    private sealed record SubscriptionTitle(Guid Id, string Number, Guid PartyId, Guid AccountId, DateOnly Competence, decimal Amount, Guid? CostCenterId);

    /// <summary>Sinais emitidos até <paramref name="to"/>, com a data em que viram receita (CA 5, <see cref="DownPaymentRule"/>).</summary>
    private async Task<List<RevenueAdvance>> DownPaymentsAsync(DateOnly to, IReadOnlyCollection<Guid>? projectIds, CancellationToken ct)
    {
        var query = db.Receivables.AsNoTracking().Where(r => r.Origin == DocumentOrigin.Contract && r.TriggerEvent == TriggerEvent.Signature
            && !DreRules.ExcludedReceivableStatuses.Contains(r.Status) && r.IssueDate <= to);
        if (projectIds is not null)
        {
            var projects = projectIds.ToList();
            query = query.Where(r => r.ProjectId != null && projects.Contains(r.ProjectId.Value));
        }

        var downs = await query.Select(r => new { r.Id, r.Number, r.PartyId, r.AccountId, r.ProjectId, r.ContractId, r.IssueDate, r.Amount, r.CostCenterId }).ToListAsync(ct);
        if (downs.Count == 0)
        {
            return [];
        }

        var contractIds = downs.Where(d => d.ContractId != null).Select(d => d.ContractId!.Value).Distinct().ToList();
        // Marco seguinte: o primeiro título do contrato, depois do sinal, que já é documento (não previsto nem cancelado).
        var nexts = (await db.Receivables.AsNoTracking().Where(r => r.ContractId != null && contractIds.Contains(r.ContractId.Value) && r.Origin == DocumentOrigin.Contract
                    && r.TriggerEvent != TriggerEvent.Signature && !DreRules.ExcludedReceivableStatuses.Contains(r.Status))
                .Select(r => new { ContractId = r.ContractId!.Value, r.IssueDate, r.Description, r.CreatedAt, r.Number }).ToListAsync(ct))
            .GroupBy(r => r.ContractId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.CreatedAt).ThenBy(r => r.Number, StringComparer.Ordinal).First());
        var projectList = downs.Where(d => d.ProjectId != null).Select(d => d.ProjectId!.Value).Distinct().ToList();
        var shipped = projectList.Count == 0 ? new Dictionary<Guid, DateOnly>() : await shipments.FirstShippedOnAsync(projectList, ct);
        return downs.Select(d =>
        {
            var next = d.ContractId is { } c ? nexts.GetValueOrDefault(c) : null;
            var firstShipped = d.ProjectId is { } p && shipped.TryGetValue(p, out var on) ? on : (DateOnly?)null;
            var recognition = DownPaymentRule.Recognition(firstShipped, next?.IssueDate, next is null ? null : DownPaymentRule.MilestoneName(next.Description));
            // Nunca antes da emissão do próprio sinal.
            DateOnly? recognizedOn = recognition is { } r ? (r.On < d.IssueDate ? d.IssueDate : r.On) : null;
            return new RevenueAdvance(d.Id, d.Number, d.PartyId, d.AccountId, d.ProjectId, d.IssueDate, recognizedOn, d.Amount, recognition?.Note, RevenueBasis.Title, d.CostCenterId);
        }).ToList();
    }
}
