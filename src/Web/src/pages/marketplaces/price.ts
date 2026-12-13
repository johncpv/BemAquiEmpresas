import { CircleAlert, CircleCheck, CircleOff, CircleX, Clock, Eye, Ban, PauseCircle, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'
import { formatMoney } from '@/lib/format'

/**
 * Textos do preço publicado (MKT-00h). Diz-se **Publicado**, **Tabela da conta**, **Mínimo**, **Retido** e **Recusado pelo canal**; a chave é "Enviar preço".
 * Nunca "sincronização", custo nem margem.
 */
export const PRICE = {
  block: 'Preço publicado',
  published: 'Publicado',
  target: 'Tabela da conta',
  minimum: 'Mínimo',
  wouldPublish: 'Seria publicado',
  priceList: 'Tabela de preço',
  priceListHint: 'O preço publicado vem desta tabela, nunca abaixo do mínimo.',
  noPriceList: 'Esta conta ainda não tem tabela de preço',
  createList: 'Criar tabela desta conta',
  listMissing: 'A tabela de preço desta conta foi desativada: escolha outra.',
  saveList: 'Salvar tabela',
  listSaved: 'Tabela da conta salva',
  nextAfterList: 'Conferir os preços antes de publicar',
  turnOn: 'Ligar envio de preço',
  turnedOn: 'Envio de preço ligado',
  turnOff: 'Desligar',
  turnedOff: 'Envio de preço desligado',
  turnOffText: 'O sistema para de mandar preço a esta conta. O canal fica com o último preço enviado.',
  error: 'Não foi possível carregar o preço publicado',
  retry: 'Tentar de novo',
  resend: 'Reenviar preço',
  promotion: 'Promoção',
  changeList: 'Trocar tabela',
  listChanged: 'Tabela trocada',
  changeListTitle: 'Trocar a tabela de preço da conta',
  changeListText: 'Com "Enviar preço" ligada, a troca publica os preços da tabela nova. Confira a prévia antes. Sem a permissão de aprovar, as quedas desta troca ficam retidas até alguém aprovar.',
  resent: 'Reenviado: o preço volta para a fila',
  seeList: 'Ver tabela de preço',
  setMinimum: 'Definir o mínimo',
  adjustMinimum: 'Ajustar o mínimo',
  breaker: 'Limite de queda do preço',
  breakerHint: 'Queda maior que isto, em relação ao publicado, espera alguém aprovar. Alta nunca espera.',
  breakerField: 'Queda máxima sem aprovação (%)',
  breakerSaved: 'Limite salvo',
  saveBreaker: 'Salvar limite',
  breakerOnlyApprover: 'Só quem aprova os envios muda o limite.',
  heldTitle: 'Preços retidos',
  heldEmpty: 'Nenhum preço retido.',
  heldError: 'Não foi possível carregar os preços retidos',
  discardConfirm: 'O anúncio fica com o preço que já está no canal até o preço da tabela mudar de novo.',
  discarded: 'Descartado: o canal fica com o preço publicado',
} as const

export const PRICE_DICAS = {
  enviarPreco: 'Ligada, o preço de cada anúncio vinculado vem da tabela de preço da conta, vezes a quantidade por unidade vendida: um kit de 2 a R$ 45,50 sai por R$ 91,00. Nunca sai abaixo do mínimo nem sem mínimo cadastrado. Antes de ligar, a prévia mostra o que muda.',
  minimo: 'O menor preço permitido para o produto, definido na Precificação. Abaixo dele o sistema não chama o canal e o anúncio fica com o preço que tinha. Sem mínimo cadastrado, o preço não é publicado.',
  retido: 'Uma queda de preço que o sistema segurou antes de mandar ao canal: de R$ 100,00 para R$ 70,00 é 30%, acima do limite de 20%. Só sai quando alguém com a permissão de aprovar confere. Alta nunca fica retida.',
  recusado: 'O canal não aceitou o preço por uma regra dele (preço automático, promoção do canal ativa, faixa da categoria). Não é erro do sistema: ele só tenta de novo quando o preço ou o anúncio mudar, ou com "Reenviar preço".',
  limite: 'Com limite de 20%, um anúncio publicado a R$ 100,00 que iria para R$ 79,00 fica retido; para R$ 85,00, sai na hora. O limite vai de 1% ao teto e não pode ser desligado.',
} as const

export const money = (v: number | null | undefined) => (v === null || v === undefined ? '—' : formatMoney(v))

/** "−32%" ou "+12%" (sinal de menos tipográfico). */
export function signedPercent(value: number | null | undefined): string {
  if (value === null || value === undefined) return ''
  if (value > 0) return `+${value}%`
  return value < 0 ? `−${-value}%` : '0%'
}

/** "De R$ 89,90 para R$ 61,00 (−32%)" (retidos, CA 17). */
export function heldPhrase(from: number | null | undefined, to: number | null | undefined, percent: number | null | undefined): string {
  const pct = signedPercent(percent)
  return `De ${money(from)} para ${money(to)}${pct ? ` (${pct})` : ''}`
}

/**
 * Quedas seguidas somam (MKT-00h2): quando o maior publicado das últimas 24 h passa do publicado agora, o retido diz de onde a queda foi medida.
 */
export function heldPeakNote(peak: number | null | undefined, published: number | null | undefined): string | null {
  if (peak === null || peak === undefined) return null
  return `Quedas somadas nas últimas 24 h: o maior preço publicado foi ${money(peak)}; no canal agora: ${money(published)}.`
}

/** Prévia (MKT-00h2, revisão M4): a queda é medida contra o maior preço publicado nas últimas 24 h, quando ele passa do que está no canal. */
export function previewPeakNote(peak: number | null | undefined): string | null {
  if (peak === null || peak === undefined) return null
  return `Medida contra o maior preço publicado nas últimas 24 h: ${money(peak)}.`
}

interface Look { tone: StatusTone; label: string; Icon: LucideIcon }

/** Situação do preço publicado, sempre com ícone e texto (nunca só cor). */
export function priceLook(state: string): Look {
  switch (state) {
    case 'InSync': return { tone: 'ok', label: 'Em dia', Icon: CircleCheck }
    case 'Pending': return { tone: 'info', label: 'Aguardando envio', Icon: Clock }
    case 'Held': return { tone: 'warn', label: 'Retido: aguarda aprovação', Icon: PauseCircle }
    case 'BelowMinimum': return { tone: 'warn', label: 'Abaixo do mínimo, não atualizado', Icon: CircleAlert }
    case 'NoMinimum': return { tone: 'warn', label: 'Sem preço mínimo, não publicado', Icon: CircleAlert }
    case 'NoPrice': return { tone: 'warn', label: 'Sem preço na tabela', Icon: CircleAlert }
    case 'Rejected': return { tone: 'neutral', label: 'Recusado pelo canal', Icon: Ban }
    case 'Failed': return { tone: 'crit', label: 'Erro no envio', Icon: CircleX }
    case 'Discarded': return { tone: 'neutral', label: 'Descartado', Icon: CircleOff }
    case 'LinkIssue': return { tone: 'warn', label: 'Vínculo a conferir', Icon: CircleAlert }
    case 'Unlinked': return { tone: 'neutral', label: 'Sem vínculo', Icon: CircleAlert }
    case 'Off': return { tone: 'info', label: PRICE.wouldPublish, Icon: Eye }
    default: return { tone: 'info', label: PRICE.wouldPublish, Icon: Eye }
  }
}

/** Ações que levam à Precificação ou ao Catálogo conforme o estado (CA 10 a 12 e 21). */
export function priceActions(state: string): { seeList: boolean; minimum: 'set' | 'adjust' | null } {
  return {
    seeList: state === 'BelowMinimum' || state === 'NoPrice',
    minimum: state === 'NoMinimum' ? 'set' : state === 'BelowMinimum' ? 'adjust' : null,
  }
}

/** Limite de queda digitado: inteiro de 1 ao teto. */
/** Teto do limite de queda: nunca acima de 90%, qualquer que seja o que o servidor mandar (revisão B4). */
export const DROP_LIMIT_MAX = 90

/** O motivo do retido de preço (revisão A2): queda acima do limite ou lote acima do limite da conta. */
export function heldKindLabel(kind: string | null | undefined): string | null {
  if (kind === 'Drop') return 'Queda acima do limite'
  if (kind === 'Batch') return 'Lote acima do limite da conta'
  return null
}

export function parseDropLimit(text: string, ceilingFromServer: number): number | string {
  const ceiling = Math.min(ceilingFromServer, DROP_LIMIT_MAX)
  const t = text.trim().replace('%', '')
  if (!/^\d{1,3}$/.test(t)) return `Use um número inteiro de 1 a ${ceiling}.`
  const v = Number(t)
  if (v < 1 || v > ceiling) return `Use de 1% a ${ceiling}%. O limite não pode ser desligado.`
  return v
}
