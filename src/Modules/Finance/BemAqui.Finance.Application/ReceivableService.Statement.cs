using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

public sealed partial class ReceivableService
{
    /// <summary>"Desfazer e estornar" de uma receita lançada a partir do extrato (BNK-05a): estorna a baixa (transação inversa) e cancela o título, juntos, com o motivo.</summary>
    internal async Task<Result<bool>> ReverseStatementReceiptAsync(Guid receivableId, Guid settlementId, string reason, CancellationToken cancellationToken)
    {
        var reversed = await ReverseCoreAsync(receivableId, settlementId, new ReasonInput(reason, await VersionOfAsync(receivableId, cancellationToken)), bankReversal: false, channel: false, cancellationToken);
        if (reversed.IsFailure)
        {
            return reversed.Error!;
        }

        var cancelled = await CancelAsync(receivableId, new ReasonInput(reason, await VersionOfAsync(receivableId, cancellationToken)), cancellationToken);
        return cancelled.IsFailure ? cancelled.Error! : true;
    }

    private async Task<uint> VersionOfAsync(Guid id, CancellationToken ct) => await db.Receivables.Where(r => r.Id == id).Select(r => r.Version).FirstOrDefaultAsync(ct);
}
