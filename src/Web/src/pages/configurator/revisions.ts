import type { RevisionSummary } from '@/api/generated/model'

/** A revisão anterior à dada (a de número menor mais próxima), ou `undefined` na primeira. */
export const previousRevision = (revisions: readonly RevisionSummary[], id: string): RevisionSummary | undefined => {
  const sorted = [...revisions].sort((a, b) => a.revision - b.revision)
  const index = sorted.findIndex((r) => r.id === id)
  return index > 0 ? sorted[index - 1] : undefined
}

/** Texto da contagem do resumo da comparação ("2 entram, 1 sai, 4 mudam"). */
export function countsText(added: number, removed: number, changed: number): string {
  if (added + removed + changed === 0) return 'nada mudou'
  return [added > 0 ? `${added} ${added === 1 ? 'entra' : 'entram'}` : '', removed > 0 ? `${removed} ${removed === 1 ? 'sai' : 'saem'}` : '', changed > 0 ? `${changed} ${changed === 1 ? 'muda' : 'mudam'}` : ''].filter(Boolean).join(', ')
}
