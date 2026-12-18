using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.Inter;

/// <summary>Anotar um passo de fora: a conta 077 (nula antes de existir conta do Inter) e a data em que foi feito.</summary>
public sealed record InterOutsideStepInput(Guid? BankAccountId, DateOnly? DoneOn);

/// <summary>A anotação gravada (sem quem anotou: isso fica na auditoria).</summary>
public sealed record InterOutsideStepView(string StepKey, Guid? BankAccountId, DateOnly DoneOn);

/// <summary>
/// Checklist do Banco Inter (ITG-03 CA 2 e 6): anotar e desfazer os passos de fora ("Pedi ao Inter em…", "Aprovada em…", "Baixei em…"), por conta 077.
/// Só anotação, com <c>settings.edit</c> (no endpoint) e auditoria (<see cref="IAuditable"/>); a data não pode ser futura nem de mais de um ano atrás.
/// Antes de existir conta do Inter, a anotação fica "sem conta" e é adotada pela primeira conta do Inter cadastrada (decisão 1 do PO). Cada gravação
/// invalida o cache da Central (o cartão recalcula no próximo GET).
/// </summary>
public sealed class InterOutsideStepService(IFinanceDb db, ICurrentUser currentUser, TenantContextHolder tenant, IIntegrationOverviewCache overviewCache, TimeProvider clock)
{
    /// <summary>Anotação mais antiga aceita (bom senso: o pedido ao banco não fica um ano esperando).</summary>
    public const int MaxPastDays = 366;

    public const string StepNotOutsideMessage = "Este passo não é anotado: ele marca sozinho quando o dado chega ao sistema.";
    public const string FutureMessage = "A data não pode ser futura.";
    public const string TooOldMessage = "A data não pode ser de mais de um ano atrás.";
    public const string DateRequiredMessage = "Informe a data.";
    public const string AccountRequiredMessage = "Escolha a conta do Inter: o checklist é por conta.";
    public const string ConcurrentMessage = "Este passo acabou de ser anotado ou desfeito em outra tela. Atualize a página e tente de novo.";

    public async Task<Result<InterOutsideStepView>> MarkAsync(string stepKey, InterOutsideStepInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (StepRefusal(stepKey) is { } refused)
        {
            return refused;
        }

        if (DateRefusal(input.DoneOn, BusinessTime.Today(clock)) is { } invalid)
        {
            return invalid;
        }

        var account = await AccountAsync(input.BankAccountId, cancellationToken);
        if (account.Error is { } error)
        {
            return error;
        }

        var adopted = await AdoptAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var user = currentUser.UserId ?? Guid.Empty;
        var row = await FindAsync(adopted, stepKey, input.BankAccountId, cancellationToken);
        if (row is null)
        {
            row = new IntegrationOutsideStep { IntegrationKey = IntegrationCatalog.Inter, StepKey = stepKey, BankAccountId = input.BankAccountId, DoneOn = input.DoneOn!.Value, CreatedBy = user, CreatedAt = now };
            db.IntegrationOutsideSteps.Add(row);
        }
        else
        {
            row.DoneOn = input.DoneOn!.Value;
            row.UpdatedBy = user;
            row.UpdatedAt = now;
        }

        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        overviewCache.Invalidate(tenant.Tenant?.Id); // Central de integrações: o checklist recalcula no próximo GET
        return new InterOutsideStepView(row.StepKey, row.BankAccountId, row.DoneOn);
    }

    /// <summary>Desfazer a anotação (CA 2): apaga a linha; o antes fica na auditoria. Sem anotação, responde 404.</summary>
    public async Task<Result> UndoAsync(string stepKey, Guid? bankAccountId, CancellationToken cancellationToken = default)
    {
        if (StepRefusal(stepKey) is { } refused)
        {
            return refused;
        }

        var account = await AccountAsync(bankAccountId, cancellationToken, includeInactive: true); // desfazer vale também na conta já desativada
        if (account.Error is { } error)
        {
            return error;
        }

        var adopted = await AdoptAsync(cancellationToken);
        var row = await FindAsync(adopted, stepKey, bankAccountId, cancellationToken);
        if (row is null)
        {
            return Error.NotFound("integration_step_not_marked", "Este passo não está anotado.");
        }

        db.IntegrationOutsideSteps.Remove(row);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        overviewCache.Invalidate(tenant.Tenant?.Id);
        return Result.Success();
    }

    /// <summary>Só os passos de fora do Inter no catálogo (o de dentro marca sozinho).</summary>
    public static Error? StepRefusal(string stepKey) =>
        IntegrationCatalog.IsOutside(IntegrationCatalog.Inter, stepKey)
            ? null
            : Error.Validation("integration_step_not_outside", StepNotOutsideMessage, new Dictionary<string, string[]> { ["stepKey"] = [StepNotOutsideMessage] });

    /// <summary>Data obrigatória, não futura e de até um ano atrás (decisão 2 do PO).</summary>
    public static Error? DateRefusal(DateOnly? doneOn, DateOnly today)
    {
        var message = doneOn switch
        {
            null => DateRequiredMessage,
            { } d when d > today => FutureMessage,
            { } d when d < today.AddDays(-MaxPastDays) => TooOldMessage,
            _ => null,
        };
        return message is null ? null : Error.Validation("integration_step_date_invalid", message, new Dictionary<string, string[]> { ["doneOn"] = [message] });
    }

    /// <summary>
    /// A conta tem de ser uma conta 077 ativa deste tenant (o banco é do tenant; outra conta ou id de outro tenant: 404). Sem conta, só enquanto não existe
    /// nenhuma conta do Inter (depois, o checklist é por conta).
    /// </summary>
    private async Task<(bool Ok, Error? Error)> AccountAsync(Guid? bankAccountId, CancellationToken cancellationToken, bool includeInactive = false)
    {
        if (bankAccountId is { } id)
        {
            var exists = await InterAccounts(includeInactive).AnyAsync(a => a.Id == id, cancellationToken);
            return exists ? (true, null) : (false, Error.NotFound("bank_account_not_found", BankIntegrationService.NotFoundMessage));
        }

        return await InterAccounts().AnyAsync(cancellationToken)
            ? (false, Error.Validation("bank_account_required", AccountRequiredMessage, new Dictionary<string, string[]> { ["bankAccountId"] = [AccountRequiredMessage] }))
            : (true, null);
    }

    private IQueryable<BankAccount> InterAccounts(bool includeInactive = false) =>
        db.BankAccounts.Where(a => a.Kind == BankAccountKind.Bank && (includeInactive || a.IsActive) && a.BankCode == BankIntegrationService.InterBankCode);

    /// <summary>A anotação do passo e da conta: primeiro entre as adotadas agora (ainda não gravadas), depois no banco.</summary>
    private async Task<IntegrationOutsideStep?> FindAsync(List<IntegrationOutsideStep> adopted, string stepKey, Guid? bankAccountId, CancellationToken cancellationToken) =>
        adopted.Find(s => s.StepKey == stepKey && s.BankAccountId == bankAccountId)
        ?? await db.IntegrationOutsideSteps.FirstOrDefaultAsync(s => s.IntegrationKey == IntegrationCatalog.Inter && s.StepKey == stepKey && s.BankAccountId == bankAccountId, cancellationToken);

    /// <summary>
    /// Grava a adoção e a anotação juntas. Duas telas anotando o mesmo passo e conta ao mesmo tempo (índice único) ou desfazendo a mesma anotação (linha já
    /// apagada): a segunda recebe 409 em vez de 500, e nada dela fica gravado.
    /// </summary>
    private async Task<Error?> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("integration_step_concurrent", ConcurrentMessage);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, "ix_integration_outside_steps_key_step_account"))
        {
            return Error.Conflict("integration_step_concurrent", ConcurrentMessage);
        }
    }

    /// <summary>
    /// Adoção (decisão 1 do PO): com a primeira conta do Inter já cadastrada, as anotações "sem conta" passam para ela; se ela já tem a anotação do passo, a
    /// "sem conta" sai (vale a da conta). A leitura da Central faz a mesma conta sem gravar (<see cref="InterOutsideSteps.Resolve"/>).
    /// Só marca as mudanças: a gravação é a mesma da anotação (<see cref="SaveAsync"/>), para não ficar adoção gravada sem a anotação. Devolve as adotadas.
    /// </summary>
    private async Task<List<IntegrationOutsideStep>> AdoptAsync(CancellationToken cancellationToken)
    {
        var adopted = new List<IntegrationOutsideStep>();
        var orphans = await db.IntegrationOutsideSteps.Where(s => s.IntegrationKey == IntegrationCatalog.Inter && s.BankAccountId == null).ToListAsync(cancellationToken);
        if (orphans.Count == 0)
        {
            return adopted;
        }

        var first = await InterAccounts().OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
        if (first is not { } accountId)
        {
            return adopted;
        }

        var owned = await db.IntegrationOutsideSteps.Where(s => s.IntegrationKey == IntegrationCatalog.Inter && s.BankAccountId == accountId).Select(s => s.StepKey).ToListAsync(cancellationToken);
        foreach (var orphan in orphans)
        {
            if (owned.Contains(orphan.StepKey))
            {
                db.IntegrationOutsideSteps.Remove(orphan);
            }
            else
            {
                orphan.BankAccountId = accountId;
                adopted.Add(orphan);
            }
        }

        return adopted;
    }
}

/// <summary>Uma anotação lida (passo, conta ou "sem conta", data).</summary>
public sealed record InterOutsideNote(string StepKey, Guid? BankAccountId, DateOnly DoneOn);

/// <summary>Regra pura do checklist do Inter (ITG-03): de quem é cada anotação, o que o dado já prova e a espera do banco.</summary>
public static class InterOutsideSteps
{
    /// <summary>
    /// Anotações por conta, com a adoção feita na leitura: as "sem conta" vão para a primeira conta do Inter (<paramref name="firstAccountId"/>) quando ela não
    /// tem a sua; sem conta nenhuma, ficam na chave <see cref="Guid.Empty"/> (o cartão sem conta).
    /// </summary>
    public static Dictionary<Guid, Dictionary<string, DateOnly>> Resolve(IEnumerable<InterOutsideNote> notes, Guid? firstAccountId)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var byAccount = new Dictionary<Guid, Dictionary<string, DateOnly>>();
        Dictionary<string, DateOnly> Of(Guid id) => byAccount.TryGetValue(id, out var d) ? d : byAccount[id] = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        var list = notes.ToList();
        foreach (var note in list.Where(n => n.BankAccountId is not null))
        {
            Of(note.BankAccountId!.Value)[note.StepKey] = note.DoneOn;
        }

        foreach (var note in list.Where(n => n.BankAccountId is null))
        {
            var target = Of(firstAccountId ?? Guid.Empty);
            target.TryAdd(note.StepKey, note.DoneOn);
        }

        return byAccount;
    }

    /// <summary>
    /// Os passos de fora de uma conta: anotado, ou provado pelo dado (credencial salva prova pedido, aprovação e arquivos; o arquivo baixado prova a
    /// aprovação, e a aprovação, o pedido). A espera vai no passo "aguardar a aprovação" enquanto ele não estiver feito e o pedido tiver data.
    /// </summary>
    public static (Dictionary<string, bool?> Done, Dictionary<string, DateOnly> DoneOn, Dictionary<string, IntegrationStepWait> Waits) Evaluate(
        IReadOnlyDictionary<string, DateOnly> notes, bool connected, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var files = connected || notes.ContainsKey(IntegrationCatalog.InterBankFiles);
        var approval = files || notes.ContainsKey(IntegrationCatalog.InterBankApproval);
        var request = approval || notes.ContainsKey(IntegrationCatalog.InterBankRequest);
        var done = new Dictionary<string, bool?>(StringComparer.Ordinal)
        {
            [IntegrationCatalog.InterBankRequest] = request,
            [IntegrationCatalog.InterBankApproval] = approval,
            [IntegrationCatalog.InterBankFiles] = files,
        };
        var waits = new Dictionary<string, IntegrationStepWait>(StringComparer.Ordinal);
        if (!approval && notes.TryGetValue(IntegrationCatalog.InterBankRequest, out var requestedOn))
        {
            waits[IntegrationCatalog.InterBankApproval] = IntegrationOverviewRules.Wait(requestedOn, today, IntegrationCatalog.InterChaseBusinessDays, IntegrationCatalog.InterApprovalBusinessDays);
        }

        return (done, new Dictionary<string, DateOnly>(notes, StringComparer.Ordinal), waits);
    }
}
