/** MKT-00k2: regras puras da devolução de venda fora do caixa (pedido pago fora): motivos, resumo do efeito, próximo passo e textos. */

export const LOSS_REASONS = [
  { code: 'Damaged', label: 'avariada' },
  { code: 'Incomplete', label: 'incompleta' },
  { code: 'Used', label: 'usada ou sem embalagem' },
  { code: 'WrongItem', label: 'outro produto' },
  { code: 'Other', label: 'outro motivo' },
] as const

export type LossReason = (typeof LOSS_REASONS)[number]['code']

export const lossLabel = (code: string | null | undefined) => LOSS_REASONS.find((r) => r.code === code)?.label ?? 'outro motivo'

export const RETURN_DICAS = {
  naoVolta: 'A peça que não pode ser vendida de novo (avariada, incompleta, usada). Ela fica registrada como perda da devolução: entra e sai do estoque na mesma hora, sem aumentar o disponível.',
  reembolso: 'O dinheiro volta ao comprador pelo canal, não pelo sistema. Aqui não nasce reembolso, vale-troca, estorno no cartão nem saída de caixa: o efeito aparece no próximo repasse.',
  local: 'Onde a mercadoria que volta dá entrada. Vem com o local do pedido; troque se ela foi guardada em outro lugar.',
}

export const RETURNS_EMPTY = 'Nenhuma devolução registrada neste pedido.'
export const RETURNS_ERROR = 'Não foi possível carregar a devolução'

/** Destino escolhido para uma linha (e, no kit, por componente). */
export interface Decision {
  restock: boolean
  lossReason: LossReason | null
  note: string
  components?: Record<string, { restock: boolean; lossReason: LossReason | null }>
}

const qty = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 4 })

/** Como o estoque trata o item (o mesmo do servidor): entra pelo motor, fica para o estoquista (lote ou série) ou não mexe (serviço). */
export type StockHandling = 'Stock' | 'Manual' | 'None'

/** Linha para o resumo: quantidade, como o estoque a trata e, no kit, os componentes (quanto vai por kit). */
export interface SummaryLine {
  saleLineId: string
  description: string
  quantity: number
  handling?: string
  kit?: { itemId: string; description: string; quantityPerKit: number; handling?: string }[] | null
}

/**
 * "3 unidades voltam ao estoque do Depósito. 1 não volta: avariada. 1 fica para o estoquista lançar (lote ou série)." O mesmo texto que o servidor grava
 * (OrderSaleReturnService.Summary): no kit, componente a componente; lote ou série não conta como entrada; serviço não aparece.
 */
export function effectSummary(lines: SummaryLine[], decisions: Record<string, Decision>, locationName: string): string {
  let back = 0
  let manual = 0
  const lost = new Map<string, number>()
  const add = (n: number, handling: string | undefined, restock: boolean, reason: string | null) => {
    if (handling === 'None') return
    if (handling === 'Manual') { manual += n; return }
    if (restock) { back += n; return }
    const key = reason ?? 'Other'
    lost.set(key, (lost.get(key) ?? 0) + n)
  }
  for (const l of lines) {
    const d = decisions[l.saleLineId] ?? { restock: true, lossReason: null, note: '' }
    if (l.kit && l.kit.length > 0) {
      for (const c of l.kit) {
        const comp = d.components?.[c.itemId] ?? { restock: true, lossReason: null }
        add(round4(c.quantityPerKit * l.quantity), c.handling ?? 'Stock', comp.restock, comp.lossReason)
      }
    } else {
      add(l.quantity, l.handling ?? 'Stock', d.restock, d.lossReason)
    }
  }
  const parts: string[] = []
  if (back > 0) parts.push(`${qty(back)} ${back === 1 ? 'unidade volta' : 'unidades voltam'} ao estoque do ${locationName}.`)
  for (const [reason, n] of lost) parts.push(`${qty(n)} não ${n === 1 ? 'volta' : 'voltam'}: ${lossLabel(reason)}.`)
  if (manual > 0) parts.push(`${qty(manual)} ${manual === 1 ? 'fica' : 'ficam'} para o estoquista lançar (lote ou série).`)
  return parts.length === 0 ? 'Nada entra no estoque.' : parts.join(' ')
}

const round4 = (n: number) => Math.round(n * 10000) / 10000

/** Itens (ou componentes do kit) com lote ou série: não entram por aqui; o estoquista lança pelo Estoque. Aviso antes de confirmar. */
export function manualItems(lines: SummaryLine[]): string[] {
  const names: string[] = []
  for (const l of lines) {
    if (l.kit && l.kit.length > 0) {
      for (const c of l.kit) if (c.handling === 'Manual') names.push(`${c.description} (${l.description})`)
    } else if (l.handling === 'Manual') names.push(l.description)
  }
  return names
}

function needsNote(d: Decision): boolean {
  const comps = Object.values(d.components ?? {})
  return comps.length > 0 ? comps.some((c) => !c.restock && c.lossReason === 'Other') : !d.restock && d.lossReason === 'Other'
}

/** O que falta para "Dar entrada": cada linha que não volta precisa do motivo ("Outro motivo" pede o texto). Nulo quando pode confirmar. */
export function missingReason(lines: { saleLineId: string; description: string }[], decisions: Record<string, Decision>): string | null {
  for (const l of lines) {
    const d = decisions[l.saleLineId]
    if (!d) continue
    const comps = Object.values(d.components ?? {})
    const lacking = comps.length > 0 ? comps.some((c) => !c.restock && !c.lossReason) : !d.restock && !d.lossReason
    if (lacking) return `${l.description}: escolha o motivo de "Não volta".`
    if (needsNote(d) && !d.note.trim()) return `${l.description}: escreva o motivo de "Não volta".`
    if (/[<>]/.test(d.note)) return `${l.description}: o motivo não pode ter < nem >.`
  }
  return null
}

/** Corpo de "Dar entrada": local e destino por linha (no kit, por componente). */
export function completeBody(locationId: string | null, lines: { saleLineId: string }[], decisions: Record<string, Decision>) {
  return {
    locationId,
    lines: lines.map((l) => {
      const d = decisions[l.saleLineId] ?? { restock: true, lossReason: null, note: '' }
      const comps = Object.entries(d.components ?? {})
      return {
        // No kit, o componente sem escolha volta (como a tela mostra); o destino da linha sai dos componentes no servidor.
        saleLineId: l.saleLineId, restock: comps.length > 0 ? true : d.restock, lossReason: comps.length > 0 || d.restock ? null : d.lossReason, note: d.note.trim() || null,
        components: comps.length > 0 ? comps.map(([itemId, c]) => ({ itemId, restock: c.restock, lossReason: c.restock ? null : c.lossReason })) : null,
      }
    }),
  }
}

/** Próximo passo depois de "Dar entrada" (CA 18). */
export function returnNextStepLabel(step: string): string {
  return step === 'issue_return_invoice' ? 'Emitir nota de devolução' : 'Ver repasses'
}

/** Situação da devolução com texto (a cor nunca vem sozinha). */
export function returnStatusChip(status: string): { label: string; tone: 'ok' | 'info' | 'neutral' } {
  if (status === 'Completed') return { label: 'Concluída', tone: 'ok' }
  if (status === 'Requested') return { label: 'Em registro', tone: 'info' }
  return { label: 'Descartada', tone: 'neutral' }
}
