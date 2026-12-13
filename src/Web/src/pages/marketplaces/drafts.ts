import type { ListingDraftIssueDto } from '@/api/generated/model'

/**
 * Textos e regras de tela da ficha do anúncio (MKT-06a). Na lista ela é "Anúncio a publicar"; no detalhe, "Ficha do anúncio". Nunca "draft", "item" ou "listing".
 */

/** As seções da ficha, na ordem da tela (CA 15). A chave é a mesma que o servidor devolve em `section` de cada pendência. */
export const DRAFT_SECTIONS = [
  { key: 'product', label: 'Produto' },
  { key: 'category', label: 'Categoria e ficha técnica' },
  { key: 'media', label: 'Fotos e descrição' },
  { key: 'terms', label: 'Tipo de anúncio e condições' },
  { key: 'preview', label: 'Prévia' },
] as const

export type DraftSectionKey = (typeof DRAFT_SECTIONS)[number]['key']

export const DRAFT_DICAS = {
  ficha: 'A ficha do anúncio junta o que o canal pede para publicar: título, categoria, fotos, descrição e condições. Ela nasce preenchida com o cadastro do produto. Preço e quantidade não ficam aqui: vêm da tabela de preço e do estoque da conta.',
  nomeDoGrupo: 'O canal monta o título a partir do nome do grupo e da ficha técnica',
  pronta: 'Sem nenhuma pendência, a ficha fica "Pronta para publicar". Ela volta a "Rascunho" sozinha se o produto, o preço ou o estoque mudar e faltar alguma coisa.',
} as const

export const CONDITIONS = [
  { value: 'New', label: 'Novo' },
  { value: 'Used', label: 'Usado' },
  { value: 'Refurbished', label: 'Recondicionado' },
] as const

export const LISTING_TYPES = [
  { value: '', label: 'Escolher depois' },
  { value: 'classic', label: 'Clássico' },
  { value: 'premium', label: 'Premium' },
] as const

export const EMPTY_DRAFTS_TITLE = 'Nenhum anúncio a publicar. Escolha um produto para começar.'
export const DRAFT_ERROR_TITLE = 'Não foi possível carregar a ficha'
export const DRAFT_ERROR_MESSAGE = 'Tente de novo. Se continuar, veja a Saúde da integração.'
export const DRAFTS_TAB = 'publicar'

/** "Nenhuma pendência", "1 pendência", "2 pendências" (CA 15). */
export function issuesLabel(count: number): string {
  if (count <= 0) return 'Nenhuma pendência'
  return count === 1 ? '1 pendência' : `${count} pendências`
}

/** Pendências por seção, para o chip de cada uma. */
export function issuesBySection(issues: ListingDraftIssueDto[]): Record<DraftSectionKey, ListingDraftIssueDto[]> {
  const result = Object.fromEntries(DRAFT_SECTIONS.map((s) => [s.key, [] as ListingDraftIssueDto[]])) as Record<DraftSectionKey, ListingDraftIssueDto[]>
  for (const issue of issues) {
    const key = (DRAFT_SECTIONS.find((s) => s.key === issue.section)?.key ?? 'product') as DraftSectionKey
    result[key].push(issue)
  }
  return result
}

/** O tipo do chip da situação: pronta e publicado em "ok", reprovado e erro em "crítico", o resto informativo. */
export function draftStatusTone(status: string): 'ok' | 'warn' | 'crit' | 'info' {
  if (status === 'Ready' || status === 'Published') return 'ok'
  if (status === 'Rejected' || status === 'Failed') return 'crit'
  if (status === 'Draft') return 'warn'
  return 'info'
}

export function listingTypeLabel(value: string | null | undefined): string {
  if (!value) return 'Tipo a escolher'
  return LISTING_TYPES.find((t) => t.value === value)?.label ?? value
}

/** Para onde leva a ação de uma pendência: um campo da ficha (âncora) ou outra tela do sistema. */
export function issueTarget(issue: ListingDraftIssueDto, productId: string, accountId: string): { kind: 'field'; field: string } | { kind: 'route'; to: string; search?: Record<string, string> } {
  switch (issue.action) {
    case 'open_product': return { kind: 'route', to: `/app/catalogo/produtos/${productId}` }
    case 'open_account':
    case 'open_price_list':
    case 'open_pricing':
    case 'open_stock': return { kind: 'route', to: `/app/canais/contas/${accountId}`, search: { aba: 'parametros' } }
    default: return { kind: 'field', field: issue.field }
  }
}
