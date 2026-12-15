import type { MarketplaceTestUserRow } from '@/api/generated/model'

export const KIND_LABEL: Record<string, string> = { seller: 'Vendedor', buyer: 'Comprador' }

export const LIMIT_TIP = 'O canal deixa ter poucos usuários de teste por conta e remove os que ficam 60 dias sem uso. A conta é local: tire da lista o que o canal já removeu para liberar a vaga.'

/** Tipo sugerido: vendedor se a lista ainda não tem nenhum; senão, comprador (para testar a venda entre os dois). */
export function suggestedKind(users: MarketplaceTestUserRow[] | undefined): 'seller' | 'buyer' {
  return users?.some((u) => u.kind === 'seller') ? 'buyer' : 'seller'
}

/** A volta da autorização do dono do aplicativo (MKT-000b1), lida do endereço: o canal e o código, ou o erro neutro do canal. */
export interface TestUserReturn { channel: string; code?: string; state?: string; error?: string }

export function readTestUserReturn(search: string): TestUserReturn | null {
  const params = new URLSearchParams(search)
  const channel = params.get('channel')
  if (!channel || !/^[a-z][a-z0-9]{1,31}$/.test(channel)) return null
  const error = params.get('error')
  if (error) return { channel, error }
  const code = params.get('code')
  const state = params.get('state')
  return code && state ? { channel, code, state } : null
}
