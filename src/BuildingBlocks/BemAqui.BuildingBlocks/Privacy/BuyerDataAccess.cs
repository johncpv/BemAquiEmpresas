namespace BemAqui.BuildingBlocks.Privacy;

/// <summary>
/// MKT-00o (revisão A2 e B1): quem chama vê o comprador do canal inteiro. Pessoa ou aplicativo conectado vê com <c>marketplaces.view_buyer_data</c>; o
/// Proprietário vê também com o módulo de canais desligado (sem a ação, ninguém mais veria nem corrigiria o cadastro). Job e evento não têm quem chama: o dado
/// segue inteiro por regra de sistema, sem ser mostrado a uma pessoa. Uma consulta por escopo.
/// </summary>
public interface IBuyerDataAccess
{
    /// <summary>Há pessoa ou aplicativo chamando (request autenticado); false em job, evento e outbox.</summary>
    bool HasCaller { get; }

    /// <summary>Quem chama vê o comprador inteiro; false sem quem chama (o contrato decide pelo <see cref="HasCaller"/>).</summary>
    ValueTask<bool> SeesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Padrão sem o módulo de identidade: ninguém vê (como o <c>DenyAllPermissionChecker</c>).</summary>
public sealed class NoBuyerDataAccess : IBuyerDataAccess
{
    public bool HasCaller => true;

    public ValueTask<bool> SeesAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
}
