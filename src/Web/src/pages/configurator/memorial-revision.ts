import type { MemorialComparisonChange, ComparisonLine, ConfigurationComparison } from '@/api/generated/model'

/** Dicas da revisão depois da visita técnica (CFG-04b). */
export const REVISION_DICAS = {
  revisar: 'Refaz o memorial com as medidas da visita técnica. A revisão nova nasce em sugestão e a validada continua valendo até você validar a nova. O contrato não muda.',
  vendido: 'O memorial vendido é o do contrato. A comparação mostra o que mudou em relação a ele, mesmo depois de duas ou três revisões.',
  regras: 'Quando o configurador ganhou uma revisão nova de regras, parte da diferença vem das regras e não das respostas. Aqui as duas causas aparecem separadas.',
  aditivo: 'Aditivo é o documento que muda o contrato. O sistema só avisa e abre o rascunho com as mudanças; o valor e o prazo são você que informa, e outra pessoa aprova.',
}

export const AMENDMENT_ACK = 'Sei que esta mudança pede aditivo'

const DESCRIPTION_MAX = 500

const unit = (c: MemorialComparisonChange) => (c.unit ? ` ${c.unit}` : '')

/** "Largura: 1000 mm → 1500 mm" (uma mudança comercial). */
export const changeText = (c: MemorialComparisonChange) => `${c.label}: ${c.before ?? '—'}${c.before ? unit(c) : ''} → ${c.after ?? '—'}${c.after ? unit(c) : ''}`

/** Descrição do rascunho do aditivo (CA 8): as mudanças comerciais; o valor e o prazo ficam para a pessoa informar. Cabe nos 500 caracteres do aditivo. */
export function amendmentDescription(number: string, revision: number, changes: readonly MemorialComparisonChange[]): string {
  const head = `Memorial ${number} rev. ${revision} (medidas da visita técnica) muda o que foi vendido`
  const full = changes.length > 0 ? `${head}: ${changes.map(changeText).join('; ')}.` : `${head}.`
  return full.length <= DESCRIPTION_MAX ? full : `${full.slice(0, DESCRIPTION_MAX - 1).trimEnd()}…`
}

/** Endereço do rascunho do aditivo com a descrição pronta (a página lê o parâmetro só no aditivo novo). */
export const newAmendmentSearch = (description: string) => ({ descricao: description })

/** "Regras do configurador: rev. 2 → rev. 3" (CA 4); vazio quando as regras são as mesmas. */
export const rulesText = (c: Pick<ConfigurationComparison, 'rulesChanged' | 'againstRulesRevision' | 'rulesRevision'>): string | null =>
  c.rulesChanged ? `Regras do configurador: rev. ${c.againstRulesRevision} → rev. ${c.rulesRevision}` : null

const CAUSE: Record<string, string> = {
  answers: 'A diferença vem das respostas.',
  rules: 'A diferença vem das regras do configurador, não das respostas.',
  both: 'A diferença vem das respostas e das regras do configurador.',
  none: 'Nada mudou.',
}
export const causeText = (cause: string) => CAUSE[cause] ?? CAUSE.none

const LINE_KIND: Record<string, string> = { added: 'Nova', removed: 'Removida', quantity: 'Quantidade diferente' }
export const lineKindText = (kind: string) => LINE_KIND[kind] ?? kind

/** "10 → 12 un" / "— → 12 un" / "10 → —". */
export function lineQuantityText(l: Pick<ComparisonLine, 'before' | 'after' | 'unitCode'>): string {
  const q = (v: number | null | undefined) => (v === null || v === undefined ? '—' : v.toLocaleString('pt-BR', { maximumFractionDigits: 4 }))
  return `${q(l.before)} → ${q(l.after)}${l.unitCode ? ` ${l.unitCode}` : ''}`
}

/**
 * A BOM criada de uma revisão anterior do memorial (CA 10 e 11): há revisão mais nova validada quando a revisão de origem da BOM é menor que a do memorial
 * vigente (o mesmo número). Sem origem (BOM que não veio do memorial), não há aviso.
 */
export function hasNewerMemorial(origin: { number: string; revision: number } | null | undefined, offer: { number: string; revision: number } | null | undefined): boolean {
  return !!origin && !!offer && origin.number === offer.number && origin.revision < offer.revision
}
