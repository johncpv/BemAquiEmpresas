import * as Menu from '@radix-ui/react-dropdown-menu'
import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useParams } from '@tanstack/react-router'
import { ChevronDown } from 'lucide-react'
import { useRef, useState } from 'react'
import {
  activateConfigurator, deleteConfigurator, discardConfiguratorRevision, getGetConfiguratorQueryKey, getGetConfiguratorRevisionQueryKey, getListConfiguratorsQueryKey,
  inactivateConfigurator, releaseConfiguratorRevision, reviseConfiguratorRevision, saveConfiguratorRevision, searchConfiguratorItems, useGetConfigurator, useGetConfiguratorRevision,
  validateConfiguratorConstants,
} from '@/api/generated/bemaqui'
import type { ConfiguratorDetail, RevisionView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import type { ComboOption } from '@/components/form/combobox'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { useUrlTab } from '@/components/ui/url-tab'
import { UrlTabs } from '@/components/ui/url-tabs'
import { useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { type Draft, buildSaveInput, carry, draftFrom, fieldMessages, isDirty, serverTableErrors, situationChips, uidOf } from './configurator'
import { btn, btnPrimary } from './fields'
import { ConflictBanner, EditDetailsDialog, HistoryDialog, ReleaseDialog, Roadmap, UnsavedGuard, type StepTab } from './EditorParts'
import { QuestionsTab } from './QuestionsTab'
import { TechnicalDataTab } from './TechnicalDataTab'
import type { ItemInfo } from './TableGrid'

const TABLET = '(min-width: 768px)'
const NO_IDS: ReadonlySet<string> = new Set()

/**
 * Configurador de produto → editor (CFG-01b CA 26 a 33, 40, 41): cabeçalho, roteiro de montagem e as abas Perguntas e Dados técnicos. Mostra o
 * rascunho quando existe (com a liberada continuando valendo) e, sem rascunho, a revisão liberada em só leitura.
 */
export function ConfiguratorPage() {
  const { id } = useParams({ strict: false }) as { id: string }
  const detailQuery = useGetConfigurator(id)
  const detail = detailQuery.data
  const revisionId = detail?.draftRevisionId ?? detail?.releasedRevisionId ?? ''
  // gcTime 0 e sem refetch ao focar: o editor guarda o que o usuário digitou e só lê o servidor ao abrir ou ao recarregar de propósito.
  const revisionQuery = useGetConfiguratorRevision(id, revisionId, { query: { enabled: !!revisionId, gcTime: 0, refetchOnWindowFocus: false } })
  const [nonce, setNonce] = useState(0)
  const client = useQueryClient()

  if (detailQuery.isPending || (!!revisionId && revisionQuery.isPending)) return <div className="space-y-2"><Skeleton className="h-10" /><Skeleton className="h-16" /><Skeleton className="h-48" /></div>
  if (detailQuery.isError || !detail || revisionQuery.isError) {
    return <ErrorState title="Não foi possível carregar o configurador." message="Confira a conexão e tente de novo. Se ele foi excluído, volte à lista." onRetry={() => { void detailQuery.refetch(); void revisionQuery.refetch() }} />
  }
  if (!revisionQuery.data) return <EmptyState title="Este configurador não tem revisão." description="Volte à lista e crie o configurador de novo." />

  const reload = async () => {
    await client.invalidateQueries({ queryKey: getGetConfiguratorQueryKey(id) })
    await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() })
    await Promise.all([detailQuery.refetch(), revisionQuery.refetch()])
    setNonce((n) => n + 1)
  }
  return <Editor key={`${revisionQuery.data.id}:${nonce}`} detail={detail} revision={revisionQuery.data} reload={reload} />
}

type Detail = ConfiguratorDetail

function Editor({ detail, revision, reload }: { detail: Detail; revision: RevisionView; reload: () => Promise<void> }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const canEdit = useCan('configurator.edit')
  const canApprove = useCan('configurator.approve')
  const canDelete = useCan('configurator.delete')
  const tablet = useMediaQuery(TABLET)
  const { options: reviseKey, renew: renewRevise } = useIdempotencyKey()

  const [view, setView] = useState(revision)
  const [base, setBase] = useState<Draft>(() => draftFrom(revision))
  const [draft, setDraft] = useState<Draft>(base)
  const [items, setItems] = useState<ReadonlyMap<string, ItemInfo>>(() => new Map(revision.items.map((i) => [i.id, { code: i.code, name: i.name, isActive: i.isActive }])))
  const [serverFields, setServerFields] = useState<{ fields: Record<string, string[]>; sent: number[] } | null>(null)
  const [conflict, setConflict] = useState(false)
  const [saving, setSaving] = useState(false)
  const [openQuestion, setOpenQuestion] = useState<string | null>(null)
  const [selectedTable, setSelectedTable] = useState(0)
  const [releasing, setReleasing] = useState(false)
  const [discarding, setDiscarding] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const [editing, setEditing] = useState(false)
  const [history, setHistory] = useState(false)
  const [justReleased, setJustReleased] = useState<number | null>(null)
  const [tab, setTab] = useUrlTab('perguntas')

  const isDraft = revision.status === 'Draft'
  const readOnly = !isDraft || !canEdit || !tablet
  const dirty = isDirty(base, draft)
  const released = detail.releasedRevisionId ? detail.revisions.find((r) => r.id === detail.releasedRevisionId) : undefined

  const adopt = (saved: RevisionView) => {
    const next = draftFrom(saved)
    next.questions.forEach((q, i) => { if (draft.questions[i]) carry(draft.questions[i], q) })
    setView(saved)
    setBase(next)
    setDraft(next)
    setOpenQuestion((current) => (current && draft.questions.findIndex((q) => uidOf(q) === current) >= 0 ? uidOf(next.questions[draft.questions.findIndex((q) => uidOf(q) === current)]) : null))
    setItems((prev) => new Map([...prev, ...saved.items.map((i) => [i.id, { code: i.code, name: i.name, isActive: i.isActive }] as const)]))
    client.setQueryData(getGetConfiguratorRevisionQueryKey(detail.id, revision.id), saved)
  }

  const save = async (): Promise<boolean> => {
    if (saving) return false
    setSaving(true)
    const { input, sentIndexes } = buildSaveInput(view, base, draft)
    try {
      const saved = await saveConfiguratorRevision(detail.id, revision.id, input)
      adopt(saved)
      setServerFields(null)
      setConflict(false)
      notifySuccess('Rascunho salvo')
      await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() })
      return true
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) {
        setConflict(true)
      } else if (error instanceof ApiError && error.status === 422) {
        setServerFields({ fields: error.fields, sent: sentIndexes })
        notifyError('O rascunho tem campos para corrigir. Eles estão marcados.')
      } else if (error instanceof ApiError && error.status === 429) {
        notifyError('Muitas gravações seguidas. Aguarde um instante e salve de novo.')
      } else if (error instanceof ApiError && error.status === 413) {
        notifyError('O rascunho ficou grande demais para gravar de uma vez. Salve em partes menores.')
      } else {
        notifyError(error instanceof ApiError ? error.message : 'Não foi possível salvar. Verifique a conexão e tente de novo.', () => void save())
      }
      return false
    } finally {
      setSaving(false)
    }
  }

  const addItems = (more: ReadonlyMap<string, ItemInfo>) => setItems((prev) => new Map([...prev, ...more]))
  const found = useRef(new Map<string, ComboOption>())
  const searchItems = async (term: string): Promise<ComboOption[]> => {
    const list = await searchConfiguratorItems({ q: term || undefined })
    return list.map((i) => { const o = { id: i.id, label: `${i.code} · ${i.name}`, hint: i.unitCode }; found.current.set(i.id, o); return o })
  }

  const fields = serverFields?.fields ?? {}
  const questionErrors = fieldMessages(fields, 'questions')
  const constantErrors = fieldMessages(fields, 'constants')
  const tableErrors = serverFields ? serverTableErrors(serverFields.fields, serverFields.sent, draft.tables) : new Map()
  const generalErrors = Object.entries(fields).filter(([path]) => !/^(questions|constants|tables)\b/.test(path))
  const errorCount = Object.keys(fields).length

  const goTab = (next: StepTab, focusId?: string) => {
    setTab(next)
    if (focusId) window.setTimeout(() => document.getElementById(focusId)?.focus(), 50)
  }

  const chips = situationChips({ releasedRevision: released?.revision ?? null, draftRevision: isDraft ? revision.revision : null, isActive: detail.isActive })
  const header = (
    <>
      <PageHeading title={`${detail.code} · ${detail.name}`} documentTitle={`Configurador ${detail.code}`}
        description={detail.description ?? undefined}
        meta={(
          <span className="flex flex-wrap items-center gap-2 text-sm">
            {chips.map((c) => <StatusChip key={c.label} tone={c.tone}>{c.label}</StatusChip>)}
            <span className="text-muted-foreground tabular-nums">Revisão {revision.revision}</span>
            {revision.status === 'Released' && revision.releasedAt ? <span className="text-muted-foreground">Liberado por {revision.releasedByName ?? 'usuário'} em {formatDateTime(revision.releasedAt)}</span> : null}
          </span>
        )}
        actions={(
          <span className="flex flex-wrap items-center gap-2">
            {isDraft && canEdit && tablet ? <button type="button" className={btnPrimary} onClick={() => void save()} disabled={saving || !dirty}>{saving ? 'Salvando…' : 'Salvar rascunho'}</button> : null}
            {isDraft && canApprove ? <button type="button" className={btn} onClick={() => setReleasing(true)}>Liberar revisão</button> : null}
            {!isDraft && canEdit && tablet ? (
              <ConfirmDialog verb="Revisar" done="Revisão criada" title={`Criar a revisão ${revision.revision + 1}?`}
                description={`Nasce um rascunho com as perguntas, constantes técnicas e tabelas da revisão ${revision.revision}. A revisão ${revision.revision} continua valendo até a nova ser liberada.`}
                trigger={<button type="button" className={btnPrimary}>Revisar</button>} onReload={reload}
                onConfirm={async () => { await reviseConfiguratorRevision(detail.id, revision.id, { version: revision.version }, reviseKey); renewRevise(); await reload() }} />
            ) : null}
            <Menu.Root>
              <Menu.Trigger className={`${btn} inline-flex items-center gap-1`}>Mais ações<ChevronDown aria-hidden="true" className="size-3.5" /></Menu.Trigger>
              <Menu.Portal>
                <Menu.Content align="end" className="z-40 min-w-52 rounded-md border border-border bg-popover p-1 text-popover-foreground shadow-lg">
                  <MenuItem onSelect={() => setHistory(true)}>Histórico de alterações</MenuItem>
                  {canEdit ? <MenuItem onSelect={() => setEditing(true)}>Editar dados do configurador</MenuItem> : null}
                  {isDraft && canDelete && detail.releasedRevisionId ? <MenuItem onSelect={() => setDiscarding(true)}>Descartar rascunho</MenuItem> : null}
                  {canDelete && detail.canDelete ? <MenuItem onSelect={() => setDeleting(true)}>Excluir configurador</MenuItem> : null}
                  {canDelete && !detail.canDelete && detail.isActive ? <MenuItem onSelect={() => void inactivateConfigurator(detail.id, { version: detail.version }).then(reload).then(() => notifySuccess('Configurador inativado'))}>Inativar configurador</MenuItem> : null}
                  {canDelete && !detail.isActive ? <MenuItem onSelect={() => void activateConfigurator(detail.id, { version: detail.version }).then(reload).then(() => notifySuccess('Configurador ativado'))}>Ativar configurador</MenuItem> : null}
                </Menu.Content>
              </Menu.Portal>
            </Menu.Root>
          </span>
        )} />
    </>
  )

  const questionsEmpty = draft.questions.length === 0
  return (
    <>
      {header}
      <div className="space-y-3">
        {!tablet ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Para editar o configurador, use um tablet ou um computador.</p> : null}
        {isDraft && released ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Revisão {revision.revision} em rascunho. A revisão {released.revision} continua valendo até esta ser liberada.</p> : null}
        {!isDraft ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Revisão liberada, só leitura. Para mudar, crie uma nova revisão com "Revisar".</p> : null}
        {conflict ? <ConflictBanner detailId={detail.id} revisionId={revision.id} opened={base} onReload={() => void reload()} /> : null}
        {errorCount > 0 ? (
          <div role="alert" className="rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">
            <b className="font-semibold">Corrija {errorCount === 1 ? '1 campo' : `${errorCount} campos`} antes de salvar.</b> Os campos com problema estão marcados em cada aba.
            {generalErrors.length > 0 ? <ul className="mt-1 list-disc pl-5">{generalErrors.map(([path, m]) => <li key={path}>{m.join(' ')}</li>)}</ul> : null}
          </div>
        ) : null}
        {justReleased !== null ? (
          <NextSteps onDismiss={() => setJustReleased(null)} steps={[
            { label: 'Revisar', onSelect: () => { setJustReleased(null) } },
            { label: 'Voltar aos configuradores', onSelect: () => void navigate({ to: '/app/configurador/modelos' } as never) },
          ]} />
        ) : null}
        {!questionsEmpty && draft.tables.length === 0 && isDraft && !readOnly ? (
          <NextSteps title="Próximo passo" onDismiss={() => undefined} steps={[{ label: 'Ir para Dados técnicos', onSelect: () => goTab('dados-tecnicos') }]} />
        ) : null}

        <Roadmap draft={draft} active={tab} onGo={goTab} canRelease={isDraft && canApprove} onRelease={() => setReleasing(true)} released={!isDraft} />

        <UrlTabs label="Seções do configurador" fallback="perguntas"
          tabs={[
            {
              id: 'perguntas', label: 'Perguntas', keepMounted: true,
              content: <>
                <QuestionsTab questions={draft.questions} onChange={(questions) => setDraft({ ...draft, questions })} readOnly={readOnly} errors={questionErrors}
                  otherKeys={[...draft.constants.map((c) => c.key), ...draft.tables.map((t) => t.key)]} lockedIds={NO_IDS} openUid={openQuestion} onOpen={setOpenQuestion} />
              </>,
            },
            {
              id: 'dados-tecnicos', label: 'Dados técnicos', keepMounted: true,
              content: <>
                <TechnicalDataTab constants={draft.constants} tables={draft.tables} onConstants={(constants) => setDraft({ ...draft, constants })} onTables={(tables) => setDraft({ ...draft, tables })}
                  readOnly={readOnly} canApprove={canApprove && isDraft} dirty={dirty} userNames={view.userNames} constantErrors={constantErrors} tableErrors={tableErrors}
                  otherKeys={draft.questions.map((q) => q.key)} items={items} addItems={addItems} searchItems={searchItems}
                  selectedTable={selectedTable} onSelectTable={setSelectedTable}
                  onValidate={async (ids) => {
                    const saved = await validateConfiguratorConstants(detail.id, revision.id, { version: view.version, constantIds: ids })
                    adopt(saved)
                  }} />
              </>,
            },
          ]} />
      </div>

      <UnsavedGuard when={dirty && isDraft && !readOnly} onSave={save} />
      {releasing ? (
        <ReleaseDialog detail={detail} revision={view} dirty={dirty} open onOpenChange={setReleasing}
          onRelease={async () => { await releaseConfiguratorRevision(detail.id, revision.id, { version: view.version }); setJustReleased(revision.revision); await reload() }} />
      ) : null}
      <ConfirmDialog destructive open={discarding} onOpenChange={setDiscarding} verb="Descartar rascunho" done="Rascunho descartado" title={`Descartar a revisão ${revision.revision} em rascunho?`}
        description={`O rascunho é apagado e a revisão ${released?.revision ?? ''} liberada continua valendo. A auditoria guarda quem descartou.`} onReload={reload}
        onConfirm={async () => { await discardConfiguratorRevision(detail.id, revision.id, { version: view.version }); setBase(draft); await reload() }} />
      <ConfirmDialog destructive open={deleting} onOpenChange={setDeleting} verb="Excluir configurador" done="Configurador excluído" title={`Excluir o configurador ${detail.code}?`}
        description="Ele não tem nenhuma revisão liberada. A exclusão é lógica e fica na auditoria." onReload={reload}
        onConfirm={async () => { await deleteConfigurator(detail.id, { version: detail.version }); setBase(draft); await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() }); await navigate({ to: '/app/configurador/modelos' } as never) }} />
      {editing ? <EditDetailsDialog detail={detail} open onOpenChange={setEditing} onSaved={reload} /> : null}
      <HistoryDialog detailId={detail.id} open={history} onOpenChange={setHistory} />
    </>
  )
}

function MenuItem({ children, onSelect }: { children: React.ReactNode; onSelect: () => void }) {
  return <Menu.Item onSelect={onSelect} className="cursor-pointer rounded-sm px-2 py-1.5 text-sm outline-none data-[highlighted]:bg-muted">{children}</Menu.Item>
}

