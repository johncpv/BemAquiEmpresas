using System.Text.Json;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.Inter;
using BemAqui.Finance.Application.Statements;
using BemAqui.Finance.Domain;
using BemAqui.Finance.Infrastructure.Inter;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Finance.Infrastructure.Simulated;

/// <summary>
/// <see cref="IBankBillingProvider"/> do pedido (INT-12b CA 2): numa empresa de teste, o <see cref="SimulatedBankBillingProvider"/>; em empresa real (ou sem
/// tenant), o do Inter, cujo cliente recusa tenant que não seja real. A decisão é pelo catálogo do tenant, nunca pelo que está gravado na integração.
/// </summary>
public sealed class BankBillingProviderRouter(TenantContextHolder tenant, IServiceProvider services) : IBankBillingProvider
{
    private IBankBillingProvider Current => tenant.Resolved is { UsesSimulators: true } // DEMO-02: demonstração no banco simulado (D5)
        ? services.GetRequiredService<SimulatedBankBillingProvider>()
        : services.GetRequiredService<InterBillingProvider>();

    public Task<BillingResult<string>> IssueAsync(BankIntegration integration, BillingIssueRequest request, CancellationToken cancellationToken = default) =>
        Current.IssueAsync(integration, request, cancellationToken);

    public Task<BillingResult<BankSlip>> GetAsync(BankIntegration integration, string requestId, CancellationToken cancellationToken = default) =>
        Current.GetAsync(integration, requestId, cancellationToken);

    public Task<BillingResult<BankSlip?>> FindByReferenceAsync(BankIntegration integration, string ourReference, DateOnly requestedOn, CancellationToken cancellationToken = default) =>
        Current.FindByReferenceAsync(integration, ourReference, requestedOn, cancellationToken);

    public Task<BillingResult<byte[]>> PdfAsync(BankIntegration integration, string requestId, CancellationToken cancellationToken = default) =>
        Current.PdfAsync(integration, requestId, cancellationToken);

    public Task<BillingResult<bool>> CancelAsync(BankIntegration integration, string requestId, BillingSlipCancelReason reason, CancellationToken cancellationToken = default) =>
        Current.CancelAsync(integration, requestId, reason, cancellationToken);

    public Task<BillingResult<bool>> RegisterWebhookAsync(BankIntegration integration, string url, CancellationToken cancellationToken = default) =>
        Current.RegisterWebhookAsync(integration, url, cancellationToken);

    public Task<BillingResult<IReadOnlyList<BankSlip>>> ListChangedAsync(BankIntegration integration, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        Current.ListChangedAsync(integration, from, to, cancellationToken);
}

/// <summary>
/// Banco simulado da empresa de teste (INT-12b CA 2, 3 e 5): implementação local, sem rede, com o estado em <c>finance.simulated_bank_slips</c>.
/// <see cref="SandboxGuard.Require"/> na primeira linha de cada operação e só aceita a integração Simulada. Valor terminado em ,91: o banco recusa a emissão;
/// ,92: indisponível. A emissão sai já "a receber", com a linha digitável inválida e o texto <c>SIMULADO-…</c> no lugar do Pix.
/// </summary>
public sealed class SimulatedBankBillingProvider(IFinanceDb db, TenantContextHolder tenant, IPdfRenderer renderer, PdfFrameFactory frames, TimeProvider clock)
    : IBankBillingProvider
{
    public const string RefusedMessage = "O banco simulado recusou a emissão (valor terminado em ,91).";
    public const string UnavailableMessage = "O banco simulado está indisponível (valor terminado em ,92). Tente de novo.";
    public const string NotFoundMessage = "Cobrança não encontrada no banco simulado.";

    public async Task<BillingResult<string>> IssueAsync(BankIntegration integration, BillingIssueRequest request, CancellationToken cancellationToken = default)
    {
        Require(integration);
        ArgumentNullException.ThrowIfNull(request);
        var cents = SimulatedBankRules.Cents(request.Terms.Amount);
        if (cents == SimulatedBankRules.RefuseCents)
        {
            return BillingResult<string>.Fail(new BillingFailure(BillingFailureKind.Rejected, RefusedMessage, BillingFailureActions.FixParty, 400));
        }

        if (cents == SimulatedBankRules.UnavailableCents)
        {
            return BillingResult<string>.Fail(new BillingFailure(BillingFailureKind.Unavailable, UnavailableMessage, BillingFailureActions.Retry, 503));
        }

        var existing = await db.SimulatedBankSlips.AsNoTracking()
            .FirstOrDefaultAsync(s => s.BankIntegrationId == integration.Id && s.OurReference == request.OurReference, cancellationToken);
        if (existing is not null)
        {
            return BillingResult<string>.Fail(new BillingFailure(BillingFailureKind.Duplicate, "O banco simulado já tem uma cobrança com este número.", BillingFailureActions.Retry, 409));
        }

        var now = clock.GetUtcNow();
        var requestId = SimulatedBankRules.NewRequestId();
        db.SimulatedBankSlips.Add(new SimulatedBankSlip
        {
            BankIntegrationId = integration.Id, BankAccountId = integration.BankAccountId, RequestId = requestId, OurReference = request.OurReference,
            OurNumber = "SIM" + requestId[^9..].ToUpperInvariant(), Amount = request.Terms.Amount, DueDate = request.Terms.DueDate, Status = SimulatedSlipStatus.Open,
            DigitableLine = SimulatedBankRules.DigitableLine(requestId, request.Terms.Amount, request.Terms.DueDate), PixText = SimulatedBankRules.PixText(requestId),
            RequestedOn = BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock), CreatedAt = now, UpdatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        return BillingResult<string>.Success(requestId);
    }

    public async Task<BillingResult<BankSlip>> GetAsync(BankIntegration integration, string requestId, CancellationToken cancellationToken = default)
    {
        Require(integration);
        var slip = await FindAsync(integration, requestId, cancellationToken);
        return slip is null
            ? BillingResult<BankSlip>.Fail(new BillingFailure(BillingFailureKind.Rejected, NotFoundMessage, BillingFailureActions.Retry, 404))
            : BillingResult<BankSlip>.Success(ToBankSlip(slip));
    }

    public async Task<BillingResult<BankSlip?>> FindByReferenceAsync(BankIntegration integration, string ourReference, DateOnly requestedOn, CancellationToken cancellationToken = default)
    {
        Require(integration);
        var slip = await db.SimulatedBankSlips.AsNoTracking()
            .FirstOrDefaultAsync(s => s.BankIntegrationId == integration.Id && s.OurReference == ourReference, cancellationToken);
        return BillingResult<BankSlip?>.Success(slip is null ? null : ToBankSlip(slip));
    }

    public async Task<BillingResult<byte[]>> PdfAsync(BankIntegration integration, string requestId, CancellationToken cancellationToken = default)
    {
        Require(integration);
        var slip = await FindAsync(integration, requestId, cancellationToken);
        if (slip is null)
        {
            return BillingResult<byte[]>.Fail(new BillingFailure(BillingFailureKind.Rejected, NotFoundMessage, BillingFailureActions.Retry, 404));
        }

        var frame = await frames.CreateAsync(cancellationToken);
        return BillingResult<byte[]>.Success(await renderer.RenderAsync(new SimulatedBankSlipPdfDocument(frame, slip), cancellationToken));
    }

    public async Task<BillingResult<bool>> CancelAsync(BankIntegration integration, string requestId, BillingSlipCancelReason reason, CancellationToken cancellationToken = default)
    {
        Require(integration);
        var slip = await db.SimulatedBankSlips.FirstOrDefaultAsync(s => s.BankIntegrationId == integration.Id && s.RequestId == requestId, cancellationToken);
        if (slip is null)
        {
            return BillingResult<bool>.Fail(new BillingFailure(BillingFailureKind.Rejected, NotFoundMessage, BillingFailureActions.Retry, 404));
        }

        if (slip.Status == SimulatedSlipStatus.Paid)
        {
            return BillingResult<bool>.Fail(new BillingFailure(BillingFailureKind.Rejected, "A cobrança já foi paga no banco simulado.", BillingFailureActions.Retry, 409));
        }

        slip.Status = SimulatedSlipStatus.Cancelled;
        slip.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return BillingResult<bool>.Success(true);
    }

    /// <summary>Sem rede: o aviso do banco simulado é o <see cref="ISandboxBank"/>, que chama o tratador direto.</summary>
    public Task<BillingResult<bool>> RegisterWebhookAsync(BankIntegration integration, string url, CancellationToken cancellationToken = default)
    {
        Require(integration);
        return Task.FromResult(BillingResult<bool>.Success(true));
    }

    public async Task<BillingResult<IReadOnlyList<BankSlip>>> ListChangedAsync(BankIntegration integration, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        Require(integration);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var end = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(2);
        var rows = await db.SimulatedBankSlips.AsNoTracking()
            .Where(s => s.BankIntegrationId == integration.Id && s.Status != SimulatedSlipStatus.Open && s.UpdatedAt >= start && s.UpdatedAt < end)
            .OrderBy(s => s.UpdatedAt).Take(1000).ToListAsync(cancellationToken);
        return BillingResult<IReadOnlyList<BankSlip>>.Success(rows.Select(ToBankSlip).ToList());
    }

    /// <summary>A cobrança simulada como o banco a devolveria na reconsulta (só ids, situação, datas e valores).</summary>
    public static BankSlip ToBankSlip(SimulatedBankSlip slip)
    {
        ArgumentNullException.ThrowIfNull(slip);
        var situation = slip.Status switch
        {
            SimulatedSlipStatus.Paid => BankSlipSituation.Paid,
            SimulatedSlipStatus.Cancelled => BankSlipSituation.Cancelled,
            SimulatedSlipStatus.Expired => BankSlipSituation.Expired,
            _ => BankSlipSituation.Open,
        };
        var payload = JsonSerializer.Serialize(new
        {
            codigoSolicitacao = slip.RequestId, seuNumero = slip.OurReference, situacao = slip.Status.ToString(), valorNominal = slip.Amount,
            dataVencimento = slip.DueDate, valorTotalRecebido = slip.PaidAmount, dataSituacao = slip.PaidOn, simulado = true,
        });
        return new BankSlip(slip.RequestId, slip.OurReference, situation, new BillingSlipBankData(slip.OurNumber, null, slip.DigitableLine, slip.PixText), payload,
            slip.PaidAmount, slip.PaidOn);
    }

    private Task<SimulatedBankSlip?> FindAsync(BankIntegration integration, string requestId, CancellationToken ct) =>
        db.SimulatedBankSlips.AsNoTracking().FirstOrDefaultAsync(s => s.BankIntegrationId == integration.Id && s.RequestId == requestId, ct);

    /// <summary>Empresa de teste (falha fechada) e integração Simulada: o simulador nunca age sobre outra.</summary>
    private void Require(BankIntegration integration)
    {
        SandboxGuard.Require(tenant);
        ArgumentNullException.ThrowIfNull(integration);
        if (!integration.IsSimulated)
        {
            throw new SandboxRefusedException(SandboxEffects.Bank);
        }
    }
}

/// <summary>
/// Extrato do banco simulado (INT-12b CA 11): as linhas de <c>finance.simulated_statement_lines</c> da conta da integração, lidas pelo mesmo caminho do extrato
/// por API (<c>BankStatementImportService</c>). Saldo do dia: a soma das linhas até o dia.
/// </summary>
public sealed class SimulatedBankStatementProvider(IFinanceDb db, TenantContextHolder tenant) : IBankStatementProvider
{
    public BankProvider Provider => BankProvider.Simulated;

    public async Task<InterResult<ProviderStatement>> GetAsync(InterCredentials credentials, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var account = await AccountAsync(credentials, cancellationToken);
        var lines = await db.SimulatedStatementLines.AsNoTracking().Where(l => l.BankAccountId == account && l.Date >= from && l.Date <= to)
            .OrderBy(l => l.Date).ThenBy(l => l.CreatedAt).ToListAsync(cancellationToken);
        return InterResult<ProviderStatement>.Success(new ProviderStatement(
            lines.Select(l => new ProviderStatementLine(l.ExternalId, l.Date, l.Amount, l.Description, StatementLineKind.Other, null, null)).ToList(), 0));
    }

    public async Task<InterResult<decimal>> GetBalanceAsync(InterCredentials credentials, DateOnly date, CancellationToken cancellationToken = default)
    {
        var account = await AccountAsync(credentials, cancellationToken);
        var balance = await db.SimulatedStatementLines.AsNoTracking().Where(l => l.BankAccountId == account && l.Date <= date).SumAsync(l => l.Amount, cancellationToken);
        return InterResult<decimal>.Success(balance);
    }

    private async Task<Guid> AccountAsync(InterCredentials credentials, CancellationToken ct)
    {
        SandboxGuard.Require(tenant);
        ArgumentNullException.ThrowIfNull(credentials);
        var integration = await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.Id == credentials.IntegrationId, ct);
        if (integration is not { IsSimulated: true })
        {
            throw new SandboxRefusedException(SandboxEffects.Bank);
        }

        return integration.BankAccountId;
    }
}
