import { searchConfiguratorItems } from '@/api/generated/bemaqui'
import type { TableDoc } from '@/api/generated/model'
import { ColumnKind } from '@/api/generated/model'
import type { ItemInfo } from './TableGrid'

/** Busca o item pelo código exato (maiúsculas e minúsculas iguais); nulo quando não existe entre os ativos. */
export async function resolveItemCode(code: string): Promise<{ id: string; info: ItemInfo } | null> {
  const found = await searchConfiguratorItems({ q: code })
  const hit = found.find((i) => i.code.toLowerCase() === code.toLowerCase())
  return hit ? { id: hit.id, info: { code: hit.code, name: hit.name, isActive: true } } : null
}

/** Resolve os códigos distintos das colunas de item de uma matriz colada; devolve `código em minúsculas → id` e o que for novo para a tela. */
export async function resolveItemColumns(matrix: string[][], columns: TableDoc['columns'], offset = 0): Promise<{ ids: Map<string, string | null>; infos: Map<string, ItemInfo> }> {
  const codes = new Set<string>()
  columns.forEach((column, c) => {
    if (column.kind !== ColumnKind.Item) return
    for (const line of matrix) {
      const raw = (line[c - offset] ?? '').trim()
      if (raw !== '') codes.add(raw)
    }
  })
  const ids = new Map<string, string | null>()
  const infos = new Map<string, ItemInfo>()
  await Promise.all([...codes].map(async (code) => {
    const hit = await resolveItemCode(code)
    ids.set(code.toLowerCase(), hit?.id ?? null)
    if (hit) infos.set(hit.id, hit.info)
  }))
  return { ids, infos }
}
