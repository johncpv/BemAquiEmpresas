import { describe, expect, it } from 'vitest'
import type { RevisionSummary } from '@/api/generated/model'
import { countsText, previousRevision } from './revisions'

const rev = (id: string, revision: number) => ({ id, revision }) as RevisionSummary

describe('comparar revisões', () => {
  it('a anterior é a de número menor mais próxima; a primeira não tem', () => {
    const list = [rev('c', 3), rev('a', 1), rev('b', 2)]
    expect(previousRevision(list, 'c')?.id).toBe('b')
    expect(previousRevision(list, 'a')).toBeUndefined()
  })

  it('o resumo conta em português e diz quando nada mudou', () => {
    expect(countsText(2, 1, 4)).toBe('2 entram, 1 sai, 4 mudam')
    expect(countsText(0, 0, 0)).toBe('nada mudou')
  })
})
