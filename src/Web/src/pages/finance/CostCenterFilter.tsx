import { ChipGroup } from '@/components/form/choice'
import { Dica } from '@/help/Dica'
import { centersSummary, COST_CENTER_DICA, NONE, NONE_LABEL, useCostCenterOptions } from './cost-center-filter'

/**
 * Filtro "Centro de custo" (FIN-11 CA 1 e 3): um ou mais centros e "Sem centro de custo". Tenant sem centro de custo não vê o filtro
 * (CA 5: nada muda na tela).
 */
export function CostCenterFilter({ value, onChange }: { value: string[]; onChange: (value: string[]) => void }) {
  const { centers, names } = useCostCenterOptions(value)
  if (centers.length === 0) return null
  const options = [...centers.map((c) => ({ value: c.id, label: `${c.code} ${c.name}` })), { value: NONE, label: NONE_LABEL }]
  return (
    <details className="relative text-sm">
      <summary className="flex min-h-11 cursor-pointer list-none flex-col justify-end gap-1 sm:min-h-0">
        <span className="flex items-center font-medium">Centro de custo<Dica nome="Centro de custo" texto={COST_CENTER_DICA} /></span>
        <span className="inline-flex min-h-9 items-center rounded-md border border-input bg-card px-3 text-sm">{centersSummary(value, names)}</span>
      </summary>
      <div className="absolute left-0 z-20 mt-1 w-[min(32rem,90vw)] space-y-2 rounded-md border border-border bg-popover p-3 shadow-md">
        <ChipGroup legend="Mostrar só" options={options} value={value} onChange={onChange} />
        {value.length > 0 ? <button type="button" onClick={() => onChange([])} className="min-h-11 text-sm font-semibold text-primary underline sm:min-h-0">Todos os centros</button> : null}
      </div>
    </details>
  )
}
