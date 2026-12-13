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

/** "3 unidades voltam ao estoque do Depósito. 1 não volta: avariada." (o mesmo texto que o servidor grava). */
export function effectSummary(lines: { saleLineId: string; quantity: number }[], decisions: Record<string, Decision>, locationName: string): string {
  const back = lines.filter((l) => lineRestocks(decisions[l.saleLineId])).reduce((s, l) => s + l.quantity, 0)
  const parts: string[] = []
  if (back > 0) parts.push(`${qty(back)} ${back === 1 ? 'unidade volta' : 'unidades voltam'} ao estoque do ${locationName}.`)
  const lost = new Map<string, number>()
  for (const l of lines) {
    const d = decisions[l.saleLineId]
    if (d && !lineRestocks(d)) {
      const reason = lineReason(d) ?? 'Other'
      lost.set(reason, (lost.get(reason) ?? 0) + l.quantity)
    }
  }
  for (const [reason, n] of lost) parts.push(`${qty(n)} não ${n === 1 ? 'volta' : 'voltam'}: ${lossLabel(reason)}.`)
  if (lines.some((l) => { const d = decisions[l.saleLineId]; return d && lineRestocks(d) && Object.values(d.components ?? {}).some((c) => !c.restock) })) parts.push('Kit com componente que não volta.')
  return parts.length === 0 ? 'Nada entra no estoque.' : parts.join(' ')
}

/** A linha volta quando ela (ou, no kit, todos os componentes) volta. */
export function lineRestocks(d: Decision | undefined): boolean {
  if (!d) return true
  const comps = Object.values(d.components ?? {})
  return comps.length > 0 ? comps.every((c) => c.restock) : d.restock
}

function lineReason(d: Decision): string | null {
  const comps = Object.values(d.components ?? {})
  return comps.length > 0 ? comps.find((c) => !c.restock)?.lossReason ?? null : d.lossReason
}

/** O que falta para "Dar entrada": cada linha que não volta precisa do motivo ("Outro motivo" pede o texto). Nulo quando pode confirmar. */
export function missingReason(lines: { saleLineId: string; description: string }[], decisions: Record<string, Decision>): string | null {
  for (const l of lines) {
    const d = decisions[l.saleLineId]
    if (!d) continue
    const comps = Object.values(d.components ?? {})
    const lacking = comps.length > 0 ? comps.some((c) => !c.restock && !c.lossReason) : !d.restock && !d.lossReason
    if (lacking) return `${l.description}: escolha o motivo de "Não volta".`
    if (!lineRestocks(d) && lineReason(d) === 'Other' && !d.note.trim()) return `${l.description}: escreva o motivo de "Não volta".`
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
        saleLineId: l.saleLineId, restock: lineRestocks(d), lossReason: lineRestocks(d) ? null : lineReason(d), note: d.note.trim() || null,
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
