import { type ReactNode, useEffect, useMemo, useState } from 'react'
import { resolveConfiguratorItems } from '@/api/generated/bemaqui'
import type { ConfiguratorItemChoice, ExpectedLineDoc, ScenarioDoc } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { StatusChip, type StatusTone } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { parseTabular, plural } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { Field, btn, btnPrimary, input } from './fields'
import { MAX_SCENARIOS, type RunOutcome, expectedCodes, outcomeLabel, parseExpectedText, previewExpected, toExpectedLines } from './simulation'

export interface RunProgress { done: number; total: number; waiting: number }

const TONE: Record<string, StatusTone> = { Equal: 'ok', Different: 'crit', Pending: 'warn', NoExpected: 'neutral' }

const toneOf = (o: RunOutcome): StatusTone => (o.kind === 'done' ? TONE[o.status] ?? 'neutral' : 'crit')

/** Cenários (CFG-02b CA 15 a 22): lista, abrir, salvar as respostas, lista esperada, "Rodar todos". Só o rascunho muda; a liberada só roda. */
export function ScenarioSection({ scenarios, canEdit, tablet, activeId, modified, ignored, outcomes, progress, canSaveCurrent, caseActions, onOpen, onSaveCurrent, onRename, onUpdateAnswers, onSetExpected, onDelete, onRunAll, onCancelRun }: {
  scenarios: readonly ScenarioDoc[]
  canEdit: boolean
  tablet: boolean
  activeId: string | null
  modified: boolean
  ignored: number
  outcomes: ReadonlyMap<string, RunOutcome>
  progress: RunProgress | null
  canSaveCurrent: boolean
  /** Ações de caso de teste (CFG-02c): promover, gravar o resultado atual e voltar a cenário. */
  caseActions?: (scenario: ScenarioDoc) => ReactNode
  onOpen: (scenario: ScenarioDoc) => void
  onSaveCurrent: (name: string, notes: string) => Promise<unknown>
  onRename: (id: string, name: string, notes: string) => Promise<unknown>
  onUpdateAnswers: (id: string) => Promise<unknown>
  onSetExpected: (id: string, lines: ExpectedLineDoc[]) => Promise<unknown>
  onDelete: (id: string) => Promise<unknown>
  onRunAll: () => void
  onCancelRun: () => void
}) {
  const active = scenarios.find((s) => s.id === activeId)
  const full = scenarios.length >= MAX_SCENARIOS
  return (
    <section aria-labelledby="sim-cenarios" className="space-y-2 rounded-md border border-border p-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 id="sim-cenarios" className="text-sm font-semibold">Cenários ({scenarios.length})<Dica nome="Cenário" texto={CONFIGURATOR_DICAS.cenario} /></h3>
        <div className="flex flex-wrap gap-2">
          {canEdit ? <NameDialog verb="Salvar estas respostas" done="Cenário salvo" title="Salvar estas respostas como cenário" initial={{ name: '', notes: '' }} disabled={!canSaveCurrent || full}
            trigger={<button type="button" className={btn} disabled={!canSaveCurrent || full} title={full ? `O limite é de ${MAX_SCENARIOS} cenários.` : undefined}>Salvar estas respostas</button>}
            onSubmit={(name, notes) => onSaveCurrent(name, notes)} /> : null}
          {scenarios.length > 0 ? (progress
            ? <button type="button" className={btn} onClick={onCancelRun}>Parar</button>
            : <button type="button" className={btnPrimary} onClick={onRunAll}>Rodar todos</button>) : null}
        </div>
      </div>
      {progress ? (
        <p role="status" aria-live="polite" className="text-sm tabular-nums">
          {progress.waiting > 0 ? `Aguardando o limite de simulações por minuto (${progress.waiting} s)… ` : 'Rodando… '}{progress.done} de {progress.total}
        </p>
      ) : null}
      {scenarios.length === 0 ? (
        <p className="text-sm text-muted-foreground">Nenhum cenário ainda. Responda as perguntas de uma obra de teste e use "Salvar estas respostas" para repetir a conferência a cada regra corrigida.</p>
      ) : (
        <ul className="space-y-1">
          {scenarios.map((s) => {
            const outcome = outcomes.get(s.id ?? '')
            return (
              <li key={s.id} className="flex flex-wrap items-center justify-between gap-2">
                <button type="button" aria-pressed={s.id === activeId} onClick={() => onOpen(s)} className={`text-left text-sm font-medium underline-offset-2 hover:underline ${s.id === activeId ? 'text-primary' : ''}`}>{s.name}</button>
                {s.isTestCase ? <StatusChip tone="info">Caso de teste</StatusChip> : null}
                {outcome ? <StatusChip tone={toneOf(outcome)}>{outcomeLabel(outcome)}</StatusChip> : (s.expected ?? []).length > 0 ? <span className="text-xs text-muted-foreground">{plural(s.expected!.length, 'linha esperada', 'linhas esperadas')}</span> : null}
              </li>
            )
          })}
        </ul>
      )}
      {active ? (
        <div className="space-y-2 rounded-md bg-muted p-2 text-sm">
          <p><b>{active.name}</b>{active.notes ? <span className="block text-muted-foreground">{active.notes}</span> : null}</p>
          {ignored > 0 ? <p role="note" className="text-warn-ink">{plural(ignored, 'resposta deste cenário não existe mais no configurador', 'respostas deste cenário não existem mais no configurador')}.</p> : null}
          {modified ? <p role="note" className="text-muted-foreground">As respostas na tela são diferentes das guardadas neste cenário.</p> : null}
          <p className="text-muted-foreground">{(active.expected ?? []).length > 0 ? `Lista esperada com ${plural(active.expected!.length, 'linha', 'linhas')}.` : 'Sem lista esperada.'}<Dica nome="Lista esperada" texto={CONFIGURATOR_DICAS.listaEsperada} /></p>
          {canEdit ? (
            <div className="flex flex-wrap gap-2">
              {caseActions?.(active)}
              <NameDialog verb="Renomear" done="Cenário renomeado" title="Renomear o cenário" initial={{ name: active.name, notes: active.notes ?? '' }}
                trigger={<button type="button" className={btn}>Renomear</button>} onSubmit={(name, notes) => onRename(active.id!, name, notes)} />
              <ConfirmDialog verb="Atualizar" done="Cenário atualizado" title="Atualizar com as respostas atuais?" description={`As respostas guardadas em "${active.name}" passam a ser as que estão na tela.`}
                trigger={<button type="button" className={btn}>Atualizar com as respostas atuais</button>} onConfirm={() => onUpdateAnswers(active.id!)} />
              {tablet ? <ExpectedDialog scenario={active} onSubmit={(lines) => onSetExpected(active.id!, lines)} /> : null}
              {(active.expected ?? []).length > 0 ? (
                <ConfirmDialog destructive verb="Remover a lista" done="Lista esperada removida" title="Remover a lista esperada?" description="O cenário continua com as respostas, mas sem comparação."
                  trigger={<button type="button" className={btn}>Remover a lista esperada</button>} onConfirm={() => onSetExpected(active.id!, [])} />
              ) : null}
              <ConfirmDialog destructive verb="Excluir cenário" done="Cenário excluído" title={`Excluir o cenário "${active.name}"?`} description="As respostas e a lista esperada deste cenário são apagadas do rascunho."
                trigger={<button type="button" className={btn}>Excluir</button>} onConfirm={() => onDelete(active.id!)} />
            </div>
          ) : null}
        </div>
      ) : null}
    </section>
  )
}

/** Nome (até 80) e observação (até 200) do cenário: usado para salvar as respostas e para renomear. */
function NameDialog({ verb, done, title, initial, trigger, disabled, onSubmit }: {
  verb: string; done: string; title: string; initial: { name: string; notes: string }; trigger: React.ReactNode; disabled?: boolean; onSubmit: (name: string, notes: string) => Promise<unknown>
}) {
  const [name, setName] = useState(initial.name)
  const [notes, setNotes] = useState(initial.notes)
  return (
    <ConfirmDialog verb={verb} done={done} title={title} trigger={trigger} onOpen={() => { setName(initial.name); setNotes(initial.notes) }}
      preconditions={[{ ok: !disabled, text: `O limite é de ${MAX_SCENARIOS} cenários.` }, { ok: name.trim() !== '', text: 'Dê um nome ao cenário.' }]}
      onConfirm={() => onSubmit(name.trim(), notes.trim())}>
      <Field label="Nome do cenário">{(p) => <input {...p} value={name} maxLength={80} onChange={(e) => setName(e.target.value)} className={input} />}</Field>
      <Field label="Observação (opcional)">{(p) => <textarea {...p} value={notes} maxLength={200} rows={2} onChange={(e) => setNotes(e.target.value)} className={input} />}</Field>
    </ConfirmDialog>
  )
}

const BATCH = 100

/** Resolve os códigos em lotes de 100, em sequência (a rota resolve até 100 por chamada). */
async function resolveCodes(codes: string[]): Promise<Map<string, ConfiguratorItemChoice | null>> {
  const found = new Map<string, ConfiguratorItemChoice | null>()
  for (let i = 0; i < codes.length; i += BATCH) {
    const batch = codes.slice(i, i + BATCH)
    const list = await resolveConfiguratorItems({ codes: batch })
    for (const code of batch) found.set(code.toLowerCase(), list.find((item) => item.code === code) ?? list.find((item) => item.code.toLowerCase() === code.toLowerCase()) ?? null)
  }
  return found
}

/** "Colar a lista esperada" (CA 17): código e quantidade, prévia com o erro de cada linha; sem erro, a lista é guardada no cenário (itens por id). */
function ExpectedDialog({ scenario, onSubmit }: { scenario: ScenarioDoc; onSubmit: (lines: ExpectedLineDoc[]) => Promise<unknown> }) {
  const [text, setText] = useState('')
  const [resolved, setResolved] = useState<{ text: string; map: Map<string, ConfiguratorItemChoice | null> } | null>(null)
  const [failed, setFailed] = useState(false)
  const matrix = useMemo(() => parseExpectedText(text), [text])
  const rawCount = parseTabular(text).length
  useEffect(() => {
    if (matrix.length === 0 || matrix.length > 500) return
    let live = true
    // oxlint-disable-next-line react/set-state-in-effect
    setFailed(false)
    resolveCodes(expectedCodes(matrix)).then((map) => { if (live) setResolved({ text, map }) }).catch(() => { if (live) setFailed(true) })
    return () => { live = false }
  }, [text]) // eslint-disable-line react-hooks/exhaustive-deps
  const resolving = matrix.length > 0 && resolved?.text !== text && !failed
  const preview = useMemo(() => previewExpected(matrix, resolved?.text === text ? resolved.map : new Map()), [matrix, resolved, text])
  return (
    <ConfirmDialog verb="Guardar a lista esperada" done="Lista esperada guardada" size="lg" title="Colar a lista esperada"
      description="Copie da planilha duas colunas, o código do item e a quantidade, e cole aqui. Vírgula ou ponto decimal."
      trigger={<button type="button" className={btn}>{(scenario.expected ?? []).length > 0 ? 'Trocar a lista esperada' : 'Colar a lista esperada'}</button>}
      onOpen={() => { setText(''); setResolved(null); setFailed(false) }}
      preconditions={[
        { ok: matrix.length > 0, text: 'Cole ao menos uma linha.' },
        { ok: !preview.tooMany, text: 'A lista esperada aceita até 500 linhas.' },
        { ok: !resolving, text: 'Conferindo os itens pelo código…' },
        { ok: !failed, text: 'Não foi possível conferir os itens. Cole de novo.' },
        { ok: preview.errorCount === 0, text: `Corrija ${plural(preview.errorCount, 'linha com erro', 'linhas com erro')} na planilha e cole de novo.` },
      ]}
      onConfirm={() => onSubmit(toExpectedLines(preview.rows))}>
      <div className="space-y-2 text-sm">
        <label className="block space-y-1 font-medium"><span>Linhas da planilha</span>
          <textarea aria-label="Linhas da planilha" rows={5} value={text} onChange={(e) => setText(e.target.value)} placeholder={'CODIGO-1\t2,5'} className="w-full rounded-md border border-input bg-card px-2.5 py-1.5 font-mono text-xs" />
        </label>
        {rawCount > 0 && matrix.length === 0 ? <p className="text-muted-foreground">Só o cabeçalho foi colado.</p> : null}
        {matrix.length > 0 ? (
          <div>
            <p aria-live="polite" className="mb-1 font-medium tabular-nums">{plural(matrix.length, 'linha', 'linhas')} na prévia · {preview.errorCount === 0 ? 'sem erros' : plural(preview.errorCount, 'linha com erro', 'linhas com erro')}</p>
            <div className="max-h-56 overflow-auto rounded-md border border-border">
              <table className="w-full min-w-max border-collapse text-xs">
                <thead className="bg-muted"><tr><th scope="col" className="px-2 py-1 text-right">#</th><th scope="col" className="px-2 py-1 text-left">Código</th><th scope="col" className="px-2 py-1 text-left">Item</th><th scope="col" className="px-2 py-1 text-right">Quantidade</th></tr></thead>
                <tbody>
                  {preview.rows.slice(0, 50).map((r) => (
                    <tr key={r.line} className={`border-t border-border ${r.errors.length > 0 ? 'bg-crit-soft text-crit-ink' : ''}`}>
                      <th scope="row" className="px-2 py-1 text-right font-normal tabular-nums">{r.line}</th>
                      <td className="px-2 py-1 tabular-nums">{r.code}</td>
                      <td className="px-2 py-1">{r.item?.name ?? ''}{r.errors.length > 0 ? <span className="block">{r.errors.join(' ')}</span> : null}</td>
                      <td className="px-2 py-1 text-right tabular-nums">{r.quantity.replace('.', ',')}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {matrix.length > 50 ? <p className="mt-1 text-xs text-muted-foreground">Mostrando as 50 primeiras linhas; os erros valem para todas.</p> : null}
          </div>
        ) : null}
      </div>
    </ConfirmDialog>
  )
}
