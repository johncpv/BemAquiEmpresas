import { Link, useNavigate } from '@tanstack/react-router'
import { getConfiguration, reviseConfiguration, useGetProjectSpecification } from '@/api/generated/bemaqui'
import type { ProjectSpecification, ProjectSpecificationItem } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatInstantDate } from '@/lib/format'
import { amendmentDescription, newAmendmentSearch, REVISION_DICAS } from '../configurator/memorial-revision'
import { memorialPath } from '../configurator/memorial'

const warnNote = 'rounded-md border border-l-4 border-warn-soft border-l-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink'

/**
 * Bloco "Especificação" do Projeto 360 (CFG-04b CA 1, 7 e 8): o memorial validado de cada item, "Revisar depois da visita técnica" para quem aprova memoriais e a
 * faixa "O memorial mudou o que foi vendido. Aditivo pendente." com o atalho para o aditivo. Sem memorial validado no projeto (ou sem o módulo), não aparece.
 */
export function ProjectSpecificationBlock({ projectId }: { projectId: string }) {
  const query = useGetProjectSpecification(projectId)
  if (query.isPending) return <Skeleton className="h-16" />
  if (query.isError) return <ErrorState title="Não foi possível carregar a especificação." message="O restante do projeto segue igual. Tente de novo." onRetry={() => void query.refetch()} />
  const spec = query.data
  if (spec.items.length === 0) return null
  return (
    <section aria-label="Especificação" className="space-y-3 rounded-md border border-border bg-card p-4">
      <h2 className="text-sm font-semibold">Especificação<Dica nome="Revisar depois da visita técnica" texto={REVISION_DICAS.revisar} /></h2>
      {spec.amendmentPending ? <PendingNotice spec={spec} /> : null}
      <ul className="divide-y divide-border text-sm">
        {spec.items.map((item) => <ItemRow key={item.projectItemId} item={item} canRevise={spec.canRevise} />)}
      </ul>
    </section>
  )
}

function PendingNotice({ spec }: { spec: ProjectSpecification }) {
  const pending = spec.items.find((i) => i.amendmentPending)
  if (!pending) return null
  return (
    <p role="note" className={warnNote}>
      O memorial mudou o que foi vendido. Aditivo pendente.{' '}
      <Link to={memorialPath(pending.configurationId) as never} className="font-semibold underline">Ver o que mudou</Link>
      {spec.canCreateAmendment ? (
        <> · <Link to={'/app/contratos/$id/aditivos/$aditivoId' as never} params={{ id: spec.contractId, aditivoId: 'novo' } as never}
          search={newAmendmentSearch(amendmentDescription(pending.number, pending.revision, [])) as never} className="font-semibold underline">Criar aditivo</Link></>
      ) : null}
    </p>
  )
}

function ItemRow({ item, canRevise }: { item: ProjectSpecificationItem; canRevise: boolean }) {
  const navigate = useNavigate()
  const { options, renew } = useIdempotencyKey()
  return (
    <li className="flex flex-wrap items-center justify-between gap-2 py-2">
      <span>
        <b>{item.description}</b> · <Link to={memorialPath(item.configurationId) as never} className="font-semibold text-primary hover:underline">{item.number} rev. {item.revision}</Link>
        <span className="text-muted-foreground"> · validado{item.validatedByName ? ` por ${item.validatedByName}` : ''} em {formatInstantDate(item.validatedAt)}</span>
        {item.commercialChanged ? <span className="ml-2"><StatusChip tone="warn">Muda o que foi vendido</StatusChip></span> : null}
      </span>
      {canRevise ? (
        <ConfirmDialog verb="Revisar depois da visita técnica" done="Revisão criada" title={`Revisar ${item.number} depois da visita técnica?`}
          description="Cria a revisão seguinte, em sugestão, com as respostas copiadas, e abre as medidas estimadas para você informar. A revisão validada continua valendo até a nova ser validada. O contrato não muda."
          trigger={<button type="button" className="rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">Revisar depois da visita técnica</button>}
          onConfirm={async () => {
            const current = await getConfiguration(item.configurationId)
            const next = await reviseConfiguration(item.configurationId, { version: current.version }, options)
            renew()
            void navigate({ to: memorialPath(next.id!) } as never)
          }} />
      ) : null}
    </li>
  )
}
