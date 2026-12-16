using BemAqui.SharedKernel;

namespace BemAqui.Parties.Contracts;

/// <summary>
/// Terceiro criado só com o nome (BNK-05a): "Lançar despesa" ou "Lançar receita" a partir da linha do extrato, quando o fornecedor (ou cliente) ainda não
/// existe. Reaproveita o cadastro ativo de mesmo nome e papel; senão cria uma pessoa jurídica sem documento, endereço, e-mail nem telefone, para completar
/// depois na tela de terceiros. Grava na mesma transação de quem chama (mesmo banco do tenant). Quem chama confere a permissão <c>parties.create</c>.
/// </summary>
public interface IQuickParties
{
    Task<Result<Guid>> EnsureByNameAsync(string name, PartyRoleKind role, CancellationToken cancellationToken = default);
}
