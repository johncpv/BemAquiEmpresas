import { Link, useParams, useRouter } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { useMemo, useState } from 'react'
import {
  adjustConfigurationLine, cancelConfiguration, defineConfigurationProduct, getCompareConfigurationQueryKey, getGetConfigurationQueryKey, getListConfigurationsQueryKey, recalculateConfiguration,
  requestConfigurationValidation, reviseConfiguration, searchConfiguratorItems, useGetConfiguration, useGetConfigurationHistory,
} from '@/api/generated/bemaqui'
import type { ConfigurationLineView, ConfigurationView, SimWhy } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { parseBrDecimal } from '@/lib/decimal'
import { formatDateTime } from '@/lib/format'
import { cn } from '@/lib/utils'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, btnPrimary, input } from './fields'
import { adjustmentText, answersFromMemorial, groupLines, memorialChips, memorialPath, memorialsPath, pendingLabel, requestNextStep, statusChip } from './memorial'
import { AnswerFields } from './NewMemorial'
import { buildAnswers, formatQuantity, formatValue } from './simulation'
import { ValidateDialog } from './ValidateDialog'
import { WhyButton } from './Why'
import { MemorialBomLinks } from './MemorialBomLinks'
import { MemorialComparison } from './MemorialComparison'
import { CommercialChip } from '../engineering/boms/MemorialBom'

const ORIGIN_LABEL: Record<string, string> = { Quote: 'Orçamento', Project: 'Projeto', Standalone: 'Avulso' }
const CHECK_STATE: Record<string, { label: string; tone: 'ok' | 'warn' | 'crit' | 'neutral' }> = {
  Passed: { label: 'Passou', tone: 'ok' }, Failed: { label: 'Falhou', tone: 'crit' }, Unknown: { label: 'Sem valor', tone: 'warn' },
}

/**
 * Memorial de cálculo (CFG-03a): cabeçalho com a situação e as ações, respostas (com "Estimado"), produto, especificação, verificações, lista de materiais
 * agrupada com "Por quê?", ajuste com motivo ("Calculado 12 → Ajustado 14"), pendências e histórico. Validado é só leitura; "Revisar memorial" abre a próxima
 * revisão. Cartões de 400 px empilham no celular.
 */
export function MemorialPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const query = useGetConfiguration(id)
  const client = useQueryClient()
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetConfigurationQueryKey(id) })
    await client.invalidateQueries({ queryKey: getListConfigurationsQueryKey() })
    // CFG-04b: "O que mudou" (vendido e revisão anterior) acompanha o recálculo e o ajuste; sem isto a comparação ficava a de antes.
    await client.invalidateQueries({ queryKey: getCompareConfigurationQueryKey(id) })
  }

  if (query.isPending) return <div className="space-y-3"><Skeleton className="h-10" /><Skeleton className="h-32" /><Skeleton className="h-64" /></div>
  if (query.isError) {
    const notFound = query.error instanceof ApiError && query.error.status === 404
    return notFound
      ? <EmptyState title="Memorial não encontrado." description="Ele pode ser de outra pessoa ou ter sido removido do seu acesso." action={<Link to={memorialsPath as never} className={btn}>Voltar aos memoriais</Link>} />
      : <ErrorState title="Não foi possível abrir o memorial." message={query.error instanceof Error ? query.error.message : undefined} onRetry={() => void query.refetch()} />
  }
  return <MemorialBody view={query.data} refresh={refresh} />
}

function MemorialBody({ view, refresh }: { view: ConfigurationView; refresh: () => Promise<void> }) {
  const canConfigure = useCan('configurator.configure')
  const canApprove = useCan('configurator.approve')
  const canView = useCan('configurator.view')
  const editable = view.status === 'Suggested'
  const why = (view.why ?? undefined) as Readonly<Record<string, SimWhy>> | undefined
  const chip = statusChip(view)
  const title = `${view.number}${view.revision > 0 ? ` rev. ${view.revision}` : ''}`
  const [validateOpen, setValidateOpen] = useState(false)

  return (
    <>
      <PageHeading title={title}
        description={<span className="inline-flex flex-wrap items-center gap-1">{view.configuratorCode} · {view.configuratorName} · regras rev. {view.configuratorRevision} · {ORIGIN_LABEL[view.origin] ?? view.origin}<Dica nome="Memorial de cálculo" texto={CONFIGURATOR_DICAS.memorial} /></span>}
        actions={
          <span className="flex flex-wrap gap-2">
            {editable && canConfigure ? <RequestValidation view={view} refresh={refresh} /> : null}
            {editable && (canConfigure || canApprove) && view.questions ? <Recalculate view={view} refresh={refresh} /> : null}
            {editable && canApprove ? <button type="button" className={btnPrimary} onClick={() => setValidateOpen(true)}>Validar memorial</button> : null}
            {view.status === 'Validated' && canApprove ? <Revise view={view} /> : null}
            {editable && canConfigure ? <CancelMemorial view={view} refresh={refresh} /> : null}
          </span>
        } />
      <div id="memorial-topo" tabIndex={-1} className="mb-4 flex flex-wrap items-center gap-2 outline-none">
        <StatusChip tone={chip.tone}>{chip.label}</StatusChip>
        {editable ? memorialChips(view).map((c) => <StatusChip key={c.label} tone={c.tone}>{c.label}</StatusChip>) : null}
        {view.commercialChanged ? <CommercialChip /> : null}
        <span className="text-sm text-muted-foreground tabular-nums">
          Calculado {view.calculatedAt ? formatDateTime(view.calculatedAt) : '—'}{view.calculatedByName ? ` por ${view.calculatedByName}` : ''}
          {view.validationRequestedAt && editable ? ` · Validação pedida${view.validationRequestedByName ? ` por ${view.validationRequestedByName}` : ''} em ${formatDateTime(view.validationRequestedAt)}` : ''}
        </span>
      </div>
      {editable && view.rulesOutdated ? (
        <p role="note" className="mb-4 rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
          Regras desatualizadas: o configurador ganhou uma revisão nova depois deste cálculo. Use <b>Recalcular</b> antes de validar.<Dica nome="Regras desatualizadas" texto={CONFIGURATOR_DICAS.regrasDesatualizadas} />
        </p>
      ) : null}
      {view.status === 'Validated' || view.status === 'Superseded' ? <ValidationInfo view={view} /> : null}
      <MemorialBomLinks view={view} />
      {editable && view.revision > 0 && view.estimatedKeys.length > 0 ? <VisitNote view={view} /> : null}
      <MemorialComparison view={view} />
      {view.status === 'Cancelled' ? <p className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">Cancelado{view.cancelledAt ? ` em ${formatDateTime(view.cancelledAt)}` : ''}: {view.cancelReason}</p> : null}

      <div className="grid gap-4 lg:grid-cols-[minmax(280px,360px)_1fr]">
        <div className="space-y-4">
          <Card title="Respostas da obra">
            <dl className="space-y-1 text-sm">
              {view.answers.map((a) => (
                <div key={a.key} className="flex flex-wrap items-baseline justify-between gap-2">
                  <dt className="text-muted-foreground">{a.label}</dt>
                  <dd className="tabular-nums font-medium">{formatValue(a.value)}{a.unit ? ` ${a.unit}` : ''}
                    {a.estimated ? <span className="ml-1 inline-flex items-center"><StatusChip tone="warn">Estimado</StatusChip><Dica nome="Estimado" texto={CONFIGURATOR_DICAS.estimado} /></span> : null}
                  </dd>
                </div>
              ))}
            </dl>
          </Card>
          <Card title="Produto" id="memorial-produto">
            {view.product.item ? (
              <p className="text-sm"><b>{view.product.item.code}</b> · {view.product.item.name}
                {view.product.definedByEngineering ? <span className="block text-xs text-muted-foreground">Definido pela Engenharia: {view.product.definedReason}</span> : null}
                <WhyButton why={why} ids={[view.product.whyId]} className="ml-2" />
              </p>
            ) : (
              <div className="space-y-2 text-sm">
                <p className="text-warn-ink">{pendingLabel(view.product.pending) ?? 'Produto não definido'}{view.product.reason ? `: ${view.product.reason}` : ''}</p>
                {editable && canApprove ? <DefineProduct view={view} refresh={refresh} /> : <p className="text-xs text-muted-foreground">A Engenharia define o produto na validação.</p>}
              </div>
            )}
          </Card>
          <Card title="Especificação">
            {view.specification.length === 0 ? <p className="text-sm text-muted-foreground">Nada marcado para a especificação.</p> : (
              <dl className="space-y-1 text-sm">
                {view.specification.map((s) => (
                  <div key={s.key} className="flex flex-wrap items-baseline justify-between gap-2">
                    <dt className="text-muted-foreground">{s.label}</dt>
                    <dd className="tabular-nums">{s.pending !== 'None' ? pendingLabel(s.pending) : `${formatValue(s.value)}${s.unit ? ` ${s.unit}` : ''}`}{s.estimated ? ' (estimado)' : ''}<WhyButton why={why} ids={[s.whyId]} className="ml-1" /></dd>
                  </div>
                ))}
              </dl>
            )}
          </Card>
          <Card title="Verificações" id="memorial-verificacoes">
            {view.checks.length === 0 ? <p className="text-sm text-muted-foreground">Sem verificações.</p> : (
              <ul className="space-y-1.5 text-sm">
                {view.checks.map((c, i) => {
                  const state = CHECK_STATE[c.state] ?? CHECK_STATE.Unknown
                  const tone = c.state === 'Failed' && c.severity === 'Warn' ? 'warn' : state.tone
                  // Sem configurator.view o id da verificação não vem (S-1): a posição serve de chave.
                  return (
                    <li key={c.id ?? `check-${i}`} className="flex flex-wrap items-center gap-2">
                      <StatusChip tone={tone}>{c.state === 'Failed' ? (c.severity === 'Block' ? 'Bloqueia' : 'Alerta') : state.label}</StatusChip>
                      <span>{c.state === 'Failed' ? c.message ?? c.label : c.label}</span>
                      <WhyButton why={why} ids={[c.whyId]} />
                    </li>
                  )
                })}
              </ul>
            )}
          </Card>
          {view.notes.length > 0 ? (
            <Card title="Pendências de cálculo">
              <ul className="space-y-1 text-sm">{view.notes.map((n, i) => <li key={`${n.title}-${i}`}><b>{n.title}</b>: {n.reason}<WhyButton why={why} ids={[n.whyId]} className="ml-1" /></li>)}</ul>
            </Card>
          ) : null}
        </div>
        <Lines view={view} why={why} editable={editable && canApprove} refresh={refresh} />
      </div>
      {canView && view.id ? <History id={view.id} /> : null}
      {validateOpen ? <ValidateDialog view={view} onClose={() => setValidateOpen(false)} refresh={refresh} /> : null}
    </>
  )
}

/** Revisão depois da visita técnica (CFG-04b CA 1): as medidas que ainda estão estimadas, para informar com o que se mediu na obra. */
function VisitNote({ view }: { view: ConfigurationView }) {
  const estimated = view.answers.filter((a) => a.estimated)
  return (
    <p role="note" className="mb-4 rounded-md border border-border bg-muted px-3 py-2 text-sm">
      Informe as medidas da visita técnica: {estimated.map((a) => a.label).join(', ')} ainda {estimated.length === 1 ? 'está' : 'estão'} como estimado. Use <b>Recalcular</b> para trocar pelos valores medidos.
      A revisão anterior continua valendo até esta ser validada.
    </p>
  )
}

function Card({ title, id, children, actions }: { title: string; id?: string; children: React.ReactNode; actions?: React.ReactNode }) {
  return (
    <section id={id} tabIndex={id ? -1 : undefined} aria-label={title} className="rounded-md border border-border bg-card p-4 outline-none">
      <div className="mb-2 flex flex-wrap items-center justify-between gap-2"><h2 className="text-sm font-semibold">{title}</h2>{actions}</div>
      {children}
    </section>
  )
}

function ValidationInfo({ view }: { view: ConfigurationView }) {
  return (
    <div className="mb-4 rounded-md border border-ok bg-ok-soft px-3 py-2 text-sm">
      <p>Validado{view.validatedByName ? ` por ${view.validatedByName}` : ''}{view.validatedAt ? ` em ${formatDateTime(view.validatedAt)}` : ''}
        {view.responsibleRegister ? ` · ${view.responsibleRegister}` : ' · sem registro profissional no cadastro'}.</p>
      {view.validationNotes ? <p className="text-muted-foreground">Observação: {view.validationNotes}</p> : null}
      {view.status === 'Superseded' ? <p className="font-semibold">Substituído por uma revisão validada depois.</p> : null}
      <p className="text-xs text-muted-foreground">Conferência: <span className="font-mono">{view.validatedHash?.slice(0, 12)}</span></p>
    </div>
  )
}

/** A lista de materiais agrupada (CA 14 a 18): quantidade, unidade, ajuste e pendência; "Ajustar", "Excluir" e "Incluir linha" para quem aprova. */
function Lines({ view, why, editable, refresh }: { view: ConfigurationView; why: Readonly<Record<string, SimWhy>> | undefined; editable: boolean; refresh: () => Promise<void> }) {
  const groups = useMemo(() => groupLines(view.lines), [view.lines])
  const [adjusting, setAdjusting] = useState<ConfigurationLineView | 'new' | null>(null)
  const active = view.lines.filter((l) => !l.isRemoved).length
  return (
    <Card title={`Lista de materiais · ${active} ${active === 1 ? 'item' : 'itens'}`}
      actions={editable ? <button type="button" className={btn} onClick={() => setAdjusting('new')}>Incluir linha</button> : null}>
      {view.lines.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma linha. As regras não trouxeram material para estas respostas.</p> : groups.map(([group, lines]) => (
        <div key={group} className="mb-3">
          {group ? <h3 className="mb-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">{group}</h3> : null}
          <ul className="divide-y divide-border">
            {lines.map((l) => {
              const pending = pendingLabel(l.pending)
              const adjusted = adjustmentText(l)
              return (
                <li key={l.id ?? l.sequence} id={l.id ? `linha-${l.id}` : undefined} tabIndex={-1}
                  className={cn('flex flex-wrap items-start justify-between gap-2 py-2 text-sm outline-none', pending && !l.isRemoved && 'border-l-4 border-l-warn pl-2', l.isRemoved && 'opacity-60')}>
                  <div className="min-w-0 flex-1">
                    <p className={cn(l.isRemoved && 'line-through')}>{l.item ? <><b>{l.item.code}</b> · {l.item.name}</> : <span className="text-warn-ink">{pending ?? 'Item pendente'}</span>}</p>
                    {pending && !l.isRemoved ? <p className="text-xs text-warn-ink">{pending}{l.pendingReason ? `: ${l.pendingReason}` : ''}</p> : null}
                    {adjusted ? <p className="text-xs text-muted-foreground">{adjusted}{l.overrideReason ? ` · ${l.overrideReason}` : ''}<Dica nome="Ajuste" texto={CONFIGURATOR_DICAS.ajuste} /></p> : null}
                  </div>
                  <span className="tabular-nums font-medium">{formatQuantity(l.quantity)} {l.item?.unitCode ?? ''}</span>
                  <span className="flex gap-1">
                    <WhyButton why={why} ids={l.whyIds ?? []} />
                    {editable && l.id && !l.isRemoved ? <button type="button" className="rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold" onClick={() => setAdjusting(l)}>Ajustar</button> : null}
                    {editable && l.id && !l.isRemoved ? <RemoveLine view={view} line={l} refresh={refresh} /> : null}
                  </span>
                </li>
              )
            })}
          </ul>
        </div>
      ))}
      {adjusting ? <AdjustLine view={view} line={adjusting === 'new' ? null : adjusting} onClose={() => setAdjusting(null)} refresh={refresh} /> : null}
    </Card>
  )
}

const searchItems = async (term: string): Promise<ComboOption[]> =>
  (await searchConfiguratorItems({ q: term || undefined })).map((i) => ({ id: i.id, label: `${i.code} · ${i.name}`, hint: i.unitCode }))

/** "Ajustar" e "Incluir linha" (CA 16 a 18): item, quantidade (até 4 casas) e motivo obrigatório; erros do servidor ficam no campo. */
function AdjustLine({ view, line, onClose, refresh }: { view: ConfigurationView; line: ConfigurationLineView | null; onClose: () => void; refresh: () => Promise<void> }) {
  const [item, setItem] = useState<ComboOption | null>(line?.item ? { id: line.item.id, label: `${line.item.code} · ${line.item.name}` } : null)
  const [quantity, setQuantity] = useState(line?.quantity !== null && line?.quantity !== undefined ? String(line.quantity).replace('.', ',') : '')
  const [reason, setReason] = useState('')
  const [group, setGroup] = useState('')
  const [fields, setFields] = useState<Record<string, string>>({})
  const parsed = parseBrDecimal(quantity, 4)
  return (
    <ConfirmDialog open onOpenChange={(o) => { if (!o) onClose() }} verb={line ? 'Ajustar linha' : 'Incluir linha'} done={line ? 'Linha ajustada' : 'Linha incluída'}
      title={line ? `Ajustar a linha ${line.sequence}` : 'Incluir linha'} description={line ? 'O que o configurador calculou fica guardado ao lado do ajuste.' : 'Para o item que as regras não trouxeram.'}
      preconditions={[{ ok: !!item, text: 'Escolha o item.' }, { ok: parsed !== null && Number(parsed) > 0, text: 'Informe a quantidade maior que zero, com até 4 casas.' }, { ok: reason.trim() !== '', text: 'Informe o motivo.' }]}
      onReload={refresh}
      onFieldErrors={(error) => { setFields(Object.fromEntries(Object.entries(error.fields).map(([k, v]) => [k, v.join(' ')]))); return true }}
      onConfirm={async () => {
        await adjustConfigurationLine(view.id!, { version: view.version, kind: line ? 'Change' : 'Add', lineId: line?.id ?? null, itemId: item!.id, quantity: Number(parsed), reason: reason.trim(), group: line ? null : group.trim() || null })
        await refresh()
        onClose()
      }}>
      <div className="space-y-3 text-sm">
        {line ? <p className="text-muted-foreground">Calculado: {line.originalItem ? line.originalItem.code : line.item?.code ?? 'sem item'} × {formatQuantity(line.isAdjusted ? line.originalQuantity : line.quantity)}</p> : null}
        <div className="space-y-1"><span className="font-medium">Item</span>
          <Combobox aria-label="Item" queryKey={['memorial-items']} search={searchItems} selected={item} value={item?.id} onChange={setItem} placeholder="Buscar pelo código ou nome" aria-invalid={!!fields.itemId} />
          {fields.itemId ? <p role="alert" className="text-xs text-crit-ink">{fields.itemId}</p> : null}
        </div>
        <label className="block space-y-1"><span className="font-medium">Quantidade (unidade de estoque)</span>
          <input className={input} inputMode="decimal" value={quantity} onChange={(e) => setQuantity(e.target.value)} aria-invalid={!!fields.quantity} />
          {fields.quantity ? <span role="alert" className="text-xs text-crit-ink">{fields.quantity}</span> : null}
        </label>
        {!line ? <label className="block space-y-1"><span className="font-medium">Grupo (opcional)</span><input className={input} maxLength={80} value={group} onChange={(e) => setGroup(e.target.value)} /></label> : null}
        <label className="block space-y-1"><span className="font-medium">Motivo</span>
          <input className={input} maxLength={200} value={reason} onChange={(e) => setReason(e.target.value)} aria-invalid={!!fields.reason} placeholder="Ex.: medido no local" />
          {fields.reason ? <span role="alert" className="text-xs text-crit-ink">{fields.reason}</span> : null}
        </label>
      </div>
    </ConfirmDialog>
  )
}

function RemoveLine({ view, line, refresh }: { view: ConfigurationView; line: ConfigurationLineView; refresh: () => Promise<void> }) {
  const [reason, setReason] = useState('')
  return (
    <ConfirmDialog verb="Excluir linha" done="Linha excluída" destructive title={`Excluir a linha ${line.sequence}?`} description="A linha fica marcada como excluída, com o motivo, e sai da lista que vai para a fábrica."
      trigger={<button type="button" className="rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold">Excluir</button>}
      onOpen={() => setReason('')} onReload={refresh} preconditions={[{ ok: reason.trim() !== '', text: 'Informe o motivo.' }]}
      onConfirm={async () => { await adjustConfigurationLine(view.id!, { version: view.version, kind: 'Remove', lineId: line.id, itemId: null, quantity: null, reason: reason.trim(), group: null }); await refresh() }}>
      <label className="block space-y-1 text-sm"><span className="font-medium">Motivo</span><input className={input} maxLength={200} value={reason} onChange={(e) => setReason(e.target.value)} /></label>
    </ConfirmDialog>
  )
}

function DefineProduct({ view, refresh }: { view: ConfigurationView; refresh: () => Promise<void> }) {
  const [item, setItem] = useState<ComboOption | null>(null)
  const [reason, setReason] = useState('')
  const [fields, setFields] = useState<Record<string, string>>({})
  return (
    <ConfirmDialog verb="Definir produto" done="Produto definido" title="Definir produto" description="Escolha um produto acabado ativo. O motivo fica no memorial e no histórico."
      trigger={<button type="button" className={btn}>Definir produto</button>} onOpen={() => { setItem(null); setReason(''); setFields({}) }} onReload={refresh}
      preconditions={[{ ok: !!item, text: 'Escolha o produto.' }, { ok: reason.trim() !== '', text: 'Informe o motivo.' }]}
      onFieldErrors={(error) => { setFields(Object.fromEntries(Object.entries(error.fields).map(([k, v]) => [k, v.join(' ')]))); return true }}
      onConfirm={async () => { await defineConfigurationProduct(view.id!, { version: view.version, itemId: item!.id, reason: reason.trim() }); await refresh() }}>
      <div className="space-y-3 text-sm">
        <div className="space-y-1"><span className="font-medium">Produto</span>
          <Combobox aria-label="Produto" queryKey={['memorial-items']} search={searchItems} selected={item} value={item?.id} onChange={setItem} placeholder="Buscar pelo código ou nome" aria-invalid={!!fields.itemId} />
          {fields.itemId ? <p role="alert" className="text-xs text-crit-ink">{fields.itemId}</p> : null}
        </div>
        <label className="block space-y-1"><span className="font-medium">Motivo</span><input className={input} maxLength={200} value={reason} onChange={(e) => setReason(e.target.value)} aria-invalid={!!fields.reason} /></label>
      </div>
    </ConfirmDialog>
  )
}

/** "Recalcular" (CA 9 e 10): com ajustes manuais, o servidor recusa e a tela pede a confirmação "Recalcular descarta N ajustes manuais". */
function Recalculate({ view, refresh }: { view: ConfigurationView; refresh: () => Promise<void> }) {
  const questions = useMemo(() => view.questions ?? [], [view.questions])
  const [answers, setAnswers] = useState(() => answersFromMemorial(questions, view))
  const [discard, setDiscard] = useState<number | null>(null)
  const [fields, setFields] = useState<Record<string, string>>({})
  const built = buildAnswers(questions, answers)
  const send = async (discardAdjustments: boolean) => {
    try {
      await recalculateConfiguration(view.id!, { version: view.version, answers: built.body, discardAdjustments })
    } catch (error) {
      if (error instanceof ApiError && error.code === 'adjustments_will_be_discarded') {
        const count = Number((error.data as { adjustments?: number }).adjustments ?? view.adjustmentCount)
        setDiscard(count)
        throw new ApiError(409, { detail: `Recalcular descarta ${count} ${count === 1 ? 'ajuste manual' : 'ajustes manuais'}. Confirme para seguir.`, code: 'adjustments_will_be_discarded' })
      }
      throw error
    }
    await refresh()
  }
  return (
    <ConfirmDialog verb={discard !== null ? 'Recalcular e descartar' : 'Recalcular'} done="Recalculado" size="lg" title="Recalcular o memorial"
      description="Roda o configurador de novo com a revisão liberada vigente. O número do memorial não muda."
      trigger={<button type="button" className={btn}>Recalcular</button>}
      onOpen={() => { setAnswers(answersFromMemorial(questions, view)); setDiscard(null); setFields({}) }} onReload={refresh}
      preconditions={[{ ok: Object.keys(built.errors).length === 0, text: 'Corrija as respostas marcadas.' }]}
      impact={discard !== null ? <p role="alert" className="text-sm font-semibold text-warn-ink">Recalcular descarta {discard} {discard === 1 ? 'ajuste manual' : 'ajustes manuais'}.</p> : view.adjustmentCount > 0 ? <p className="text-sm text-warn-ink">Este memorial tem {view.adjustmentCount} {view.adjustmentCount === 1 ? 'ajuste manual' : 'ajustes manuais'}.</p> : undefined}
      onFieldErrors={(error) => { setFields(Object.fromEntries(Object.entries(error.fields).map(([k, v]) => [k.replace(/^inputs\./, ''), v.join(' ')]))); return true }}
      onConfirm={() => send(discard !== null)}>
      <AnswerFields questions={questions} answers={answers} errors={{ ...built.errors, ...fields }} onChange={(k, v) => setAnswers((a) => ({ ...a, [k]: v }))} />
    </ConfirmDialog>
  )
}

function RequestValidation({ view, refresh }: { view: ConfigurationView; refresh: () => Promise<void> }) {
  const [busy, setBusy] = useState(false)
  const router = useRouter()
  const next = requestNextStep(view)
  return (
    <>
      <button type="button" className={btn} disabled={busy} onClick={async () => {
        setBusy(true)
        try { await requestConfigurationValidation(view.id!); await refresh(); notifySuccess('Validação pedida') } finally { setBusy(false) }
      }}>{view.validationRequestedAt ? 'Pedir validação de novo' : 'Pedir validação'}</button>
      {next ? <button type="button" className={btn} onClick={() => router.history.back()}>{next.label}</button> : null}
    </>
  )
}

function CancelMemorial({ view, refresh }: { view: ConfigurationView; refresh: () => Promise<void> }) {
  const [reason, setReason] = useState('')
  return (
    <ConfirmDialog verb="Cancelar memorial" done="Memorial cancelado" destructive title={`Cancelar ${view.number}?`} description="O memorial cancelado não muda mais. Use quando ele não vai ser aproveitado."
      trigger={<button type="button" className={btn}>Cancelar memorial</button>} onOpen={() => setReason('')} onReload={refresh}
      preconditions={[{ ok: reason.trim() !== '', text: 'Informe o motivo.' }]}
      onConfirm={async () => { await cancelConfiguration(view.id!, { version: view.version, reason: reason.trim() }); await refresh() }}>
      <label className="block space-y-1 text-sm"><span className="font-medium">Motivo</span><input className={input} maxLength={200} value={reason} onChange={(e) => setReason(e.target.value)} /></label>
    </ConfirmDialog>
  )
}

/** "Revisar memorial" (CA 27): cria a próxima revisão em sugestão com as mesmas respostas e abre; o validado segue vigente até a nova ser validada. */
function Revise({ view }: { view: ConfigurationView }) {
  const { options, renew } = useIdempotencyKey()
  const [created, setCreated] = useState<string | null>(null)
  if (created) return <Link to={memorialPath(created) as never} className={btnPrimary}>Abrir a revisão</Link>
  return (
    <ConfirmDialog verb="Revisar memorial" done="Revisão criada" title={`Revisar ${view.number}?`}
      description="Cria a próxima revisão, em sugestão, recalculada com as mesmas respostas. Este memorial validado continua valendo até a revisão ser validada."
      trigger={<button type="button" className={btn}>Revisar memorial</button>}
      onConfirm={async () => { const next = await reviseConfiguration(view.id!, { version: view.version }, options); renew(); setCreated(next.id!) }} />
  )
}

const HISTORY_ACTIONS: Record<string, string> = {
  Created: 'Salvou o memorial', Updated: 'Alterou', LineAdjusted: 'Ajustou uma linha', AdjustmentsDiscarded: 'Recalculou e descartou ajustes', Validated: 'Validou',
}

function History({ id }: { id: string }) {
  const [open, setOpen] = useState(false)
  const query = useGetConfigurationHistory(id, { page: 1, pageSize: 50 }, { query: { enabled: open } })
  return (
    <section className="mt-4 rounded-md border border-border bg-card p-4">
      <button type="button" className="text-sm font-semibold" aria-expanded={open} onClick={() => setOpen(!open)}>{open ? 'Esconder histórico' : 'Ver histórico'}</button>
      {open ? (
        query.isPending ? <Skeleton className="mt-2 h-16" /> : query.isError ? <ErrorState title="Não foi possível carregar o histórico." onRetry={() => void query.refetch()} /> : (
          query.data.items.length === 0 ? <p className="mt-2 text-sm text-muted-foreground">Sem registros ainda.</p> : (
            <ol className="mt-2 space-y-1 text-sm">
              {query.data.items.map((e) => <li key={e.id}><b>{HISTORY_ACTIONS[e.action] ?? e.action}</b> <span className="tabular-nums text-muted-foreground">{formatDateTime(e.at)}</span></li>)}
            </ol>
          )
        )
      ) : null}
    </section>
  )
}
