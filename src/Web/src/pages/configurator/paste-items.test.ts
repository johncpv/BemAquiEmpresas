import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { ColumnDoc } from '@/api/generated/model'
import { resolveItemColumns } from './paste-items'

const resolve = vi.fn(async ({ codes }: { codes: string[] }) => codes.filter((c) => c !== 'NAO').map((c) => ({ id: `id-${c}`, code: c, name: `Nome ${c}`, unitCode: 'UN' })))
vi.mock('@/api/generated/bemaqui', () => ({ resolveConfiguratorItems: (input: { codes: string[] }) => resolve(input) }))

const columns = [
  { id: null, key: 'item', label: 'Item', kind: 'Item', role: 'Lookup', unitLabel: null },
  { id: null, key: 'valor', label: 'Valor', kind: 'Number', role: 'Value', unitLabel: null },
] as ColumnDoc[]

describe('resolveItemColumns (colagem da planilha)', () => {
  beforeEach(() => { resolve.mockClear() })

  it('manda os códigos distintos em lotes de 100 e marca como nulo o que não voltou', async () => {
    const matrix = Array.from({ length: 250 }, (_, i) => [`C${i % 230}`, '1']).concat([['NAO', '2']])
    const { ids, infos } = await resolveItemColumns(matrix, columns)
    expect(resolve).toHaveBeenCalledTimes(3)
    expect(resolve.mock.calls.every(([input]) => input.codes.length <= 100)).toBe(true)
    expect(ids.get('c5')).toBe('id-C5')
    expect(ids.get('nao')).toBeNull()
    expect(infos.get('id-C5')?.name).toBe('Nome C5')
  })

  it('matriz acima de 2.000 linhas não consulta nada', async () => {
    const matrix = Array.from({ length: 2001 }, (_, i) => [`C${i}`, '1'])
    const { ids } = await resolveItemColumns(matrix, columns)
    expect(resolve).not.toHaveBeenCalled()
    expect(ids.size).toBe(0)
  })
})
