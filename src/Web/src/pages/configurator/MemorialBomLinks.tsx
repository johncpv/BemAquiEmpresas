import { Link } from '@tanstack/react-router'
import { useListBomMemorialLinks } from '@/api/generated/bemaqui'
import type { ConfigurationView } from '@/api/generated/model'
import { useCan } from '@/pages/use-can'
import { bomLinkLabel } from '../engineering/boms/memorial-bom'

/**
 * Memorial validado de item de projeto (CFG-04a CA 20): o atalho para a BOM da OS do item, composto no front pela leitura da Engenharia (o Configurador
 * não conhece a Engenharia). Só com engineering.view; sem OS do item, não aparece.
 */
export function MemorialBomLinks({ view }: { view: ConfigurationView }) {
  const canSee = useCan('engineering.view')
  const enabled = canSee && view.status === 'Validated' && !!view.projectId && !!view.projectItemId
  const query = useListBomMemorialLinks({ projectId: view.projectId ?? '', projectItemId: view.projectItemId ?? '' }, { query: { enabled } })
  if (!enabled || !query.data || query.data.length === 0) return null
  return (
    <nav aria-label="BOM da OS do item" className="mb-4 flex flex-wrap items-center gap-2 rounded-md border border-border bg-card px-3 py-2 text-sm">
      <span className="text-muted-foreground">Próximo passo:</span>
      {query.data.map((l) => (
        <Link key={l.productionOrderId} to={'/app/producao/os/$id' as never} params={{ id: l.productionOrderId } as never} search={{ aba: 'bom' } as never}
          className="font-semibold text-primary hover:underline">{bomLinkLabel(l, view.id ?? '')}</Link>
      ))}
    </nav>
  )
}
