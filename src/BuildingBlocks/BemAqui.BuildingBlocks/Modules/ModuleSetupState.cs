namespace BemAqui.BuildingBlocks.Modules;

/// <summary>
/// Módulo que fica "aguardando configuração" (PRC-01, ADR 0055 §2): liberado, mas fora do menu, do dock e da busca até alguém configurá-lo.
/// O <c>/me/permissions</c> consulta a porta só para o módulo liberado e devolve <c>setupPending</c>; a rota continua aberta para quem tem acesso.
/// Diferente do oculto da ADR 0046 (fora de todo perfil e não liberado).
/// </summary>
public interface IModuleSetupState
{
    string ModuleCode { get; }

    Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default);
}
