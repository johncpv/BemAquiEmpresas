import { useMemo } from 'react'
import { useListCostCenters } from '@/api/generated/bemaqui'
import { sortKey } from './chart'

/**
 * Filtro por centro de custo do DRE e do fluxo de caixa (FIN-11). Na URL (`centros`) e na API (`costCenters`), os ids separados por
 * vírgula e `none` para "Sem centro de custo". Cada centro leva os filhos (a soma é feita no servidor).
 */
export const NONE = 'none'
export const NONE_LABEL = 'Sem centro de custo'

export const COST_CENTER_DICA =
  'Mostra só os documentos dos centros escolhidos (cada centro com os filhos). "Sem centro de custo" junta os títulos e lançamentos sem centro.'

/** "a,none" → ["a", "none"], sem vazios nem repetidos. */
export function parseCenters(param: string | undefined | null): string[] {
  if (!param) return []
  return [...new Set(param.split(',').map((s) => s.trim()).filter(Boolean))]
}

/** ["a", "none"] → "a,none"; vazio → undefined (sem filtro, sai da URL). */
export function serializeCenters(values: string[]): string | undefined {
  return values.length === 0 ? undefined : values.join(',')
}

/** Rótulo do filtro: "Todos os centros", o nome do centro ou "3 centros". */
export function centersSummary(values: string[], names: Map<string, string>): string {
  if (values.length === 0) return 'Todos os centros'
  if (values.length === 1) return values[0] === NONE ? NONE_LABEL : names.get(values[0]) ?? '1 centro'
  return `${values.length} centros`
}

/** Centros de custo do tenant (ativos e os já escolhidos), na ordem do código. Vazio: o tenant não usa centro de custo (CA 5). */
export function useCostCenterOptions(selected: string[] = []) {
  const query = useListCostCenters()
  const key = selected.join(',')
  const centers = useMemo(
    () => (query.data ?? []).filter((c) => c.isActive || key.split(',').includes(c.id)).sort((a, b) => sortKey(a.code).localeCompare(sortKey(b.code))),
    [query.data, key],
  )
  const names = useMemo(() => new Map(centers.map((c) => [c.id, `${c.code} ${c.name}`])), [centers])
  return { centers, names, isPending: query.isPending }
}
