import * as Menu from '@radix-ui/react-dropdown-menu'
import { useQueryClient } from '@tanstack/react-query'
import { useNavigate, useParams } from '@tanstack/react-router'
import { ChevronDown } from 'lucide-react'
import { useMemo, useRef, useState } from 'react'
import {
  analyzeConfiguratorFormula, previewConfiguratorRename, useGetFormulaReference,
  activateConfigurator, deleteConfigurator, discardConfiguratorRevision, getGetConfiguratorQueryKey, getGetConfiguratorRevisionQueryKey, getListConfiguratorsQueryKey,
  inactivateConfigurator, releaseConfiguratorRevision, reviseConfiguratorRevision, saveConfiguratorRevision, searchConfiguratorItems, useGetConfigurator, useGetConfiguratorRevision, useListRuleKinds, deleteConfiguratorVariable,
  validateConfiguratorConstants,
} from '@/api/generated/bemaqui'
import type { ConfiguratorDetail, RenamePreview, RevisionView, ScenarioDoc, TestCaseRunView, UsageRef, VariableDoc } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import type { ComboOption } from '@/components/form/combobox'
import { Dica } from '@/help/Dica'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DialogMessage } from '@/components/ui/dialog-message'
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
import { type Draft, buildSaveInput, plural, carry, draftFrom, fieldMessages, isDirty, serverTableErrors, situationChips, uidOf } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, btnPrimary } from './fields'
import { ConflictBanner, EditDetailsDialog, HistoryDialog, ReleaseDialog, Roadmap, UnsavedGuard, type StepTab } from './EditorParts'
import { CalculationsTab } from './CalculationsTab'
import { ChecksTab } from './ChecksTab'
import { MaterialRulesTab } from './MaterialRulesTab'
import { QuestionsTab } from './QuestionsTab'
import { RoutingTab } from './RoutingTab'
import { type Created, QuickCreateDialog, type QuickKind } from './QuickCreate'
import { RuleProvider } from './rule-context'
import { ImportConfigurator } from './ImportConfigurator'
import { EngineCheckNote } from './EngineCheckNote'
import { SimulatePanel, type ScenarioRuns } from './SimulatePanel'
import { failingCases, simulateHintWithCases } from './caseHelpers'
import { releaseNote, scenariosSummary } from './simulation'
import { scopeOptions, type ScopeOption } from './rules'
import { TechnicalDataTab } from './TechnicalDataTab'
import type { ItemInfo } from './TableGrid'
import { type CompareRequest, RevisionsTab } from './RevisionsTab'
import { previousRevision } from './revisions'
import { RenameConfirm } from './RenameConfirm'
import { renamesOf } from './rename'
import { UsageProvider } from './UsedIn'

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
  const [exporting, setExporting] = useState(false)
  const [importNextDone, setImportNextDone] = useState(false)
  const [importing, setImporting] = useState(false)
  const [justReleased, setJustReleased] = useState<number | null>(null)
  const [tab, setTab] = useUrlTab('perguntas')
  const [quick, setQuick] = useState<{ kind: QuickKind; resolve: (v: ScopeOption | null) => void } | null>(null)
  const [simulating, setSimulating] = useState(false)
  const [askSaveToSimulate, setAskSaveToSimulate] = useState(false)
  const [runs, setRuns] = useState<ScenarioRuns | null>(null)
  const [caseRun, setCaseRun] = useState<{ version: number; run: TestCaseRunView } | null>(null)
  const [deletingVar, setDeletingVar] = useState<{ variable: VariableDoc; usedBy: readonly UsageRef[] } | null>(null)
  const ruleKinds = useListRuleKinds().data
  const functionsQuery = useGetFormulaReference({ query: { staleTime: Infinity } })
  const [compare, setCompare] = useState<CompareRequest | null>(null)
  const [renameAsk, setRenameAsk] = useState<{ preview: RenamePreview; resolve: (ok: boolean) => void } | null>(null)
  const functionList = functionsQuery.data?.functions
  // O editor da fórmula livre: as funções do motor (uma fonte só) e a análise do texto sobre a revisão gravada.
  const formulas = useMemo(() => (functionList ? {
    functions: functionList,
    analyze: (formula: string, expected: string | undefined, variableId: string | undefined) => analyzeConfiguratorFormula(detail.id, revision.id, { formula, expected: expected ?? null, variableId: variableId ?? null }),
  } : undefined), [functionList, detail.id, revision.id])

  const isDraft = revision.status === 'Draft'
  const readOnly = !isDraft || !canEdit || !tablet
  const dirty = isDirty(base, draft)
  const released = detail.releasedRevisionId ? detail.revisions.find((r) => r.id === detail.releasedRevisionId) : undefined

  const adopt = (saved: RevisionView, from: Draft = draft) => {
    const next = draftFrom(saved)
    next.questions.forEach((q, i) => { if (from.questions[i]) carry(from.questions[i], q) })
    setView(saved)
    setBase(next)
    setDraft(next)
    setOpenQuestion((current) => (current && from.questions.findIndex((q) => uidOf(q) === current) >= 0 ? uidOf(next.questions[from.questions.findIndex((q) => uidOf(q) === current)]) : null))
    setItems((prev) => new Map([...prev, ...saved.items.map((i) => [i.id, { code: i.code, name: i.name, isActive: i.isActive }] as const)]))
    client.setQueryData(getGetConfiguratorRevisionQueryKey(detail.id, revision.id), saved)
  }

  const save = async (): Promise<boolean> => (await persist(draft)) !== null

  /** CFG-02d CA 9: chave trocada no rascunho com fórmula livre que a usa: mostra o antes e o depois e só então grava ("Renomear"). `null` é desistir. */
  const confirmRenames = async (toSave: Draft): Promise<boolean | null> => {
    const renames = isDraft ? renamesOf(base, toSave) : []
    if (renames.length === 0) return false
    try {
      const preview = await previewConfiguratorRename(detail.id, revision.id, { renames })
      // Troca cruzada ou em cadeia (a → b com b → a): a gravação recusa; o aviso vem da prévia e nada é gravado.
      if (preview.conflict) {
        notifyError(preview.conflict)
        return null
      }
      if (preview.formulas.length === 0) return false
      return (await new Promise<boolean>((resolve) => setRenameAsk({ preview, resolve }))) ? true : null
    } catch {
      notifyError('Não foi possível conferir as fórmulas que usam a chave. Tente salvar de novo.')
      return null
    }
  }

  const persist = async (toSave: Draft, quiet = false): Promise<RevisionView | null> => {
    if (saving) return null
    const rewrite = await confirmRenames(toSave)
    if (rewrite === null) return null
    setSaving(true)
    const built = buildSaveInput(view, base, toSave)
    const { input, sentIndexes } = rewrite ? { ...built, input: { ...built.input, rewriteFormulas: true } } : built
    try {
      const saved = await saveConfiguratorRevision(detail.id, revision.id, input)
      adopt(saved, toSave)
      setServerFields(null)
      setConflict(false)
      if (!quiet) notifySuccess('Rascunho salvo')
      await client.invalidateQueries({ queryKey: getListConfiguratorsQueryKey() })
      return saved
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
      return null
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
  const generalErrors = Object.entries(fields).filter(([path]) => !/^(questions|constants|tables|variables|productRule|lines|checks|routingRules)\b/.test(path))
  const errorCount = Object.keys(fields).length

  const scope = scopeOptions(draft.questions, draft.constants, draft.variables)
  const createInPlace = (kind: QuickKind) => new Promise<ScopeOption | null>((resolve) => setQuick({ kind, resolve }))
  const finishCreate = async (created: Created | null) => {
    const pending = quick
    setQuick(null)
    if (!pending) return
    if (!created) return pending.resolve(null)
    const next: Draft = created.kind === 'question' ? { ...draft, questions: [...draft.questions, created.value] }
      : created.kind === 'constant' ? { ...draft, constants: [...draft.constants, created.value] } : { ...draft, variables: [...draft.variables, created.value] }
    const saved = await persist(next)
    if (!saved) return pending.resolve(null)
    const options = scopeOptions(saved.definition.questions, saved.definition.constants, saved.definition.variables ?? [])
    pending.resolve(options.find((o) => o.kind === created.kind && o.key === created.value.key) ?? null)
  }
  const ruleContext = {
    scope, tables: draft.tables, searchItems, readOnly, formulas,
    itemLabel: (itemId: string) => { const i = items.get(itemId); return i ? `${i.code} · ${i.name}` : found.current.get(itemId)?.label },
    create: createInPlace,
  }
  const allKeys = [...draft.questions.map((q) => q.key), ...draft.constants.map((c) => c.key), ...draft.tables.map((t) => t.key)].map((k) => k ?? '')
  const goFinding = (target: string) => goTab(target === 'produto' || target === 'regras' ? 'regras-de-material' : target === 'calculos' ? 'calculos' : target === 'verificacoes' ? 'verificacoes' : target === 'roteiro' ? 'roteiro' : 'dados-tecnicos')
  const insights = view.insights ?? { usage: [], lines: [] }
  const removeVariable = async (variable: VariableDoc, confirmUse: boolean) => {
    if (!variable.id) return setDraft({ ...draft, variables: draft.variables.filter((v) => v !== variable) })
    const saved = dirty ? await persist(draft) : view
    if (!saved) return
    try {
      const result = await deleteConfiguratorVariable(detail.id, revision.id, variable.id, { version: saved.version, confirmUse })
      adopt(result, draftFrom(result))
      notifySuccess('Cálculo excluído')
    } catch (error) {
      notifyError(error instanceof ApiError ? error.message : 'Não foi possível excluir o cálculo.')
    }
  }
  const saveScenarios = (scenarios: ScenarioDoc[]) => persist({ ...draft, scenarios }, true)
  const goRef = (ref: UsageRef) => goTab(ref.kind === 'question' ? 'perguntas' : ref.kind === 'constant' || ref.kind === 'table' ? 'dados-tecnicos' : ref.kind === 'variable' ? 'calculos' : ref.kind === 'check' ? 'verificacoes' : ref.kind === 'routing' ? 'roteiro' : 'regras-de-material')
  const goElement = (element: string, _id: string | null) => (element === 'scenario' ? openSimulate() : goRef({ kind: element, id: _id ?? '', label: '' }))
  const openCompare = (request: CompareRequest) => { setCompare(request); setTab('revisoes') }
  const previous = previousRevision(detail.revisions, revision.id)
  const goRule = (kind: string, _id: string | null) => goTab(kind === 'variable' ? 'calculos' : kind === 'check' ? 'verificacoes' : kind === 'routing' ? 'roteiro' : 'regras-de-material')
  const openSimulate = () => (dirty && isDraft && canEdit ? setAskSaveToSimulate(true) : setSimulating(true))
  const runsNow = runs?.hash === view.definitionHash ? runs.outcomes : null
  // CFG-02c: casos de teste. O resultado da última rodada só vale para a versão gravada da revisão.
  const testCases = view.health.testCases ?? 0
  const caseRunNow = caseRun?.version === view.version ? caseRun.run : null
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
            {view.importOrigin === 'sample' ? <StatusChip tone="info">Exemplo</StatusChip> : view.importOrigin === 'file' ? <StatusChip tone="info">Importado de arquivo</StatusChip> : null}
            <span className="text-muted-foreground tabular-nums">Revisão {revision.revision}</span>
            {revision.status === 'Released' && revision.releasedAt ? <span className="text-muted-foreground">Liberado por {revision.releasedByName ?? 'usuário'} em {formatDateTime(revision.releasedAt)}</span> : null}
          </span>
        )}
        actions={(
          <span className="flex flex-wrap items-center gap-2">
            {isDraft && canEdit && tablet ? <button type="button" className={btnPrimary} onClick={() => void save()} disabled={saving || !dirty}>{saving ? 'Salvando…' : 'Salvar rascunho'}</button> : null}
            <button type="button" className={btn} onClick={openSimulate}>Simular</button>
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
                  {previous ? <MenuItem onSelect={() => openCompare({ from: previous.id, to: revision.id })}>Comparar com a anterior</MenuItem> : null}
                  {canApprove ? <MenuItem onSelect={() => setExporting(true)}>Exportar arquivo</MenuItem> : null}
                  {canEdit && !detail.draftRevisionId && detail.releasedRevisionId ? <MenuItem onSelect={() => setImporting(true)}>Importar arquivo como nova revisão</MenuItem> : null}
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
  const brokenRules = draft.lines.filter((l) => (l.problems?.length ?? 0) > 0).length
  return (
    <>
      {header}
      <div className="space-y-3">
        {!tablet ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Para editar o configurador, use um tablet ou um computador.</p> : null}
        {isDraft && released ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Revisão {revision.revision} em rascunho. A revisão {released.revision} continua valendo até esta ser liberada.</p> : null}
        {!isDraft ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Revisão liberada, só leitura. Para mudar, crie uma nova revisão com "Revisar".</p> : null}
        {!isDraft ? <EngineCheckNote configuratorId={detail.id} canEdit={canEdit} /> : null}
        {!isDraft && view.testCasesPassed == null ? (
          <p role="note" className="flex flex-wrap items-center gap-2 rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
            Esta revisão foi liberada sem casos de teste. A próxima liberação exige ao menos um.
            <button type="button" className={btn} onClick={openSimulate}>Promover cenários</button>
          </p>
        ) : null}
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
        {view.importOrigin && isDraft && !importNextDone ? (
          <NextSteps onDismiss={() => setImportNextDone(true)} steps={[
            ...(brokenRules > 0 ? [{ label: `Corrigir ${brokenRules} ${brokenRules === 1 ? 'item' : 'itens'}`, onSelect: () => goTab('regras-de-material') }] : []),
            { label: 'Simular', onSelect: openSimulate },
          ]} />
        ) : null}
        {!questionsEmpty && draft.tables.length === 0 && isDraft && !readOnly ? (
          <NextSteps title="Próximo passo" onDismiss={() => undefined} steps={[{ label: 'Ir para Dados técnicos', onSelect: () => goTab('dados-tecnicos') }]} />
        ) : null}

        <Roadmap draft={draft} active={tab} onGo={goTab} canRelease={isDraft && canApprove} onRelease={() => setReleasing(true)} released={!isDraft}
          onSimulate={openSimulate} simulateHint={simulateHintWithCases(testCases, caseRunNow?.passed ?? null, scenariosSummary(draft.scenarios.length, runsNow))}
          simulateOk={testCases > 0 ? !!caseRunNow && caseRunNow.failed === 0 : draft.scenarios.length > 0 && !!runsNow && [...runsNow.values()].every((o) => o.kind === 'done' && o.status === 'Equal')} />

        <RuleProvider value={ruleContext}>
        <UsageProvider value={{ insights, go: goRef }}>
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
              id: 'calculos', label: 'Cálculos', keepMounted: true,
              content: <CalculationsTab variables={draft.variables} onChange={(variables) => setDraft({ ...draft, variables })} kinds={ruleKinds} insights={insights} otherKeys={allKeys}
                serverErrors={fields} readOnly={readOnly} onGo={(ref) => goTab(ref.kind === 'question' ? 'perguntas' : ref.kind === 'constant' ? 'dados-tecnicos' : 'calculos')}
                onDelete={(variable, usedBy) => (usedBy.length > 0 ? setDeletingVar({ variable, usedBy }) : void removeVariable(variable, false))} />,
            },
            {
              id: 'regras-de-material', label: 'Regras de material', keepMounted: true,
              content: <MaterialRulesTab product={draft.productRule} lines={draft.lines} onProduct={(productRule) => setDraft({ ...draft, productRule })} onLines={(lines) => setDraft({ ...draft, lines })}
                kinds={ruleKinds} insights={insights} serverErrors={fields} readOnly={readOnly} />,
            },
            {
              id: 'roteiro', label: 'Roteiro',
              content: <RoutingTab rules={draft.routingRules} reference={draft.routingReference} onRules={(routingRules) => setDraft({ ...draft, routingRules })}
                onReference={(routingReference) => setDraft({ ...draft, routingReference })} kinds={ruleKinds} serverErrors={fields} readOnly={readOnly} onSimulate={openSimulate} />,
            },
            {
              id: 'verificacoes', label: 'Verificações', keepMounted: true,
              content: <ChecksTab checks={draft.checks} onChange={(checks) => setDraft({ ...draft, checks })} kinds={ruleKinds} serverErrors={fields} readOnly={readOnly} />,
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
            {
              id: 'revisoes', label: 'Revisões',
              content: <RevisionsTab detail={detail} draftId={isDraft ? revision.id : null} request={compare} onRequest={setCompare} onGo={goElement} onSimulate={openSimulate} onRelease={isDraft && canApprove ? () => setReleasing(true) : null} />,
            },
          ]} />
        </UsageProvider>
        </RuleProvider>
      </div>
      {simulating ? (
        <SimulatePanel detail={detail} revision={view} canEdit={canEdit} canApprove={canApprove} tablet={tablet} runs={runs} onRuns={setRuns} caseRun={caseRunNow} onCaseRun={(run) => setCaseRun(run ? { version: view.version, run } : null)} onAdopt={(saved) => adopt(saved, draftFrom(saved))} onSaveScenarios={saveScenarios} onGoRule={goRule} onClose={() => setSimulating(false)} />
      ) : null}
      <ConfirmDialog open={askSaveToSimulate} onOpenChange={setAskSaveToSimulate} verb="Salvar rascunho para simular" done="Rascunho salvo" title="Salvar o rascunho para simular?"
        description="A simulação roda sempre a revisão gravada. O que você mudou nesta tela ainda não foi gravado."
        onConfirm={async () => { if (!(await save())) throw new DialogMessage('Corrija os campos marcados e tente de novo.'); setSimulating(true) }} />
      {quick ? <QuickCreateDialog kind={quick.kind} takenKeys={[...allKeys, ...draft.variables.map((v) => v.key ?? "")]} kinds={ruleKinds} onDone={(c) => void finishCreate(c)} /> : null}
      {deletingVar ? (
        <ConfirmDialog destructive open onOpenChange={(o) => !o && setDeletingVar(null)} verb="Excluir cálculo" done="Cálculo excluído" title={`Excluir o cálculo ${deletingVar.variable.label}?`}
          description={`${plural(deletingVar.usedBy.length, 'regra usa', 'regras usam')} este cálculo: ${deletingVar.usedBy.map((u) => u.label).join(', ')}. Elas ficam "Com erro" até você escolher outro valor. O rascunho é salvo agora.`}
          onReload={reload} onConfirm={async () => { await removeVariable(deletingVar.variable, true); setDeletingVar(null) }} />
      ) : null}

      <ConfirmDialog open={exporting} onOpenChange={setExporting} verb="Exportar" done="Arquivo exportado" title={`Exportar a revisão ${revision.revision}?`}
        description={(
          <span className="space-y-2">
            <span className="block">Este arquivo contém todas as regras de cálculo da empresa. Guarde em lugar seguro. Ele leva as regras, fórmulas e tabelas desta revisão e não leva custo, preço, usuários nem dados do tenant. A exportação fica registrada na auditoria e pede o código da verificação em duas etapas.<Dica nome="Exportar" texto={CONFIGURATOR_DICAS.exportar} /></span>
            <span className="block text-muted-foreground">Para usar em outro ambiente, importe-o em "Importar arquivo".</span>
          </span>
        )}
        onConfirm={() => apiDownload(`/api/v1/configurator/configurators/${detail.id}/revisions/${revision.id}/export`, `${detail.code}-rev${revision.revision}.json`)} />
      {importing ? <ImportConfigurator open onOpenChange={setImporting} configuratorId={detail.id} /> : null}
      <UnsavedGuard when={dirty && isDraft && !readOnly} onSave={save} />
      {releasing ? (
        <ReleaseDialog detail={detail} revision={view} dirty={dirty} open onOpenChange={setReleasing} onGoFinding={goFinding}
          onSeeChanges={(from) => { setReleasing(false); openCompare({ from, to: revision.id }) }} scenarioNote={releaseNote(draft.scenarios.length, runsNow)}
          onRelease={async () => {
            try {
              await releaseConfiguratorRevision(detail.id, revision.id, { version: view.version })
            } catch (error) {
              // CFG-02c CA 9: a lista dos casos que falharam vem no 422; o diálogo mostra o motivo de cada um.
              if (error instanceof ApiError && (error.code === 'test_cases_failing' || error.code === 'test_cases_missing')) throw new DialogMessage([error.message, ...failingCases(error.fields)].join(' '))
              throw error
            }
            setJustReleased(revision.revision)
            await reload()
          }} />
      ) : null}
      {renameAsk ? <RenameConfirm preview={renameAsk.preview} onDone={(ok) => { renameAsk.resolve(ok); setRenameAsk(null) }} /> : null}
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

