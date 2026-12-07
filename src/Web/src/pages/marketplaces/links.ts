import type { LinkTabCounts, SuggestionPreviewRow, UnlinkedWeight } from '@/api/generated/model'

/**
 * Textos e regras de tela do vínculo de anúncios (MKT-00e2). Diz-se Vínculo, Sem vínculo, Sugestão de vínculo, "Quase igual: confira" e Quantidade por unidade
 * vendida: nunca "mapeamento", "de-para" nem "listing".
 */
export type LinkTab = 'unlinked' | 'suggested' | 'linked' | 'issues'

export const LINK_TABS: { value: LinkTab; label: string; count: keyof LinkTabCounts; empty: string }[] = [
  { value: 'unlinked', label: 'Sem vínculo', count: 'unlinked', empty: 'Todos os anúncios têm vínculo ou sugestão. Bom trabalho!' },
  { value: 'suggested', label: 'Sugestão de vínculo', count: 'suggested', empty: 'Nenhuma sugestão esperando a sua conferência.' },
  { value: 'linked', label: 'Vinculados', count: 'linked', empty: 'Nenhum anúncio vinculado ainda.' },
  { value: 'issues', label: 'Com erro', count: 'withIssue', empty: 'Nenhum vínculo com erro. Tudo certo por aqui.' },
]

export const LINKS_ERROR_TITLE = 'Não foi possível carregar os vínculos'
export const UNITS_MESSAGE = 'Informe um número inteiro a partir de 1'
export const NEAR_LABEL = 'Quase igual: confira'
export const CHANNEL_FULFILLMENT = 'Enviado pelo canal'
export const CATALOG_LABEL = 'Catálogo'
export const STOCK_BY_ORIGIN = 'Estoque controlado por origem no canal'
/** Pendência do vínculo que não bate mais com o anúncio (MKT-01c CA 9 e 11): a ação é "Conferir vínculo", que só desvincula. */
export const LISTING_CHANGED_KIND = 'ListingChanged'
export const CHECK_LINK = 'Conferir vínculo'
export const DESKTOP_ONLY = 'Disponível no computador'

export const LINK_DICAS = {
  vinculo: 'Diz qual produto do seu cadastro é vendido em cada anúncio. Só o vínculo confirmado vale: é ele que, nas próximas etapas, baixa o estoque e envia estoque e preço.',
  quantidade: 'Se o anúncio vende uma caixa com 6, informe 6. Sempre um número inteiro.',
  quaseIgual: 'O SKU do anúncio e o código do produto só diferem em maiúsculas, minúsculas ou espaços. Confira antes de marcar: essa sugestão nunca vem marcada.',
  canal: 'O canal guarda e envia este anúncio. O vínculo serve para o pedido e o custo, e o anúncio nunca recebe estoque do sistema.',
  catalogo: 'Anúncio ligado à ficha de produto do canal, que concorre pela venda na página do produto. Vincule como qualquer outro: o anúncio comum e o de catálogo podem ter o mesmo produto.',
  origem: 'O canal controla o estoque deste anúncio por origem (depósito), e não pela quantidade do anúncio. O envio de estoque leva isso em conta numa próxima etapa.',
  mudou: 'O anúncio mudou no canal (uma variação saiu, ou o anúncio ganhou ou perdeu variações) e este vínculo não vale mais. Desvincule e vincule de novo a linha certa.',
} as const

/** A aba que abre: a da URL ou a primeira com contagem maior que zero (CA 20); sem nada, "Sem vínculo". */
export function initialTab(counts: LinkTabCounts, fromUrl?: string): LinkTab {
  const chosen = LINK_TABS.find((t) => t.value === fromUrl)
  if (chosen) return chosen.value
  return LINK_TABS.find((t) => counts[t.count] > 0)?.value ?? 'unlinked'
}

/** A próxima aba com pendência, para a aba vazia indicar o caminho (CA 21). "Vinculados" não é pendência. */
export function nextPendingTab(counts: LinkTabCounts, current: LinkTab): (typeof LINK_TABS)[number] | null {
  return LINK_TABS.find((t) => t.value !== current && t.value !== 'linked' && counts[t.count] > 0) ?? null
}

/** "21 anúncios sem vínculo respondem por 34% das suas vendas" (CA 17); sem dado de venda, nulo e a frase não aparece. */
export function weightPhrase(weight: UnlinkedWeight | null | undefined): string | null {
  if (!weight || weight.listings <= 0) return null
  const listings = weight.listings === 1 ? '1 anúncio sem vínculo responde' : `${weight.listings} anúncios sem vínculo respondem`
  return `${listings} por ${weight.percent}% das suas vendas`
}

/** Quantidade por unidade vendida como o servidor exige (S-4): só dígitos, inteira, de 1 ao teto. A tela confere antes; o servidor confere de novo. */
export function unitsError(text: string, max = 1000): string | null {
  const value = text.trim()
  if (!/^\d{1,9}$/.test(value)) return UNITS_MESSAGE
  const n = Number(value)
  return n >= 1 && n <= max ? null : UNITS_MESSAGE
}

/** As linhas marcadas de início (CA 5 e 7): só as exatas; "Quase igual" e conflito nunca. */
export function preselected(rows: SuggestionPreviewRow[]): Set<string> {
  return new Set(rows.filter((r) => r.preselected && r.linkId && !r.conflict).map((r) => r.linkId!))
}

/** "Marcar todas" marca só as exatas, nunca "Quase igual: confira" (CA 5). */
export const markAll = preselected

export const linkVerb = (n: number) => (n === 1 ? 'Vincular 1 anúncio' : `Vincular ${n} anúncios`)

/** Resultado do lote para o `aria-live` (CA 8). */
export function batchMessage(linked: number, failed: number): string {
  const done = linked === 1 ? '1 anúncio vinculado.' : `${linked} anúncios vinculados.`
  if (failed === 0) return done
  return `${done} ${failed === 1 ? '1 não pôde ser vinculado' : `${failed} não puderam ser vinculados`}: ver motivos`
}

/** "Copiar o código para o SKU do anúncio" (CA 19, U-15): explicação depois de copiar. */
export const copyHint = (channelName?: string | null) =>
  `Cole no campo SKU do anúncio, no ${channelName || 'canal'}. Na próxima importação o sistema sugere o vínculo sozinho.`

/** Teto do arquivo na tela; o servidor confere de novo (tamanho, conteúdo, linhas) e nunca avalia fórmula. */
export const MAX_SHEET_BYTES = 2 * 1024 * 1024
const XLSX_TYPE = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'

/** Confere o arquivo escolhido antes de enviar: só .xlsx e até 2 MB (CA 16). */
export function sheetFileError(file: Pick<File, 'name' | 'size' | 'type'>): string | null {
  if (!file.name.toLowerCase().endsWith('.xlsx') || (file.type && file.type !== XLSX_TYPE)) return 'Envie a planilha no formato .xlsx, a mesma que você exportou.'
  if (file.size > MAX_SHEET_BYTES) return 'A planilha passa de 2 MB. Divida em arquivos menores.'
  return null
}
