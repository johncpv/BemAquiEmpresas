import * as Dialog from '@radix-ui/react-dialog'
import { useEffect, useMemo, useRef, useState } from 'react'
import { runConfiguratorTestCases, simulateConfiguratorRevision } from '@/api/generated/bemaqui'
import type { ConfiguratorDetail, ExpectedLineDoc, QuestionDoc, RevisionView, ScenarioDoc, TestCaseRunView } from '@/api/generated/model'
import { QuestionKind } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { DialogMessage } from '@/components/ui/dialog-message'
import { notifySuccess } from '@/components/ui/messages'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, input } from './fields'
import { ScenarioSection, type RunProgress } from './ScenarioSection'
import { SimulationResult } from './SimulationResult'
import { AcceptDialog, CaseRunPanel, DemoteDialog, PromoteDialog } from './TestCases'
import { type AnswerDraft, type RunOutcome, answersFromScenario, buildAnswers, initialAnswers, outcomeOf, resultSummary, toScenarioAnswers } from './simulation'
import { toSimError, useSimulation } from './useSimulation'

const sleep = (ms: number) => new Promise<void>((resolve) => window.setTimeout(resolve, ms))

/** O que o "Rodar todos" guarda para o roteiro e para a confirmação de liberar: o resultado de cada cenário e para qual definição (hash) valeu. */
export interface ScenarioRuns { hash: string; outcomes: ReadonlyMap<string, RunOutcome> }

const sameAnswers = (a: readonly { key: string; value: string }[], b: readonly { key: string; value: string }[]) =>
  JSON.stringify([...a].sort((x, y) => x.key.localeCompare(y.key))) === JSON.stringify([...b].sort((x, y) => x.key.localeCompare(y.key)))

/**
 * Simular (CFG-02b CA 1 a 22 e 31): perguntas e cenários à esquerda, resultado à direita, com a revisão simulada no cabeçalho e o texto fixo "Simulação: nada vira
 * memorial." Roda sempre a revisão gravada (o corpo leva só as respostas). A 400 px as colunas empilham e "Ver resultado" fica fixo no rodapé.
 */
export function SimulatePanel({ detail, revision, canEdit, canApprove = false, tablet, runs, onRuns, caseRun, onCaseRun, onAdopt, onSaveScenarios, onGoRule, onClose }: {
  detail: ConfiguratorDetail
  revision: RevisionView
  canEdit: boolean
  /** Trocar o esperado ou tirar um caso da trava pede quem aprova (CFG-E2, revisão de segurança M-1). */
  canApprove?: boolean
  tablet: boolean
  runs: ScenarioRuns | null
  onRuns: (runs: ScenarioRuns) => void
  /** Último "Rodar casos de teste" desta revisão (CFG-02c), para o passo Simular do roteiro. */
  caseRun: TestCaseRunView | null
  onCaseRun: (run: TestCaseRunView | null) => void
  /** Adota a revisão devolvida por promover, voltar a cenário ou gravar o resultado atual. */
  onAdopt: (view: RevisionView) => void
  /** Grava os cenários como um salvar do rascunho; devolve a revisão gravada ou nulo se não gravou. */
  onSaveScenarios: (scenarios: ScenarioDoc[]) => Promise<RevisionView | null>
  onGoRule: (kind: string, id: string | null) => void
  onClose: () => void
}) {
  const questions = revision.definition.questions
  const scenarios = useMemo(() => revision.definition.scenarios ?? [], [revision.definition.scenarios])
  const isDraft = revision.status === 'Draft'
  const hasRules = !!revision.definition.productRule || (revision.definition.lines ?? []).length > 0
  const [answers, setAnswers] = useState<AnswerDraft>(() => initialAnswers(questions))
  const [touched, setTouched] = useState<ReadonlySet<string>>(new Set())
  const [activeId, setActiveId] = useState<string | null>(null)
  const [ignored, setIgnored] = useState(0)
  const [mobile, setMobile] = useState<'answers' | 'result'>('answers')
  const [progress, setProgress] = useState<RunProgress | null>(null)
  const cancel = useRef(false)
  const [casesRunning, setCasesRunning] = useState(false)
  const [casesError, setCasesError] = useState<string | null>(null)
  const built = useMemo(() => buildAnswers(questions, answers), [questions, answers])
  const invalid = Object.keys(built.errors).length > 0
  const { state, retry } = useSimulation({ configuratorId: detail.id, revisionId: revision.id, body: invalid ? null : built.body, scenarioId: activeId, enabled: hasRules })
  const active = scenarios.find((s) => s.id === activeId)
  const modified = !!active && !sameAnswers(toScenarioAnswers(questions, answers), (active.answers ?? []).filter((a) => questions.some((q) => q.key === a.key)))
  const suggestions = new Map((state.view?.suggestions ?? []).map((s) => [s.questionKey, s]))
  const outcomes = runs?.hash === revision.definitionHash ? runs.outcomes : new Map<string, RunOutcome>()
  const announce = state.phase === 'loading' ? 'Calculando…' : state.phase === 'ready' && state.view ? resultSummary(state.view) : ''

  useEffect(() => () => { cancel.current = true }, [])

  const setAnswer = (key: string, value: string) => { setAnswers((a) => ({ ...a, [key]: value })); setTouched((t) => new Set(t).add(key)) }
  const open = (scenario: ScenarioDoc) => {
    const loaded = answersFromScenario(questions, scenario)
    setAnswers(loaded.answers)
    setIgnored(loaded.ignored)
    setActiveId(scenario.id ?? null)
    setTouched(new Set(questions.map((q) => q.key)))
  }
  const clear = () => { setAnswers(initialAnswers(questions)); setActiveId(null); setIgnored(0); setTouched(new Set()) }

  /** Grava o rascunho com os cenários novos (um salvar da revisão); devolve o que foi gravado para achar o id do cenário novo. */
  const mutate = async (change: (list: ScenarioDoc[]) => ScenarioDoc[]): Promise<RevisionView> => {
    const saved = await onSaveScenarios(change([...scenarios]))
    if (!saved) throw new DialogMessage('Não foi possível gravar o cenário. Confira o aviso no editor e tente de novo.')
    return saved
  }
  const saveCurrent = async (name: string, notes: string) => {
    const before = new Set(scenarios.map((s) => s.id))
    const saved = await mutate((list) => [...list, { id: null, name, notes: notes || null, answers: toScenarioAnswers(questions, answers), expected: [] }])
    const created = (saved.definition.scenarios ?? []).find((s) => !before.has(s.id))
    if (created) { setActiveId(created.id ?? null); setIgnored(0) }
  }
  /** O resultado da última rodada deste cenário deixa de valer quando ele muda. */
  const forget = (id: string) => { if (runs) onRuns({ hash: runs.hash, outcomes: new Map([...runs.outcomes].filter(([key]) => key !== id)) }) }
  const replace = async (id: string, change: (s: ScenarioDoc) => ScenarioDoc) => { const saved = await mutate((list) => list.map((s) => (s.id === id ? change(s) : s))); forget(id); return saved }

  const runAll = async () => {
    cancel.current = false
    const results = new Map<string, RunOutcome>()
    setProgress({ done: 0, total: scenarios.length, waiting: 0 })
    for (const scenario of scenarios) {
      if (cancel.current) break
      for (let attempt = 0; ; attempt++) {
        try {
          results.set(scenario.id!, outcomeOf(await simulateConfiguratorRevision(detail.id, revision.id, { answers: null, scenarioId: scenario.id })))
          break
        } catch (error) {
          if (error instanceof ApiError && error.status === 429 && error.code !== 'calculation_busy' && attempt < 3 && !cancel.current) {
            // A cota é de 30 por minuto: espera a janela passar e tenta o mesmo cenário de novo.
            for (let left = 60; left > 0 && !cancel.current; left--) { setProgress((p) => p && { ...p, waiting: left }); await sleep(1000) }
            setProgress((p) => p && { ...p, waiting: 0 })
            continue
          }
          results.set(scenario.id!, error instanceof ApiError && error.status === 422 ? { kind: 'invalid', message: error.message } : { kind: 'failed', message: toSimError(error).message })
          break
        }
      }
      setProgress((p) => p && { ...p, done: p.done + 1 })
      onRuns({ hash: revision.definitionHash, outcomes: new Map(results) })
    }
    setProgress(null)
    if (!cancel.current) notifySuccess('Cenários rodados')
  }

  const runCases = async () => {
    setCasesRunning(true)
    setCasesError(null)
    try {
      onCaseRun(await runConfiguratorTestCases(detail.id, revision.id, { scenarioId: null }))
    } catch (error) {
      setCasesError(error instanceof ApiError ? (error.status === 429 ? 'Muitas execuções seguidas. Aguarde um instante e rode de novo.' : error.message) : 'Não foi possível rodar os casos. Confira a conexão e tente de novo.')
    } finally {
      setCasesRunning(false)
    }
  }
  const caseActions = canEdit && isDraft ? (scenario: ScenarioDoc) => (
    scenario.isTestCase ? (canApprove ? (
      <>
        <AcceptDialog detail={detail} revision={revision} scenario={scenario} onAdopt={onAdopt} />
        <DemoteDialog detail={detail} revision={revision} scenario={scenario} onAdopt={onAdopt} trigger={<button type="button" className={btn}>Voltar a cenário</button>} />
      </>
    ) : null) : <PromoteDialog detail={detail} revision={revision} scenario={scenario} onAdopt={onAdopt} />
  ) : undefined

  const groups = useMemo(() => {
    const map = new Map<string, QuestionDoc[]>()
    for (const q of questions) map.set(q.groupName ?? '', [...(map.get(q.groupName ?? '') ?? []), q])
    return [...map.entries()]
  }, [questions])

  const revisionLabel = `${isDraft ? 'Rascunho da' : 'Liberada'} rev. ${revision.revision}`
  const fieldError = (q: QuestionDoc) => state.error?.fields[q.key] ?? (touched.has(q.key) ? built.errors[q.key] : undefined)
  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed inset-0 z-50 flex flex-col bg-background text-foreground sm:inset-3 sm:rounded-md sm:border sm:border-border sm:shadow-lg">
          <header className="flex flex-wrap items-start justify-between gap-2 border-b border-border px-4 py-3">
            <div>
              <Dialog.Title className="text-base font-semibold">Simular · {detail.code}<Dica nome="Simulação" texto={CONFIGURATOR_DICAS.simulacao} /></Dialog.Title>
              <Dialog.Description className="text-sm text-muted-foreground"><b className="tabular-nums">{revisionLabel}</b> · Simulação: nada vira memorial.</Dialog.Description>
            </div>
            <Dialog.Close className={btn}>Fechar</Dialog.Close>
          </header>
          <div role="status" aria-live="polite" className="sr-only">{announce}</div>
          <div className="grid min-h-0 flex-1 gap-4 overflow-y-auto p-4 pb-20 md:grid-cols-[minmax(300px,380px)_1fr] md:overflow-hidden md:pb-4">
            <div className={cn('space-y-3 md:overflow-y-auto md:pr-1', mobile === 'result' && 'max-md:hidden')}>
              <section aria-labelledby="sim-respostas" className="space-y-3">
                <div className="flex items-center justify-between gap-2"><h3 id="sim-respostas" className="text-sm font-semibold">Respostas da obra</h3><button type="button" className={btn} onClick={clear}>Limpar respostas</button></div>
                {questions.length === 0 ? <p className="text-sm text-muted-foreground">Este configurador ainda não tem perguntas.</p> : groups.map(([group, list]) => (
                  <fieldset key={group} className="space-y-2 rounded-md border border-border p-3">
                    {group ? <legend className="px-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">{group}</legend> : null}
                    {list.map((q) => <QuestionField key={q.key} question={q} value={answers[q.key] ?? ''} error={fieldError(q)} suggestion={suggestions.get(q.key)} onChange={(v) => setAnswer(q.key, v)} />)}
                  </fieldset>
                ))}
              </section>
              <ScenarioSection scenarios={scenarios} canEdit={canEdit && isDraft} tablet={tablet} activeId={activeId} modified={modified} ignored={ignored} outcomes={outcomes} progress={progress}
                canSaveCurrent={!invalid} caseActions={caseActions} onOpen={open} onSaveCurrent={saveCurrent}
                onRename={(id, name, notes) => replace(id, (s) => ({ ...s, name, notes: notes || null }))}
                onUpdateAnswers={(id) => replace(id, (s) => ({ ...s, answers: toScenarioAnswers(questions, answers) }))}
                onSetExpected={(id, lines: ExpectedLineDoc[]) => replace(id, (s) => ({ ...s, expected: lines }))}
                onDelete={async (id) => { await mutate((list) => list.filter((s) => s.id !== id)); forget(id); setActiveId(null); setIgnored(0) }}
                onRunAll={() => void runAll()} onCancelRun={() => { cancel.current = true }} />
              <CaseRunPanel run={caseRun} running={casesRunning} error={casesError} onRun={() => void runCases()} onSimulate={() => undefined} />
            </div>
            <div className={cn('space-y-3 md:overflow-y-auto', mobile === 'answers' && 'max-md:hidden')}>
              {!hasRules ? (
                <EmptyState title="Ainda não há regras." description="Defina o Produto e uma regra de material para simular."
                  action={<button type="button" className={btn} onClick={() => { onClose(); onGoRule('product', null) }}>Ir para Regras de material</button>} />
              ) : (
                <>
                  {invalid && !state.view ? <p role="note" className="rounded-md border border-border bg-muted px-3 py-2 text-sm">Responda as perguntas ao lado para ver o resultado.</p> : null}
                  {state.phase === 'loading' ? <p className="text-sm font-medium text-muted-foreground">Calculando…</p> : null}
                  {state.phase === 'error' && state.error ? (
                    state.view ? (
                      <div role="alert" className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">
                        <span>{state.error.message}</span>{state.error.status !== 422 ? <button type="button" className={btn} onClick={retry}>Tentar de novo</button> : null}
                      </div>
                    ) : <ErrorState title="Não foi possível simular." message={state.error.message} onRetry={state.error.status === 422 ? undefined : retry} />
                  ) : null}
                  {state.view ? <SimulationResult view={state.view} onGoRule={(kind, id) => { onClose(); onGoRule(kind, id) }} onCopied={() => notifySuccess('Lista copiada')} />
                    : state.phase === 'loading' ? <div className="space-y-2"><Skeleton className="h-8" /><Skeleton className="h-24" /><Skeleton className="h-40" /></div> : null}
                </>
              )}
            </div>
          </div>
          <div className="fixed inset-x-0 bottom-0 border-t border-border bg-background p-3 md:hidden">
            <button type="button" className="min-h-11 w-full rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground" onClick={() => setMobile(mobile === 'answers' ? 'result' : 'answers')}>
              {mobile === 'answers' ? 'Ver resultado' : 'Voltar às respostas'}
            </button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

export function QuestionField({ question: q, value, error, suggestion, onChange }: { question: QuestionDoc; value: string; error?: string; suggestion?: { value: string; unit?: string | null }; onChange: (value: string) => void }) {
  const id = `sim-${q.key}`
  const describedBy = [error ? `${id}-err` : '', suggestion && value.trim() === '' ? `${id}-sug` : '', q.helpText ? `${id}-help` : ''].filter(Boolean).join(' ') || undefined
  const common = { id, 'aria-invalid': !!error, 'aria-describedby': describedBy, className: input }
  return (
    <div className="space-y-1 text-sm">
      <label htmlFor={id} className="font-medium">{q.label}{q.unitLabel ? <span className="font-normal text-muted-foreground"> ({q.unitLabel})</span> : null}{!q.isRequired ? <span className="font-normal text-muted-foreground"> · opcional</span> : null}</label>
      {q.kind === QuestionKind.Option ? (
        <select {...common} value={value} onChange={(e) => onChange(e.target.value)}>
          <option value="">{q.isRequired ? 'Escolha…' : 'Sem resposta'}</option>
          {(q.options ?? []).map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
        </select>
      ) : q.kind === QuestionKind.Boolean ? (
        <select {...common} value={value} onChange={(e) => onChange(e.target.value)}>
          <option value="">{q.isRequired ? 'Escolha…' : 'Sem resposta'}</option>
          <option value="true">Sim</option>
          <option value="false">Não</option>
        </select>
      ) : (
        <input {...common} type="text" inputMode="decimal" value={value} onChange={(e) => onChange(e.target.value)} />
      )}
      {suggestion && value.trim() === '' ? <p id={`${id}-sug`} className="text-xs text-foreground"><b>Sugerido:</b> <span className="tabular-nums">{suggestion.value.replace('.', ',')}{suggestion.unit ? ` ${suggestion.unit}` : ''}</span></p> : null}
      {q.helpText ? <p id={`${id}-help`} className="text-xs text-muted-foreground">{q.helpText}</p> : null}
      {error ? <p id={`${id}-err`} role="alert" className="text-xs text-crit-ink">{error}</p> : null}
    </div>
  )
}
