namespace BemAqui.BuildingBlocks.Identity;

/// <summary>
/// Consulta mínima de usuários para os outros módulos, sem acesso às tabelas do Identity (ADR 0006): quem é do grupo
/// Proprietário (para notificar trocas sensíveis, CAD-05b CA 9) e o nome de exibição de um usuário.
/// </summary>
public interface IUserDirectory
{
    /// <summary>Usuários ativos membros do grupo Proprietário.</summary>
    Task<IReadOnlyList<Guid>> OwnerIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>Todos os usuários ativos do tenant (avisos de jobs, filtrados pela permissão efetiva de cada um).</summary>
    Task<IReadOnlyList<Guid>> ActiveUserIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>Usuários ativos com a permissão efetiva (ex.: "finance.approve"), já limitada pelos módulos liberados.</summary>
    Task<IReadOnlyList<Guid>> UsersWithPermissionAsync(string permission, CancellationToken cancellationToken = default);

    Task<string?> DisplayNameAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Nomes de vários usuários numa consulta só (listas); quem não existe fica de fora. O padrão (dublês de teste) consulta um a um.</summary>
    async Task<IReadOnlyDictionary<Guid, string>> DisplayNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        var result = new Dictionary<Guid, string>();
        foreach (var id in userIds.Distinct())
        {
            if (await DisplayNameAsync(id, cancellationToken) is { } name)
            {
                result[id] = name;
            }
        }

        return result;
    }

    /// <summary>Membros ativos de um grupo (alçadas da FIN-03b).</summary>
    Task<IReadOnlyList<Guid>> GroupMembersAsync(Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>Id do grupo Proprietário (regra padrão de alçada).</summary>
    Task<Guid?> OwnerGroupIdAsync(CancellationToken cancellationToken = default);

    Task<string?> GroupNameAsync(Guid groupId, CancellationToken cancellationToken = default);

    /// <summary>E-mail do usuário ativo, para avisos por e-mail (FIN-03b CA 16).</summary>
    Task<string?> EmailOfAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registro profissional do cadastro do usuário (CFG-03a, S-6), gravado por quem administra usuários e copiado para o memorial de cálculo na validação.
    /// Nulo quando o cadastro não tem.
    /// </summary>
    Task<string?> ProfessionalRegisterAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}
