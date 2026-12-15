import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useCompareConfiguration, useGetContract, useGetProject } from '@/api/generated/bemaqui'
import type { ConfigurationComparison, ConfigurationView } from '@/api/generated/model'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { soldMemorial } from '../engineering/boms/memorial-bom'
import { amendmentDescription, causeText, changeText, lineKindText, lineQuantityText, newAmendmentSearch, REVISION_DICAS, rulesText } from './memorial-revision'

const card = 'rounded-md border border-border bg-card p-4'
type Against = 'sold' | 'previous'

/**
 * O que a revisão do memorial mudou (CFG-04b CA 2, 4, 5 e 8): lado a lado com o memorial vendido (o do contrato) e com a revisão anterior, com as respostas, a
 * especificação e a lista de materiais, separando o que veio das respostas do que veio das regras. Se a revisão muda o que foi vendido, avisa e oferece "Criar
 * aditivo" (rascunho com as mudanças; valor e prazo ficam para a pessoa). A composição com o Comercial é feita aqui, no front (A-12). Sem custo.
 */
export function MemorialComparison({ view }: { view: ConfigurationView }) {
  const canProjects = useCan('projects.view')
  const canAmend = useCan('projects.edit')
  const withProject = canProjects && !!view.projectId && !!view.projectItemId
  const project = useGetProject(view.projectId ?? '', { query: { enabled: withProject } })
  const contract = useGetContract(project.data?.contractId ?? '', { query: { enabled: withProject && !!project.data?.contractId } })
  const sequence = project.data?.items.find((i) => i.id === view.projectItemId)?.sequence
  const sold = withProject ? soldMemorial(contract.data?.snapshot, sequence) : null
  const soldRevision = sold && sold.rootId === view.rootId && sold.revision !== view.revision ? sold.revision : null
  const hasPrevious = view.revision > 0
  const [against, setAgainst] = useState<Against>(soldRevision !== null ? 'sold' : 'previous')
  const showing: Against = against === 'sold' && soldRevision === null ? 'previous' : against
  const previous = useCompareConfiguration(view.id ?? '', undefined, { query: { enabled: !!view.id && hasPrevious && showing === 'previous' } })
  const vsSold = useCompareConfiguration(view.id ?? '', { revision: soldRevision ?? 0 }, { query: { enabled: !!view.id && soldRevision !== null } })
  const active = showing === 'sold' ? vsSold : previous
  const amendment = view.commercialChanged && !!view.projectId

  if (!hasPrevious && soldRevision === null) return null
  return (
    <section aria-label="O que mudou" className={cn(card, 'mb-4 space-y-3')}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-sm font-semibold">O que mudou<Dica nome="Comparação" texto={REVISION_DICAS.vendido} /></h2>
        <div role="group" aria-label="Comparar com" className="flex gap-1 text-sm">
          {soldRevision !== null ? <Toggle on={showing === 'sold'} onClick={() => setAgainst('sold')}>Em relação ao vendido (rev. {soldRevision})</Toggle> : null}
          {hasPrevious ? <Toggle on={showing === 'previous'} onClick={() => setAgainst('previous')}>Em relação à revisão anterior</Toggle> : null}
        </div>
      </div>
      {amendment ? <AmendmentNotice view={view} soldChanges={vsSold.data} contractId={project.data?.contractId} contractActive={contract.data?.status === 'Active'} canAmend={canAmend} /> : null}
      {active.isPending ? <Skeleton className="h-24" /> : active.isError ? <ErrorState title="Não foi possível carregar a comparação." message="Tente de novo; o memorial continua o mesmo." onRetry={() => void active.refetch()} /> : <ComparisonBody data={active.data} />}
    </section>
  )
}

function Toggle({ on, onClick, children }: { on: boolean; onClick: () => void; children: React.ReactNode }) {
  return <button type="button" aria-pressed={on} onClick={onClick} className={cn('rounded-md border px-3 py-1.5 font-semibold', on ? 'border-primary bg-primary-soft text-foreground' : 'border-border bg-card text-muted-foreground')}>{children}</button>
}

/** "Esta mudança altera o que foi vendido" (CA 5): as respostas que mudam o vendido, com o valor vendido e o novo, e "Criar aditivo" (CA 8) para quem pode. */
function AmendmentNotice({ view, soldChanges, contractId, contractActive, canAmend }: {
  view: ConfigurationView; soldChanges: ConfigurationComparison | undefined; contractId: string | undefined; contractActive: boolean; canAmend: boolean
}) {
  const changes = soldChanges?.commercialChanges ?? []
  return (
    <div role="note" className="space-y-2 rounded-md border border-l-4 border-warn-soft border-l-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
      <p className="flex flex-wrap items-center gap-2 font-semibold">Esta mudança altera o que foi vendido<Dica nome="Aditivo" texto={REVISION_DICAS.aditivo} /></p>
      {changes.length > 0 ? (
        <table className="w-full text-sm">
          <thead><tr className="text-left"><th scope="col">Pergunta</th><th scope="col">Vendido</th><th scope="col">Novo</th></tr></thead>
          <tbody className="tabular-nums">
            {changes.map((c) => <tr key={c.key}><th scope="row" className="pr-2 text-left font-normal">{c.label}</th><td className="pr-2">{c.before ?? '—'}{c.before && c.unit ? ` ${c.unit}` : ''}</td><td className="font-semibold">{c.after ?? '—'}{c.after && c.unit ? ` ${c.unit}` : ''}</td></tr>)}
          </tbody>
        </table>
      ) : <p>O contrato não muda sozinho: combine com o comercial.</p>}
      {canAmend && contractActive && contractId ? (
        <Link to={'/app/contratos/$id/aditivos/$aditivoId' as never} params={{ id: contractId, aditivoId: 'novo' } as never}
          search={newAmendmentSearch(amendmentDescription(view.number ?? '', view.revision, changes)) as never} className="inline-block rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Criar aditivo</Link>
      ) : null}
    </div>
  )
}

function ComparisonBody({ data }: { data: ConfigurationComparison }) {
  const rules = rulesText(data)
  return (
    <div className="space-y-3 text-sm">
      <p className="flex flex-wrap items-center gap-2">
        <StatusChip tone={data.cause === 'none' ? 'neutral' : 'info'}>rev. {data.againstRevision} → rev. {data.revision}</StatusChip>
        <span>{causeText(data.cause)}</span>
        {rules ? <span className="inline-flex items-center font-semibold">{rules}<Dica nome="Regras do configurador" texto={REVISION_DICAS.regras} /></span> : null}
      </p>
      <Changes title="Respostas" rows={data.answers.map((c) => ({ key: c.key, label: c.label, text: changeText(c) }))} />
      <Changes title="Especificação" rows={data.specification.map((c) => ({ key: c.key, label: c.label, text: changeText(c) }))} />
      <div>
        <h3 className="font-semibold">Lista de materiais</h3>
        {data.lines.length === 0 ? <p className="text-muted-foreground">A lista de materiais é a mesma.</p> : (
          <ul className="divide-y divide-border">
            {data.lines.map((l) => (
              <li key={`${l.kind}-${l.itemId}`} className="flex flex-wrap items-center justify-between gap-2 py-1">
                <span><StatusChip tone={l.kind === 'removed' ? 'crit' : l.kind === 'added' ? 'ok' : 'warn'}>{lineKindText(l.kind)}</StatusChip> <b>{l.itemCode}</b> · {l.itemName}</span>
                <span className="tabular-nums">{lineQuantityText(l)}</span>
              </li>
            ))}
          </ul>
        )}
      </div>
    </div>
  )
}

function Changes({ title, rows }: { title: string; rows: { key: string; label: string; text: string }[] }) {
  return (
    <div>
      <h3 className="font-semibold">{title}</h3>
      {rows.length === 0 ? <p className="text-muted-foreground">Nada mudou.</p> : <ul className="list-disc pl-5 tabular-nums">{rows.map((r) => <li key={r.key}>{r.text}</li>)}</ul>}
    </div>
  )
}
