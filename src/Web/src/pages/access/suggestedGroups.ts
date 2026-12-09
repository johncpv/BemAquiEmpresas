/**
 * Grupos sugeridos pelo seed (MKT-00o CA 2): espelho do `ModuleCatalog.SuggestedGroups` do servidor (o teste de arquitetura confere que são iguais). A tela de
 * grupos abre "Novo grupo" já preenchido com `?sugerido=<chave>`; quem cria confere e salva.
 */
export type SuggestedGroup = { key: string; name: string; description: string; permissions: readonly string[] }

export const SUGGESTED_GROUPS: readonly SuggestedGroup[] = [
  {
    key: 'expedicao',
    name: 'Expedição',
    description: 'Separa e despacha os pedidos dos canais de venda: imprime a etiqueta e corrige o endereço de entrega, sem ver o documento do comprador.',
    permissions: ['marketplaces.view', 'marketplaces.ship', 'sales.view', 'sales.edit', 'inventory.view'],
  },
]

export const findSuggestedGroup = (key?: string) => SUGGESTED_GROUPS.find((g) => g.key === key)

/** As permissões `modulo.acao` no formato da matriz do grupo. */
export function suggestedModules(group: SuggestedGroup) {
  const byModule = new Map<string, string[]>()
  for (const p of group.permissions) {
    const [module, action] = p.split('.')
    byModule.set(module, [...(byModule.get(module) ?? []), action])
  }
  return [...byModule].map(([moduleCode, actions]) => ({ moduleCode, enabled: true, actions }))
}
