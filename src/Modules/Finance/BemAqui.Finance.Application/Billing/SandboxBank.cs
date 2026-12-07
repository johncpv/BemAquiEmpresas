using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Application.Statements;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Pagamento simulado (<c>POST /integration/sandbox/receivables/{externalId}/pay</c>): sem corpo, o saldo do título e hoje.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SandboxPayBody(decimal? Amount, DateOnly? PaidOn);

/// <summary>Uma linha do extrato simulado: data, valor com sinal (crédito positivo) e descrição.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SandboxStatementLineBody(DateOnly? Date, decimal Amount, string? Description);

/// <summary>Linhas do extrato simulado (<c>POST /integration/sandbox/statement-lines</c>): a <c>accountKey</c> do mapa do aplicativo e até 200 linhas.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record SandboxStatementLinesBody(string? AccountKey, IReadOnlyList<SandboxStatementLineBody>? Lines);

/// <summary>Resultado das linhas do extrato simulado: quantas entraram no banco simulado e o resumo da importação pelo caminho do extrato por API.</summary>
public sealed record SandboxStatementLinesResult(int Added, Guid BatchId, int NewCount, int DuplicateCount, int RejectedCount);

/// <summary>
/// Banco simulado da empresa de teste (INT-12b CA 4, 9, 10 e 11): pagar e vencer um título do aplicativo e pôr linhas no extrato. Cada método começa pelo
/// <see cref="SandboxGuard.Require"/> (falha fechada fora de empresa de teste).
/// </summary>
public interface ISandboxBank
{
    /// <summary>Paga o boleto simulado e baixa o título pelo caminho do aviso do banco (o tratador reconsulta o simulador e baixa pelo <c>BankPaymentService</c>).</summary>
    Task<Result<PartnerReceivableView>> PayAsync(string externalId, SandboxPayBody? body, CancellationToken cancellationToken = default);

    /// <summary>Vencimento para ontem e a rotina de vencidos (o aviso <c>receivable.overdue</c>), sem mexer no relógio do sistema.</summary>
    Task<Result<PartnerReceivableView>> ExpireAsync(string externalId, CancellationToken cancellationToken = default);

    /// <summary>Linhas no extrato simulado da conta da <c>accountKey</c>, importadas pelo caminho do extrato por API.</summary>
    Task<Result<SandboxStatementLinesResult>> AddStatementLinesAsync(SandboxStatementLinesBody body, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ISandboxBank"/>
public sealed class SandboxBank(
    IFinanceDb db,
    TenantContextHolder tenant,
    ConnectedAppContext app,
    BankIntegrationService integrations,
    IBankBillingProvider bank,
    BankPaymentService payments,
    PartnerReceivableService receivables,
    PartnerReceivableOverdueNotices overdue,
    IPartnerAccountMap accountMap,
    BankStatementImportService statements,
    IAuditWriter audit,
    TimeProvider clock) : ISandboxBank
{
    public const int MaxStatementLines = 200;
    public const int StatementWindowDays = 30;
    public const string AlreadySettledCode = "receivable_already_settled";
    public const string AlreadySettledMessage = "O título já está baixado.";
    public const string NoSlipMessage = "O título não tem boleto emitido pelo banco simulado (cobrança do aplicativo ou ainda pendente de configuração).";
    public const string CancelledMessage = "O título está cancelado.";
    public const string PaymentAudit = "SandboxPaymentSimulated";
    public const string OverdueAudit = "SandboxOverdueSimulated";
    public const string StatementAudit = "SandboxStatementLinesAdded";

    private DateOnly Today => BusinessTime.Today(clock);

    public async Task<Result<PartnerReceivableView>> PayAsync(string externalId, SandboxPayBody? body, CancellationToken cancellationToken = default)
    {
        SandboxGuard.Require(tenant);
        var found = await TitleAsync(externalId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (partner, receivable) = found.Value;
        var slip = await db.BillingSlips.AsNoTracking()
            .Where(s => s.ReceivableId == receivable.Id && s.Status == BillingSlipStatus.Issued && s.ProviderRequestId != null)
            .OrderByDescending(s => s.RequestedAt).FirstOrDefaultAsync(cancellationToken);
        var integration = slip is null ? null : await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.BankAccountId == slip.BankAccountId, cancellationToken);
        var simulated = slip is null || integration is not { IsSimulated: true }
            ? null
            : await db.SimulatedBankSlips.FirstOrDefaultAsync(s => s.BankIntegrationId == integration.Id && s.RequestId == slip.ProviderRequestId, cancellationToken);
        if (simulated is null)
        {
            return Error.Conflict(PartnerReceivableService.NotEditableCode, NoSlipMessage);
        }

        if (simulated.Status == SimulatedSlipStatus.Paid)
        {
            return Error.Conflict(AlreadySettledCode, AlreadySettledMessage);
        }

        if (simulated.Status != SimulatedSlipStatus.Open)
        {
            return Error.Conflict(PartnerReceivableService.NotEditableCode, NoSlipMessage);
        }

        var amount = body?.Amount ?? receivable.Balance;
        var paidOn = body?.PaidOn ?? Today;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
        {
            errors["amount"] = ["Informe um valor positivo com até 2 casas decimais."];
        }

        if (paidOn > Today || paidOn < receivable.IssueDate)
        {
            errors["paidOn"] = ["A data do pagamento vai da emissão do título até hoje."];
        }

        if (errors.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Pagamento simulado fora do formato.", errors);
        }

        var now = clock.GetUtcNow();
        simulated.Status = SimulatedSlipStatus.Paid;
        simulated.PaidAmount = amount;
        simulated.PaidOn = paidOn;
        simulated.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        // O mesmo caminho do aviso do Inter (CA 4): o tratador reconsulta a cobrança (no simulador) e baixa pelo BankPaymentService.
        var payload = JsonSerializer.SerializeToUtf8Bytes(new[] { new { codigoSolicitacao = simulated.RequestId, situacao = "RECEBIDO", dataHoraSituacao = now.ToString("O", System.Globalization.CultureInfo.InvariantCulture) } });
        var handler = new InterWebhookHandler(db, integrations, bank, payments);
        await handler.HandleAsync(new WebhookEventContext(Guid.CreateVersion7(), InterWebhook.ProviderCode, "sandbox.pay", "sandbox:" + simulated.RequestId, integration!.Id, now, payload),
            cancellationToken);
        await audit.RecordEventAsync("Receivable", receivable.Id.ToString(), PaymentAudit,
            new Dictionary<string, object?> { ["externalId"] = partner.ExternalId, ["amount"] = amount, ["paidOn"] = paidOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken);
        return await ViewAsync(externalId, cancellationToken);
    }

    public async Task<Result<PartnerReceivableView>> ExpireAsync(string externalId, CancellationToken cancellationToken = default)
    {
        SandboxGuard.Require(tenant);
        var found = await TitleAsync(externalId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (partner, current) = found.Value;
        var yesterday = Today.AddDays(-1);
        if (current.DueDate is not { } due || due > yesterday)
        {
            var receivable = await db.Receivables.FirstAsync(r => r.Id == current.Id, cancellationToken);
            receivable.DueDate = yesterday;
            var slips = await db.SimulatedBankSlips
                .Where(s => s.Status == SimulatedSlipStatus.Open && db.BillingSlips.Any(b => b.ReceivableId == receivable.Id && b.ProviderRequestId == s.RequestId))
                .ToListAsync(cancellationToken);
            foreach (var slip in slips)
            {
                slip.DueDate = yesterday;
                slip.UpdatedAt = clock.GetUtcNow();
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        // A rotina diária de vencidos (INT-10 CA 2), a mesma do job: publica o receivable.overdue que faltar, uma vez por vencimento e ciclo.
        await overdue.RunAsync(cancellationToken);
        await audit.RecordEventAsync("Receivable", current.Id.ToString(), OverdueAudit,
            new Dictionary<string, object?> { ["externalId"] = partner.ExternalId, ["dueDate"] = yesterday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken);
        return await ViewAsync(externalId, cancellationToken);
    }

    public async Task<Result<SandboxStatementLinesResult>> AddStatementLinesAsync(SandboxStatementLinesBody body, CancellationToken cancellationToken = default)
    {
        SandboxGuard.Require(tenant);
        ArgumentNullException.ThrowIfNull(body);
        var grant = app.Current ?? throw new InvalidOperationException("Rota de aplicativo sem a conexão do pedido.");
        var invalid = ValidateLines(body);
        if (invalid is not null)
        {
            return invalid;
        }

        var key = body.AccountKey!.Trim();
        var resolved = await accountMap.ResolveAccountKeysAsync(grant.ClientId, [key], cancellationToken);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var accountId = resolved.Value[key];
        if (await integrations.SimulatedAccountAsync(accountId, cancellationToken) is null)
        {
            const string message = "A conta da accountKey não é a do banco simulado. Ligue a chave à conta \"Banco simulado\" no mapa de contas.";
            return Error.Validation(PartnerAccountMapService.UnknownAccountKeyCode, message, new Dictionary<string, string[]> { ["accountKey"] = [message] });
        }

        var now = clock.GetUtcNow();
        var lines = body.Lines!.Select(l => new SimulatedStatementLine
        {
            BankAccountId = accountId, ExternalId = SimulatedBankRules.RequestPrefix + Guid.CreateVersion7().ToString("N"), Date = l.Date!.Value, Amount = l.Amount,
            Description = l.Description!.Trim(), CreatedAt = now,
        }).ToList();
        db.SimulatedStatementLines.AddRange(lines);
        await db.SaveChangesAsync(cancellationToken);
        var imported = await statements.ImportSimulatedAsync(accountId, lines.Min(l => l.Date), cancellationToken);
        if (imported.IsFailure)
        {
            return imported.Error!;
        }

        await audit.RecordEventAsync("BankAccount", accountId.ToString(), StatementAudit,
            new Dictionary<string, object?> { ["accountKey"] = key, ["lines"] = lines.Count, ["batchId"] = imported.Value.BatchId }, cancellationToken);
        var result = imported.Value;
        return new SandboxStatementLinesResult(lines.Count, result.BatchId, result.NewCount, result.DuplicateCount, result.RejectedCount);
    }

    /// <summary>Linhas: 1 a 200, data de até 30 dias atrás até hoje, valor diferente de zero com até 2 casas e descrição de 1 a 140 caracteres.</summary>
    private Error? ValidateLines(SandboxStatementLinesBody body)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(body.AccountKey))
        {
            errors["accountKey"] = ["Informe a accountKey da conta do banco simulado."];
        }

        if (body.Lines is not { Count: > 0 and <= MaxStatementLines } lines)
        {
            errors["lines"] = ["Envie de 1 a " + MaxStatementLines + " linhas por chamada."];
            return Error.Validation(Error.Codes.Validation, "Linhas do extrato fora do formato.", errors);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Date is not { } date || date > Today || date < Today.AddDays(-StatementWindowDays))
            {
                errors[$"lines[{i}].date"] = ["A data vai de " + StatementWindowDays + " dias atrás até hoje."];
            }

            if (line.Amount == 0 || decimal.Round(line.Amount, 2) != line.Amount)
            {
                errors[$"lines[{i}].amount"] = ["Informe o valor com sinal (crédito positivo, débito negativo), diferente de zero, com até 2 casas."];
            }

            if (string.IsNullOrWhiteSpace(line.Description) || line.Description.Trim().Length > 140)
            {
                errors[$"lines[{i}].description"] = ["Informe a descrição, com até 140 caracteres."];
            }
        }

        return errors.Count > 0 ? Error.Validation(Error.Codes.Validation, "Linhas do extrato fora do formato.", errors) : null;
    }

    /// <summary>O título do aplicativo do pedido; de outro aplicativo ou inexistente, 404 igual. Cancelado: 409; baixado: 409 <c>receivable_already_settled</c>.</summary>
    private async Task<Result<(PartnerReceivable Partner, Receivable Receivable)>> TitleAsync(string externalId, CancellationToken ct)
    {
        var grant = app.Current ?? throw new InvalidOperationException("Rota de aplicativo sem a conexão do pedido.");
        var partner = await db.PartnerReceivables.AsNoTracking().FirstOrDefaultAsync(p => p.AppId == grant.AppId && p.ExternalId == externalId, ct);
        if (partner is null)
        {
            return NotFound();
        }

        var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == partner.ReceivableId, ct);
        if (receivable.Status == ReceivableStatus.Paid)
        {
            return Error.Conflict(AlreadySettledCode, AlreadySettledMessage);
        }

        if (receivable.Status == ReceivableStatus.Cancelled)
        {
            return Error.Conflict(PartnerReceivableService.NotEditableCode, CancelledMessage);
        }

        return Result<(PartnerReceivable Partner, Receivable Receivable)>.Success((partner, receivable));
    }

    private async Task<Result<PartnerReceivableView>> ViewAsync(string externalId, CancellationToken ct) =>
        await receivables.FindAsync(externalId, ct) is { } view ? view : NotFound();

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, BemAqui.BuildingBlocks.Integration.IntegrationApi.NotFoundMessage);
}
