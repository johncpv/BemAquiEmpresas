import type { SupplyMode, SupplyModeBatchPreview } from '@/api/generated/model'

/** Itens por vez na ação em lote (CFG-05a CA 3); o servidor recusa acima disso. */
export const MAX_SUPPLY_BATCH = 500

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`

/**
 * Textos do diálogo "Marcar como fabricado / comprado" (CFG-05a CA 3). Ao marcar Fabricado, a prévia diz quantas linhas da solicitação de compra
 * automática saem e de quais solicitações, e quantas ficam (editadas à mão ou já cotadas) para a pessoa decidir.
 */
export function supplyBatchCopy(mode: SupplyMode, preview: SupplyModeBatchPreview | null, selected: number, failed = false) {
  const make = mode === 'Make'
  const changing = preview?.willChange ?? selected
  const staying = preview?.linesStaying ?? 0
  const numbers = preview?.requestNumbers ?? []
  const requests = make && numbers.length > 0
    ? `Saem das solicitações: ${numbers.join(', ')}.${staying > 0 ? ` ${plural(staying, 'linha continua', 'linhas continuam')} nas solicitações: a compra já foi cotada ou editada, e você decide se compra ou cancela.` : ''}`
    : make && staying > 0 ? `${plural(staying, 'linha continua', 'linhas continuam')} nas solicitações: a compra já foi cotada ou editada, e você decide se compra ou cancela.` : null
  return {
    verb: make ? 'Marcar como fabricado' : 'Marcar como comprado',
    button: make ? 'Marcar como fabricado' : 'Marcar como comprado',
    done: make ? 'Marcados como fabricado' : 'Marcados como comprado',
    title: make ? `Marcar ${plural(changing, 'item', 'itens')} como fabricado?` : `Marcar ${plural(changing, 'item', 'itens')} como comprado?`,
    description: make
      ? 'A falta destes itens deixa de virar solicitação de compra e passa a aparecer em Produção, Fabricados em falta. Quem compra é avisado de toda linha que sair.'
      : 'A falta destes itens volta a virar solicitação de compra, como antes.',
    preconditions: [
      selected > MAX_SUPPLY_BATCH
        ? { ok: false, text: `Você marcou ${selected} itens e o limite é ${MAX_SUPPLY_BATCH} por vez. Desmarque alguns ou aplique em partes.` }
        : { ok: selected > 0, text: 'Marque ao menos um item.' },
      ...(failed ? [{ ok: false, text: 'Não foi possível calcular o impacto. Feche e abra de novo; se persistir, confira a conexão e tente mais tarde.' }]
        : selected > 0 && selected <= MAX_SUPPLY_BATCH && !preview ? [{ ok: false, text: 'Calculando o impacto…' }] : []),
      ...(preview ? [{ ok: preview.willChange > 0, text: 'Os itens marcados já estão assim: nada a mudar.' }] : []),
    ],
    requests,
  }
}
