import { resolveConfiguratorItems } from '@/api/generated/bemaqui'
import type { TableDoc } from '@/api/generated/model'
import { ColumnKind } from '@/api/generated/model'
import { LIMITS } from './configurator'
import type { ItemInfo } from './TableGrid'

/** Códigos por chamada de `POST /configurator/items/resolve` (o teto do servidor). */
const BATCH = 100

/**
 * Resolve os códigos distintos das colunas de item de uma matriz colada, em lotes de {@link BATCH} (uma chamada por lote, em sequência);
 * devolve `código em minúsculas → id` (nulo se não existe entre os ativos) e o que for novo para a tela. Matriz acima do limite de linhas
 * da tabela não consulta nada: a tela já recusa a colagem.
 */
export async function resolveItemColumns(matrix: string[][], columns: TableDoc['columns'], offset = 0): Promise<{ ids: Map<string, string | null>; infos: Map<string, ItemInfo> }> {
  const ids = new Map<string, string | null>()
  const infos = new Map<string, ItemInfo>()
  if (matrix.length > LIMITS.rows) return { ids, infos }
  const codes = new Set<string>()
  columns.forEach((column, c) => {
    if (column.kind !== ColumnKind.Item) return
    for (const line of matrix) {
      const raw = (line[c - offset] ?? '').trim()
      if (raw !== '') codes.add(raw)
    }
  })
  const all = [...codes]
  for (let i = 0; i < all.length; i += BATCH) {
    const batch = all.slice(i, i + BATCH)
    const found = await resolveConfiguratorItems({ codes: batch })
    for (const code of batch) {
      const hit = found.find((f) => f.code === code)
      ids.set(code.toLowerCase(), hit?.id ?? null)
      if (hit) infos.set(hit.id, { code: hit.code, name: hit.name, isActive: true })
    }
  }
  return { ids, infos }
}
