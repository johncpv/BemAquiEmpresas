import type { ListingDraftIssueDto } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { formatMoney } from '@/lib/format'

/**
 * Textos e regras de tela da ficha do anúncio (MKT-06a). Na lista ela é "Anúncio a publicar"; no detalhe, "Ficha do anúncio". Nunca "draft", "item" ou "listing".
 */

/** As seções da ficha, na ordem da tela (CA 15). A chave é a mesma que o servidor devolve em `section` de cada pendência. */
export const DRAFT_SECTIONS = [
  { key: 'product', label: 'Produto' },
  { key: 'variations', label: 'Variações' },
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
  fichaTecnica: 'Os campos que o canal pede para esta categoria: marca, modelo, medidas e outros. O que o produto já sabe vem preenchido.',
  tipoDeAnuncio: 'Define a exposição do anúncio no canal. As opções são as que o canal libera para esta conta nesta categoria.',
  obrigatorio: 'Sem este campo o canal não aceita o anúncio.',
} as const

/** A cor do chip de origem de um valor da ficha técnica (MKT-06b CA 16): do produto em ok, lembrado informativo, digitado neutro. */
export function specOriginTone(origin: string | null | undefined): 'ok' | 'info' | 'neutral' {
  if (origin === 'Product') return 'ok'
  if (origin === 'Remembered') return 'info'
  return 'neutral'
}

/** "12 de 14 obrigatórios" (CA 7). */
export function requiredLabel(filled: number, total: number): string {
  if (total <= 0) return 'Nenhum campo obrigatório'
  return `${filled} de ${total} ${total === 1 ? 'obrigatório' : 'obrigatórios'}`
}

export const SPECS_ERROR_MESSAGE = 'O canal não respondeu. A ficha continua salva; tente de novo em alguns minutos.'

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

/** O tipo do chip da situação: pronta e publicado em "ok", reprovado e erro em "crítico", rascunho e conferindo no canal em alerta, o resto informativo. */
export function draftStatusTone(status: string): 'ok' | 'warn' | 'crit' | 'info' {
  if (status === 'Ready' || status === 'Published') return 'ok'
  if (status === 'Rejected' || status === 'Failed') return 'crit'
  if (status === 'Draft' || status === 'Checking') return 'warn'
  return 'info'
}

/** A faixa lateral do cartão da ficha na lista (MKT-06d): vermelha em reprovado ou erro, âmbar conferindo no canal. */
export function draftStripe(status: string): string {
  if (status === 'Rejected' || status === 'Failed') return 'border-l-4 border-l-crit'
  if (status === 'Checking') return 'border-l-4 border-l-warn'
  return ''
}

/** Dicas da prévia de publicar (MKT-06d CA 15). */
export const PUBLISH_DICAS = {
  sobra: 'Quanto sobra por unidade vendida: preço menos a tarifa estimada do canal, o imposto estimado da conta e o custo do produto. É estimativa: nada é lançado no financeiro.',
  conferindo: 'O canal não respondeu se criou o anúncio. Antes de tentar de novo, o sistema procura o anúncio no canal, para não criar em dobro.',
  revisao: 'O canal recebeu o anúncio e está revisando. Quando ele aprovar, o anúncio fica Publicado; se pedir correção, você vê o motivo aqui.',
} as const

/** "R$ 18,00" ou o texto de quando não há valor. */
export function moneyOr(value: number | null | undefined, empty: string): string {
  if (value === null || value === undefined) return empty
  return formatMoney(value)
}

/** O texto da tarifa de um tipo de anúncio na prévia. */
export function feeLabel(fee: number | null | undefined, state: string): string {
  if (state === 'Loading') return 'Tarifa: lendo do canal…'
  if (state === 'NotInformed' || fee === null || fee === undefined) return 'Tarifa: o canal não informa antes da venda'
  return `Tarifa estimada: ${moneyOr(fee, '')}`
}

/**
 * Espera crescente da conferência da prévia (revisão B6 da 06d), pelo número de leituras já feitas: a cada 5 s no primeiro minuto, 15 s até uns 10 minutos,
 * 1 min até uns 30 minutos, e depois para (a tela volta a conferir ao recarregar ou ao agir).
 */
export function publishPollDelay(updates: number): number | false {
  if (updates < 12) return 5_000
  if (updates < 52) return 15_000
  if (updates < 72) return 60_000
  return false
}

/** Lê o 403 de 2FA da publicação: precisa ativar (enrolled falso), precisa do código, ou código inválido. */
export function twoFactorNeed(error: unknown): 'enroll' | 'code' | 'invalid' | null {
  if (!(error instanceof ApiError) || error.status !== 403) return null
  if (error.code === 'two_factor_invalid') return 'invalid'
  if (error.code !== 'two_factor_required') return null
  return error.data.enrolled === false ? 'enroll' : 'code'
}

export function listingTypeLabel(value: string | null | undefined): string {
  if (!value) return 'Tipo a escolher'
  return LISTING_TYPES.find((t) => t.value === value)?.label ?? value
}

/** Para onde leva a ação de uma pendência: um campo da ficha (âncora) ou outra tela do sistema. */
export function issueTarget(issue: ListingDraftIssueDto, productId: string, accountId: string): { kind: 'field'; field: string } | { kind: 'route'; to: string; search?: Record<string, string> } {
  switch (issue.action) {
    case 'open_product': return { kind: 'route', to: `/app/catalogo/produtos/${productId}` }
    case 'choose_category':
    case 'open_channel': return { kind: 'field', field: 'category' }
    case 'edit_variations':
    case 'keep_price': return { kind: 'field', field: 'variations' }
    case 'edit_attributes':
    case 'check_channel': return { kind: 'field', field: 'attributes' }
    case 'open_account':
    case 'open_price_list':
    case 'open_pricing':
    case 'open_stock': return { kind: 'route', to: `/app/canais/contas/${accountId}`, search: { aba: 'parametros' } }
    default: return { kind: 'field', field: issue.field }
  }
}

/** O que o servidor respondeu ao criar e a tela precisa perguntar (CA 4 e 5). */
export type CreateConflict =
  | { kind: 'exists'; draftId: string; message: string }
  | { kind: 'otherType'; draftId: string; listingType: string; message: string }
  | { kind: 'linked'; listingId: string; message: string }

/** Lê o 409 da criação: `draft_exists`, `other_type_exists` ou `already_linked`; outro erro, nulo. */
export function readConflict(error: unknown): CreateConflict | null {
  if (!(error instanceof ApiError) || error.status !== 409) return null
  const text = (key: string) => (typeof error.data[key] === 'string' ? (error.data[key] as string) : '')
  if (error.code === 'draft_exists') return { kind: 'exists', draftId: text('draftId'), message: error.message }
  if (error.code === 'other_type_exists') return { kind: 'otherType', draftId: text('draftId'), listingType: text('listingType'), message: error.message }
  if (error.code === 'already_linked') return { kind: 'linked', listingId: text('listingId'), message: error.message }
  return null
}

/** Dicas da seção "Fotos e descrição" (MKT-06c CA 12). */
export const MEDIA_DICAS = {
  principal: 'A primeira foto do anúncio é a principal: é a que aparece na busca do canal. Mudar aqui não muda a galeria do produto.',
  propria: 'A descrição foi editada só nesta ficha. Mudar a descrição do produto não muda este anúncio; use "Voltar à do produto" para seguir a do produto.',
} as const

export const MEDIA_EMPTY_TITLE = 'Este produto não tem fotos. Envie as fotos no produto.'
export const MEDIA_ERROR_MESSAGE = 'Tente de novo. As fotos e a descrição continuam salvas.'

/** "5 de 10" (CA 12). */
export function pictureCounter(selected: number, max: number): string {
  return `${selected} de ${max}`
}

/** "120 de 5000 caracteres". */
export function descriptionCounter(length: number, max: number): string {
  return `${length} de ${max} caracteres`
}

/** A cor do chip da foto: enviada em ok, recusada em crítico, pequena ou formato em alerta, em verificação informativo. */
export function pictureChipTone(chip: string | null | undefined): 'ok' | 'warn' | 'crit' | 'info' | 'neutral' {
  if (chip === 'sent') return 'ok'
  if (chip === 'rejected') return 'crit'
  if (chip === 'pending') return 'info'
  if (chip) return 'warn'
  return 'neutral'
}

/** Escolhe ou tira uma foto da lista do anúncio: escolhida entra no fim; tirada sai e as outras mantêm a ordem. */
export function togglePicture(order: readonly string[], id: string): string[] {
  return order.includes(id) ? order.filter((i) => i !== id) : [...order, id]
}

/** As fotos na ordem da tela: as escolhidas na ordem do anúncio, depois as outras na ordem da galeria. */
export function picturesInOrder<T extends { attachmentId: string }>(pictures: readonly T[], order: readonly string[]): T[] {
  const byId = new Map(pictures.map((p) => [p.attachmentId, p]))
  const chosen = order.map((id) => byId.get(id)).filter((p): p is T => p !== undefined)
  return [...chosen, ...pictures.filter((p) => !order.includes(p.attachmentId))]
}

/** As seções da ficha: a de "Variações" só na ficha de pai de grade (MKT-06e). */
export function draftSections(hasGrade: boolean) {
  return DRAFT_SECTIONS.filter((s) => s.key !== 'variations' || hasGrade)
}

export const VARIATIONS_EMPTY_TITLE = 'Este produto não tem variações ativas'
export const VARIATIONS_ERROR_MESSAGE = 'Tente de novo. Se continuar, veja a Saúde da integração.'

export const VARIATION_DICAS = {
  familia: 'O canal publica um anúncio por variação e junta todos pelo nome do grupo. Cada anúncio tem o SKU, o estoque e as fotos da sua variação.',
  mesmoPreco: 'Neste formato o canal exige o mesmo preço para todas as variações do anúncio. O sistema não escolhe o preço: desmarque as de outro preço ou ajuste a tabela.',
} as const

/** A cor do chip da situação da variação (MKT-06e CA 13). */
export function variationChipTone(status: string): 'ok' | 'warn' | 'crit' | 'info' | 'neutral' {
  switch (status) {
    case 'Published': return 'ok'
    case 'Failed': return 'crit'
    case 'Checking':
    case 'Pending': return 'info'
    case 'Selected': return 'neutral'
    default: return 'warn'
  }
}

/** O preço que "Publicar só as de R$ X" propõe: o que mais variações marcadas têm e, no empate, o menor (mesma regra do servidor). */
export function commonPrice(prices: number[]): number | null {
  if (prices.length === 0) return null
  const counts = new Map<number, number>()
  for (const p of prices) counts.set(p, (counts.get(p) ?? 0) + 1)
  return [...counts.entries()].sort((a, b) => b[1] - a[1] || a[0] - b[0])[0][0]
}

/** As variações marcadas que ficam com "Publicar só as de R$ X": só as daquele preço. */
export function keepPrice(variations: { productId: string; selected: boolean; price?: number | null }[], price: number): string[] {
  return variations.filter((v) => v.selected && v.price === price).map((v) => v.productId)
}
