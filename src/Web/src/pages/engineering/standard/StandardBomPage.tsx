import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useParams } from '@tanstack/react-router'
import { useState } from 'react'
import {
  createStandardBom, discardStandardBom, getGetItemStandardBomQueryKey, getListStandardBomsQueryKey, listStandardBomItemOptions, releaseStandardBom, reviseStandardBom,
  saveStandardBom, useGetItemStandardBom, useGetItemStandardBomHistory,
} from '@/api/generated/bemaqui'
import type { StandardBomDetail } from '@/api/generated/model'
import { useIdempotencyKey } from '@/api/idempotency'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime, formatInstantDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { usePricingState } from '@/pages/pricing/pricing'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { BomEditor } from '../boms/BomEditor'
import { HistoryEntries, StandardRevisions } from '../boms/BomRevisions'
import { BOM_DICAS, BOM_STATUS, qty, toInput } from '../boms/boms'
import { STANDARD_LABELS, perUnitQty, standardDrafts } from './standard-boms'

const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const secondary = 'rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold'
type View = 'estrutura' | 'revisoes' | 'historico'

/**
 * Estrutura padrão do produto acabado (ENG-03 CA 2 a 4, 11): vazio com "Criar estrutura" e a sugestão da BOM de uma OS do produto; o rascunho
 * no editor da BOM ("Salvar estrutura", "Liberar estrutura", "Descartar rascunho"); a liberada só leitura com "Revisar estrutura"; "Revisões" e
 * "Histórico de alterações". Cada botão só aparece com a ação do grupo.
 */
export function StandardBomPage() {
  const { itemId } = useParams({ strict: false }) as { itemId: string }
  const client = useQueryClient()
  const navigate = useNavigate()
  const query = useGetItemStandardBom(itemId)
  const canCreate = useCan('engineering.create')
  const canEdit = useCan('engineering.edit')
  const canApprove = useCan('engineering.approve')
  const canDelete = useCan('engineering.delete')
  const pricing = usePricingState()
  const { options: createKey, renew: renewCreate } = useIdempotencyKey()
  const { options: reviseKey, renew: renewRevise } = useIdempotencyKey()
  const [view, setView] = useState<View>('estrutura')
  const [dirty, setDirty] = useState(false)
  const [releasing, setReleasing] = useState(false)
  const [discarding, setDiscarding] = useState(false)
  const [revising, setRevising] = useState(false)
  const [released, setReleased] = useState<number | null>(null)

  if (query.isPending) return <div className="space-y-2"><Skeleton className="h-10" /><Skeleton className="h-40" /></div>
  if (query.isError) {
    return <ErrorState title="Não foi possível carregar a estrutura." message="Confira a conexão e tente de novo. Se o item foi excluído ou não é produto acabado nem item fabricado, volte à lista." onRetry={() => query.refetch()} />
  }

  const data = query.data
  const { draft, released: current, revisions, suggestion } = data
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetItemStandardBomQueryKey(itemId) })
    await client.invalidateQueries({ queryKey: getListStandardBomsQueryKey() })
  }
  const create = async (copyFromBomId: string | null) => {
    await createStandardBom({ itemId, copyFromBomId }, createKey)
    renewCreate()
    notifySuccess('Estrutura criada')
    await refresh()
  }

  const tabs: { id: View; label: string }[] = [{ id: 'estrutura', label: 'Estrutura' }, { id: 'revisoes', label: 'Revisões' }, { id: 'historico', label: 'Histórico de alterações' }]
  return (
    <>
      <PageHeading title={`Estrutura padrão · ${data.itemCode}`} documentTitle={`Estrutura padrão ${data.itemCode}`}
        description={<span className="inline-flex items-center">{data.itemName}<Dica nome="Estrutura padrão" texto={BOM_DICAS.estrutura} /></span>} />
      <div className="space-y-4">
        <div className="flex flex-wrap items-center gap-2 text-sm">
          {!data.itemActive ? <StatusChip tone="warn">Item inativo</StatusChip> : null}
          {current ? <StatusChip tone="ok">Revisão {current.revision} liberada</StatusChip> : null}
          {draft ? <StatusChip tone="info">Revisão {draft.revision} em rascunho</StatusChip> : null}
        </div>
        {released !== null ? (
          <NextSteps onDismiss={() => setReleased(null)} steps={[
            ...(pricing.configured && pricing.canView ? [{ label: 'Usar na ficha de custo', onSelect: () => void navigate({ to: '/app/estoque/itens/$id', params: { id: itemId }, search: { aba: 'custo-preco' } } as never) }] : []),
            { label: 'Ver BOMs das OS', onSelect: () => void navigate({ to: '/app/engenharia/boms' } as never) },
            { label: 'Voltar às estruturas', onSelect: () => void navigate({ to: '/app/engenharia/estruturas' } as never) },
          ]} />
        ) : null}

        <div role="group" aria-label="Seções da estrutura" className="flex flex-wrap gap-1">
          {tabs.map((t) => (
            <button key={t.id} type="button" aria-pressed={view === t.id} onClick={() => setView(t.id)}
              className={cn('rounded-md border px-3 py-1.5 text-sm font-semibold', view === t.id ? 'border-primary bg-primary-soft text-foreground' : 'border-border bg-card text-muted-foreground')}>{t.label}</button>
          ))}
        </div>

        {view === 'revisoes' ? <StandardRevisions revisions={revisions} /> : view === 'historico' ? <StandardHistory itemId={itemId} /> : !draft && !current ? (
          <EmptyState title="Este produto ainda não tem estrutura padrão."
            description={suggestion
              ? `A ${suggestion.orderNumber} deste produto tem BOM liberada (revisão ${suggestion.revision}, ${suggestion.lineCount} ${suggestion.lineCount === 1 ? 'item' : 'itens'}). Parta dela para não digitar de novo.`
              : 'Monte os componentes para fazer uma unidade do produto. Nada muda nas OS até liberar.'}
            action={!canCreate || !data.itemActive ? undefined : (
              <span className="flex flex-wrap justify-center gap-2">
                {suggestion ? (
                  <ConfirmDialog verb="Criar estrutura" done="Estrutura criada" title={`Criar a estrutura a partir da ${suggestion.orderNumber}?`}
                    description={`Nasce a revisão 0 em rascunho com as linhas da BOM da ${suggestion.orderNumber}, revisão ${suggestion.revision}, por unidade do produto.`}
                    trigger={<button type="button" className={primary}>Partir da {suggestion.orderNumber}</button>} onConfirm={() => create(suggestion.bomId)} />
                ) : null}
                <ConfirmDialog verb="Criar estrutura" done="Estrutura criada" title="Criar a estrutura padrão vazia?" description="Nasce a revisão 0 em rascunho, sem componentes."
                  trigger={<button type="button" className={suggestion ? secondary : primary}>Criar estrutura vazia</button>} onConfirm={() => create(null)} />
              </span>
            )} />
        ) : draft ? (
          <>
            {current ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Revisão {draft.revision} em rascunho. A revisão {current.revision} continua valendo até esta ser liberada.</p> : null}
            {draft.copiedFromOrderNumber ? <p className="text-sm text-muted-foreground">Criada a partir da BOM da {draft.copiedFromOrderNumber}.</p> : null}
            <BomEditor key={`${draft.id}-${draft.version}`} orderQuantity={1} labels={STANDARD_LABELS} initial={standardDrafts(draft)} canEdit={canEdit} stockConnected={false}
              searchItems={(term) => listStandardBomItemOptions(itemId, { q: term || undefined })} onDirtyChange={setDirty}
              onSubmit={async (lines) => {
                await saveStandardBom(draft.id, { lines: lines.map(toInput), version: draft.version })
                notifySuccess('Estrutura salva')
                await refresh()
              }}
              footerExtra={(
                <>
                  {canDelete ? <button type="button" className={secondary} onClick={() => setDiscarding(true)}>Descartar rascunho</button> : null}
                  {canApprove ? <button type="button" className={primary} onClick={() => setReleasing(true)}>{current ? 'Liberar revisão' : 'Liberar estrutura'}</button> : null}
                </>
              )} />
            <ConfirmDialog open={releasing} onOpenChange={setReleasing} verb={current ? 'Liberar revisão' : 'Liberar estrutura'} done={current ? 'Revisão liberada' : 'Estrutura liberada'}
              title={current ? `Liberar a revisão ${draft.revision} da estrutura?` : 'Liberar a estrutura padrão?'}
              description={current
                ? `A revisão ${current.revision} fica substituída. As próximas BOMs de OS e a ficha de custo passam a usar a revisão ${draft.revision}. As OS que já têm BOM não mudam.`
                : 'As próximas BOMs de OS do produto podem partir dela e a ficha de custo pode usá-la. Nada é reservado.'}
              preconditions={[{ ok: !dirty, text: 'Salve a estrutura antes de liberar.' }, { ok: draft.lines.length > 0, text: 'Inclua pelo menos um componente.' }]}
              onReload={refresh}
              onConfirm={async () => { await releaseStandardBom(draft.id, { version: draft.version }); setDirty(false); setReleased(draft.revision); await refresh() }} />
            <ConfirmDialog destructive open={discarding} onOpenChange={setDiscarding} verb="Descartar rascunho" done="Rascunho descartado" title={`Descartar a revisão ${draft.revision} em rascunho?`}
              description={current ? `O rascunho é apagado. A revisão ${current.revision} liberada continua valendo.` : 'O rascunho é apagado e o produto volta a ficar sem estrutura. O histórico guarda quem descartou.'}
              onReload={refresh}
              onConfirm={async () => { await discardStandardBom(draft.id, { version: draft.version }); setDirty(false); await refresh() }} />
          </>
        ) : current ? (
          <>
            <div role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-muted px-3 py-2 text-sm">
              <span>Estrutura liberada em {current.releasedAt ? formatDateTime(current.releasedAt) : '—'}{current.releasedByName ? ` por ${current.releasedByName}` : ''}. Para mudar, revise a estrutura.</span>
              {canEdit ? <button type="button" className={primary} onClick={() => setRevising(true)}>Revisar estrutura</button> : null}
            </div>
            <ConfirmDialog open={revising} onOpenChange={setRevising} verb="Revisar estrutura" done="Revisão criada" title={`Criar a revisão ${current.revision + 1} da estrutura?`}
              description={`Nasce um rascunho com as linhas da revisão ${current.revision}, que continua valendo até a nova ser liberada.`}
              onReload={refresh}
              onConfirm={async () => { await reviseStandardBom(current.id, { version: current.version }, reviseKey); renewRevise(); await refresh() }} />
            <StandardLines bom={current} />
          </>
        ) : null}
      </div>
    </>
  )
}

/** Linhas da estrutura liberada, só leitura (a 400 px viram cartões): quantidade por unidade, perda e a quantidade na unidade de estoque. */
function StandardLines({ bom }: { bom: StandardBomDetail }) {
  return (
    <div className="space-y-2">
      <ul aria-label={`Componentes da estrutura, revisão ${bom.revision}`} className="space-y-2">
        {bom.lines.map((l) => (
          <li key={l.id} className="rounded-md border border-border bg-card px-3 py-2 text-sm">
            <div className="flex flex-wrap items-start justify-between gap-2">
              <span>
                <b className="font-semibold">{l.itemCode}</b> {l.itemName}
                {!l.itemActive ? <span className="ml-1"><StatusChip tone="warn">Item inativo</StatusChip></span> : null}
                <span className="block text-muted-foreground tabular-nums">{qty(l.quantity, l.unitCode)} por unidade · perda {qty(l.scrapPct)}%{l.notes ? ` · ${l.notes}` : ''}</span>
              </span>
              <span className="text-right tabular-nums">
                <b className="font-semibold">{perUnitQty(l.quantityPerUnit, l.stockUnitCode)}</b>
                <span className="block text-xs text-muted-foreground">{STANDARD_LABELS.requirement}</span>
              </span>
            </div>
          </li>
        ))}
      </ul>
      <p aria-live="polite" className="text-sm tabular-nums">
        {bom.lines.length} {bom.lines.length === 1 ? 'componente' : 'componentes'} · <StatusChip tone={BOM_STATUS[bom.status]?.tone ?? 'neutral'}>{BOM_STATUS[bom.status]?.label ?? bom.status}</StatusChip>
        {bom.releasedAt ? <> · {formatInstantDate(bom.releasedAt)}</> : null}
      </p>
    </div>
  )
}

/** "Histórico de alterações" da estrutura: todas as revisões e linhas, inclusive o rascunho descartado. */
function StandardHistory({ itemId }: { itemId: string }) {
  const [page, setPage] = useState(1)
  const query = useGetItemStandardBomHistory(itemId, { page, pageSize: 20 })
  return <HistoryEntries query={query} page={page} setPage={setPage} empty="Criar, salvar, liberar, revisar e descartar a estrutura aparecem aqui, com quem fez e quando." />
}
