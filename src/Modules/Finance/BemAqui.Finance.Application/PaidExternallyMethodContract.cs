using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// A forma de sistema "Pago fora" (MKT-00i1): uma por empresa, pela <c>seed_key</c> <see cref="SeedKey"/>, criada na primeira venda de pedido pago fora. Não entra
/// no caixa, no "Registrar pagamento" nem na tela de formas (fica fora de <see cref="IPaymentMethods.ActiveAsync"/> e da lista), não é editável e o consumidor
/// de recebíveis de venda a ignora: o dinheiro está com a fonte, e o título contra ela é de outra história.
/// </summary>
public sealed class PaidExternallyMethodContract(IFinanceDb db, IEventPublisher events, TimeProvider clock) : IPaidExternallyMethod
{
    public const string SeedKey = "pago-fora";
    public const string Name = "Pago fora";
    public const string SeedIndex = "ix_payment_methods_seed_key";

    public async Task<PaymentMethodInfo?> FindAsync(CancellationToken cancellationToken = default)
    {
        var method = await db.PaymentMethods.AsNoTracking().IgnoreQueryFilters().FirstOrDefaultAsync(m => m.SeedKey == SeedKey, cancellationToken);
        return method is null ? null : Info(method);
    }

    public async Task<Result<PaymentMethodInfo>> EnsureAsync(CancellationToken cancellationToken = default)
    {
        if (await FindAsync(cancellationToken) is { } existing)
        {
            return existing;
        }

        // A conta não recebe nada por esta forma (nenhum recebível nasce dela); a coluna é obrigatória, então vai a conta bancária padrão, ou a primeira ativa.
        var account = await db.BankAccounts.AsNoTracking().Where(a => a.IsActive)
            .OrderByDescending(a => a.Kind == BankAccountKind.Bank).ThenByDescending(a => a.IsDefault).ThenBy(a => a.Name)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return Error.Validation("paid_externally_account_missing", "Cadastre uma conta bancária no Financeiro antes de receber pedidos pagos fora do sistema.");
        }

        var method = new PaymentMethod
        {
            SeedKey = SeedKey, Name = Name, Type = PaymentMethodType.PaidExternally, DestinationAccountId = account.Value,
            NfePaymentCode = PaymentMethod.DefaultNfeCode(PaymentMethodType.PaidExternally), AllowsChange = false, CreatedAt = clock.GetUtcNow(), ConfirmedAt = clock.GetUtcNow(),
        };
        // Sem alteração pendente de quem chama: o SaveChanges abaixo gravaria tudo (revisão de segurança, item 3).
        var mark = TrackerMark.Take(db.ChangeTracker);
        db.PaymentMethods.Add(method);
        events.Publish(new PaymentMethodChanged(method.Id));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, SeedIndex))
        {
            // Duas primeiras vendas ao mesmo tempo: a outra criou a forma.
            // Sai do contexto só o que este comando pôs: a forma, o evento PaymentMethodChanged e a auditoria dela.
            mark.DetachAdded();
            return await FindAsync(cancellationToken) is { } again ? again : Error.Conflict("paid_externally_method", "Tente de novo.");
        }

        return Info(method);
    }

    /// <summary>É a forma de sistema (nenhuma ação da tela de formas vale para ela).</summary>
    public static bool IsSystem(PaymentMethod method) => method is not null && method.Type == PaymentMethodType.PaidExternally;

    private static PaymentMethodInfo Info(PaymentMethod m) =>
        new(m.Id, m.Name, m.Type, false, m.DestinationAccountId, null, m.NfePaymentCode, true, []);
}
