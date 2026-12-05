import { type ReactNode, useState } from 'react'
import { acceptConfiguratorTestCaseResult, demoteConfiguratorTestCase, promoteConfiguratorTestCase, runConfiguratorTestCases } from '@/api/generated/bemaqui'
import type { CaseResultView, CaseRowView, ConfiguratorDetail, RevisionView, ScenarioDoc, TestCaseRunView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { plural } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, btnPrimary } from './fields'
import { CASE_SITUATION_LABEL, PENDING_LABEL, formatCaseQuantity, formatDifference, needsChoice, rowDiffers } from './caseHelpers'

const sourceLabel = { pasted: 'A lista que colei', calculated: 'O resultado calculado agora' } as const

/** Linha da diferença de um caso (Esperado, Calculado, Diferença e a situação em texto): nunca só cor. */
function CaseRow({ row }: { row: CaseRowView }) {
  const expected = row.expectedPending && row.expectedPending !== 'None' ? PENDING_LABEL[row.expectedPending] : formatCaseQuantity(row.expectedQuantity)
  const calculated = row.calculatedPending && row.calculatedPending !== 'None' ? PENDING_LABEL[row.calculatedPending] : formatCaseQuantity(row.calculatedQuantity)
  return (
    <tr className={`border-t border-border ${rowDiffers(row) ? 'bg-crit-soft text-crit-ink' : ''}`}>
      <th scope="row" className="px-2 py-1 text-left font-normal">{row.item.code} · {row.item.name}</th>
      <td className="px-2 py-1 text-right tabular-nums">{expected}</td>
      <td className="px-2 py-1 text-right tabular-nums">{calculated}</td>
      <td className="px-2 py-1 text-right tabular-nums">{formatDifference(row.difference)}</td>
      <td className="px-2 py-1">{CASE_SITUATION_LABEL[row.situation] ?? row.situation}</td>
    </tr>
  )
}

/** Resultado de um caso ou da prévia da promoção: produto, linhas com quantidade a 4 casas e pendências, ao lado do esperado. */
export function CaseDetail({ result, caption }: { result: CaseResultView; caption: string }) {
  const product = result.calculatedProduct
  const expectedProduct = result.expectedProduct
  const productDiffers = !!expectedProduct && (expectedProduct.item?.id !== product?.item?.id || expectedProduct.pending !== product?.pending)
  return (
    <div className="space-y-2 text-sm">
      <p>
        <b>Produto:</b> {product?.item ? `${product.item.code} · ${product.item.name}` : PENDING_LABEL[product?.pending ?? ''] ?? '—'}
        {productDiffers ? <span className="ml-2 text-crit-ink">(esperado: {expectedProduct?.item ? `${expectedProduct.item.code} · ${expectedProduct.item.name}` : PENDING_LABEL[expectedProduct?.pending ?? ''] ?? '—'})</span> : null}
      </p>
      {result.rows.length === 0 ? <p className="text-muted-foreground">Nenhuma linha de material neste resultado.</p> : (
        <div className="max-h-64 overflow-auto rounded-md border border-border">
          <table className="w-full min-w-max border-collapse text-xs">
            <caption className="sr-only">{caption}</caption>
            <thead className="bg-muted"><tr>
              <th scope="col" className="px-2 py-1 text-left">Item</th><th scope="col" className="px-2 py-1 text-right">Esperado</th><th scope="col" className="px-2 py-1 text-right">Calculado</th>
              <th scope="col" className="px-2 py-1 text-right">Diferença</th><th scope="col" className="px-2 py-1 text-left">Situação</th>
            </tr></thead>
            <tbody>{result.rows.map((row) => <CaseRow key={row.item.id} row={row} />)}</tbody>
          </table>
        </div>
      )}
      {result.expectedUnidentified !== result.calculatedUnidentified ? (
        <p className="text-crit-ink">Pendências sem item: esperadas {result.expectedUnidentified}, calculadas {result.calculatedUnidentified}.</p>
      ) : null}
    </div>
  )
}

function errorText(error: unknown) {
  return error instanceof ApiError ? error.message : 'Não foi possível calcular o cenário. Confira a conexão e tente de novo.'
}

/** Carrega o resultado de um cenário no servidor (a conta é do servidor; a tela só mostra). */
function useCaseResult(detail: ConfiguratorDetail, revision: RevisionView, scenarioId: string) {
  const [state, setState] = useState<{ phase: 'idle' | 'loading' | 'ready' | 'error'; result: CaseResultView | null; message: string }>({ phase: 'idle', result: null, message: '' })
  const load = () => {
    setState({ phase: 'loading', result: null, message: '' })
    runConfiguratorTestCases(detail.id, revision.id, { scenarioId })
      .then((run) => {
        const first = run.results[0]
        setState(first ? { phase: 'ready', result: first, message: '' } : { phase: 'error', result: null, message: 'Cenário não encontrado nesta revisão.' })
      })
      .catch((error: unknown) => setState({ phase: 'error', result: null, message: errorText(error) }))
  }
  return { ...state, load }
}

/**
 * "Promover a caso de teste" (CFG-02c CA 1 e 2): mostra o resultado calculado (produto, linhas e pendências) ao lado da lista colada, com a diferença; pede
 * "Conferi esta lista" e, havendo diferença, qual vale como esperado. O servidor calcula de novo e confere a assinatura do que a pessoa viu.
 */
export function PromoteDialog({ detail, revision, scenario, onAdopt }: { detail: ConfiguratorDetail; revision: RevisionView; scenario: ScenarioDoc; onAdopt: (view: RevisionView) => void }) {
  const { phase, result, message, load } = useCaseResult(detail, revision, scenario.id ?? '')
  const [checked, setChecked] = useState(false)
  const [source, setSource] = useState<'pasted' | 'calculated' | ''>('')
  const choice = !!result && needsChoice(result)
  return (
    <ConfirmDialog verb="Promover" done="Caso de teste promovido" size="lg" title={`Promover "${scenario.name}" a caso de teste`}
      description="O caso passa a ter o resultado esperado conferido por você e trava a liberação da revisão quando falhar."
      trigger={<button type="button" className={btn}>Promover a caso de teste</button>}
      onOpen={() => { setChecked(false); setSource(''); load() }}
      preconditions={[
        { ok: phase === 'ready', text: phase === 'error' ? message : 'Calculando o cenário…' },
        { ok: !choice || source !== '', text: 'Escolha qual resultado vale como esperado.' },
        { ok: checked, text: 'Confirme que conferiu esta lista.' },
      ]}
      onConfirm={async () => {
        const saved = await promoteConfiguratorTestCase(detail.id, revision.id, scenario.id!, { version: revision.version, source: choice ? source : result?.hasPasted ? 'pasted' : 'calculated', signature: result?.signature ?? '' })
        onAdopt(saved)
      }}>
      <div className="space-y-3">
        {phase === 'loading' ? <div className="space-y-2"><Skeleton className="h-6" /><Skeleton className="h-32" /></div> : null}
        {phase === 'error' ? <ErrorState title="Não foi possível calcular o cenário." message={message} onRetry={load} /> : null}
        {result ? (
          <>
            {result.message ? <p role="alert" className="rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">{result.message}</p> : null}
            <CaseDetail result={result} caption={`Resultado calculado do cenário ${scenario.name}`} />
            {choice ? (
              <fieldset className="space-y-1 text-sm">
                <legend className="font-medium">A lista que você colou é diferente do calculado. Qual vale como esperado?</legend>
                {(['pasted', 'calculated'] as const).map((value) => (
                  <label key={value} className="flex items-center gap-2"><input type="radio" name="caso-fonte" value={value} checked={source === value} onChange={() => setSource(value)} />{sourceLabel[value]}</label>
                ))}
              </fieldset>
            ) : null}
            <label className="flex items-center gap-2 text-sm font-medium"><input type="checkbox" checked={checked} onChange={(e) => setChecked(e.target.checked)} />Conferi esta lista</label>
          </>
        ) : null}
      </div>
    </ConfirmDialog>
  )
}

/** "Gravar o resultado atual como esperado" (CA 3): mostra antes a diferença entre o esperado gravado e o calculado agora e só troca depois da confirmação. */
export function AcceptDialog({ detail, revision, scenario, onAdopt }: { detail: ConfiguratorDetail; revision: RevisionView; scenario: ScenarioDoc; onAdopt: (view: RevisionView) => void }) {
  const { phase, result, message, load } = useCaseResult(detail, revision, scenario.id ?? '')
  return (
    <ConfirmDialog verb="Gravar" done="Resultado gravado como esperado" size="lg" title={`Gravar o resultado atual de "${scenario.name}" como esperado?`}
      description="O esperado conferido hoje é trocado pelo que o motor calcula agora. A troca fica na auditoria."
      trigger={<button type="button" className={btn}>Gravar o resultado atual como esperado</button>}
      onOpen={load}
      preconditions={[{ ok: phase === 'ready' && !result?.message, text: phase === 'error' ? message : result?.message ?? 'Calculando o cenário…' }]}
      onConfirm={async () => onAdopt(await acceptConfiguratorTestCaseResult(detail.id, revision.id, scenario.id!, { version: revision.version, signature: result?.signature ?? '' }))}>
      {phase === 'loading' ? <Skeleton className="h-32" /> : null}
      {phase === 'error' ? <ErrorState title="Não foi possível calcular o cenário." message={message} onRetry={load} /> : null}
      {result ? <CaseDetail result={result} caption={`Esperado gravado e calculado agora do caso ${scenario.name}`} /> : null}
    </ConfirmDialog>
  )
}

export function DemoteDialog({ detail, revision, scenario, onAdopt, trigger }: { detail: ConfiguratorDetail; revision: RevisionView; scenario: ScenarioDoc; onAdopt: (view: RevisionView) => void; trigger: ReactNode }) {
  return (
    <ConfirmDialog verb="Voltar a cenário" done="Voltou a cenário" title={`Voltar "${scenario.name}" a cenário?`}
      description="O caso deixa de travar a liberação. As respostas e a lista colada ficam; só o esperado conferido sai."
      trigger={trigger}
      onConfirm={async () => onAdopt(await demoteConfiguratorTestCase(detail.id, revision.id, scenario.id!, { version: revision.version }))}>
      <p className="text-sm text-muted-foreground">Para travar de novo, promova o cenário outra vez.</p>
    </ConfirmDialog>
  )
}

/** Resultado de "Rodar casos de teste": Passou ou Falhou por caso, com a diferença linha a linha dos que falharam. */
export function CaseRunPanel({ run, running, error, onRun, onSimulate }: { run: TestCaseRunView | null; running: boolean; error: string | null; onRun: () => void; onSimulate: () => void }) {
  const failed = run?.results.filter((r) => r.isTestCase && !r.passed) ?? []
  return (
    <section aria-labelledby="sim-casos" className="space-y-2 rounded-md border border-border p-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 id="sim-casos" className="text-sm font-semibold">Casos de teste{run ? ` (${run.total})` : ''}<Dica nome="Caso de teste" texto={CONFIGURATOR_DICAS.casoDeTeste} /></h3>
        <button type="button" className={btnPrimary} disabled={running} onClick={onRun}>{running ? 'Rodando…' : 'Rodar casos de teste'}</button>
      </div>
      {error ? <ErrorState title="Não foi possível rodar os casos." message={error} onRetry={onRun} /> : null}
      {run && run.total === 0 ? (
        <p className="text-sm text-muted-foreground">Nenhum caso de teste. Promova os cenários das obras de referência para liberar com segurança. <button type="button" className="underline" onClick={onSimulate}>Ver cenários</button></p>
      ) : null}
      {run && run.total > 0 ? (
        <>
          <p role="status" aria-live="polite" className="text-sm tabular-nums">{run.passed} de {run.total} {run.total === 1 ? 'caso passou' : 'casos passaram'}{run.failed === 0 ? ' · pode liberar a revisão' : ` · ${plural(run.failed, 'caso falhou', 'casos falharam')}`}</p>
          <ul className="space-y-2">
            {run.results.filter((r) => r.isTestCase).map((r) => (
              <li key={r.scenarioId} className="space-y-1">
                <div className="flex flex-wrap items-center justify-between gap-2"><span className="text-sm font-medium">{r.name}</span><StatusChip tone={r.passed ? 'ok' : 'crit'}>{r.passed ? 'Passou' : 'Falhou'}</StatusChip></div>
                {!r.passed ? (r.message ? <p role="alert" className="text-sm text-crit-ink">{r.message}</p> : <CaseDetail result={r} caption={`Diferença do caso ${r.name}`} />) : null}
              </li>
            ))}
          </ul>
          {failed.length === 0 ? <p className="text-sm text-muted-foreground">Próximo passo: <b>Liberar revisão</b>.</p> : null}
        </>
      ) : null}
    </section>
  )
}
