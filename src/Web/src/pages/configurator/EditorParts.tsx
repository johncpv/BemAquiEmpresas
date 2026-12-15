import * as Dialog from '@radix-ui/react-dialog'
import { useBlocker } from '@tanstack/react-router'
import { Check, Lock } from 'lucide-react'
import { useState } from 'react'
import { getConfiguratorRevision, updateConfigurator, useGetConfiguratorHistory, useGetConfiguratorReleasePreview } from '@/api/generated/bemaqui'
import type { ConfiguratorDetail, RevisionView } from '@/api/generated/model'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'
import { HistoryEntries } from '@/pages/engineering/boms/BomRevisions'
import { type Draft, type WhatChanged, changeText, draftFrom, healthOf, plural, whatChanged } from './configurator'
import { CONFIGURATOR_DICAS } from './dicas'
import { countsText } from './revisions'
import { Field, btn, btnPrimary, input } from './fields'

/** Sair com alteração não salva (CA 27; trocar de aba do mesmo editor muda só a URL e não conta como sair): "Salvar rascunho", "Sair sem salvar" e "Continuar editando"; também avisa ao fechar a aba do navegador. */
export function UnsavedGuard({ when, onSave }: { when: boolean; onSave: () => Promise<boolean> }) {
  const blocker = useBlocker({ shouldBlockFn: ({ current, next }) => when && current.pathname !== next.pathname, withResolver: true, enableBeforeUnload: when })
  if (blocker.status !== 'blocked') return null
  return (
    <Dialog.Root open onOpenChange={(open) => !open && blocker.reset()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-1/3 z-50 w-[min(460px,calc(100vw-32px))] -translate-x-1/2 rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">Há alterações não salvas</Dialog.Title>
          <Dialog.Description className="mt-1 text-sm text-muted-foreground">O que você mudou neste configurador ainda não foi gravado.</Dialog.Description>
          <div className="mt-5 flex flex-wrap justify-end gap-2">
            <button type="button" onClick={() => blocker.reset()} className={btn}>Continuar editando</button>
            <button type="button" onClick={() => blocker.proceed()} className={btn}>Sair sem salvar</button>
            <button type="button" onClick={async () => ((await onSave()) ? blocker.proceed() : blocker.reset())} className={btnPrimary}>Salvar rascunho</button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

export type StepTab = 'perguntas' | 'dados-tecnicos' | 'calculos' | 'regras-de-material' | 'verificacoes' | 'roteiro'

/**
 * Roteiro de montagem (CA 33): 1 Perguntas → 2 Dados técnicos → 3 Cálculos → 4 Regras de material → 5 Verificações → 6 Simular → 7 Liberar. Cada passo diz a situação
 * ("12 perguntas", "2 valores não cadastrados", "3 a validar") e leva à aba e ao campo certos; o passo Simular abre o painel ("nenhum cenário" ou "12 de 15 cenários iguais ao esperado").
 */
const STEP_TAB: Record<number, string> = { 1: 'perguntas', 2: 'dados-tecnicos', 3: 'calculos', 4: 'regras-de-material', 5: 'verificacoes' }

export function Roadmap({ draft, active, onGo, canRelease, onRelease, released, onSimulate, simulateHint, simulateOk }: {
  draft: Draft
  active: string
  onGo: (tab: StepTab, focusId?: string) => void
  canRelease: boolean
  onRelease: () => void
  released: boolean
  onSimulate: () => void
  /** "nenhum cenário" ou "12 de 15 cenários iguais ao esperado" (CFG-02b CA 33). */
  simulateHint: string
  simulateOk: boolean
}) {
  const h = healthOf(draft)
  const empty = h.emptyConstants + h.emptyCells
  const firstEmptyConstant = draft.constants.findIndex((c) => c.value === null)
  const firstToValidate = draft.constants.findIndex((c) => c.validationStatus !== 'Validated')
  const rulesBroken = [draft.productRule, ...draft.lines.flatMap((l) => [l.item, l.quantity, l.when])].some((p) => (p?.issues?.length ?? 0) > 0) || draft.lines.some((l) => (l.problems?.length ?? 0) > 0)
  const dataText = [empty > 0 ? plural(empty, 'valor não cadastrado', 'valores não cadastrados') : '', h.toValidate > 0 ? `${h.toValidate} a validar` : ''].filter(Boolean).join(' · ')
  const steps: { n: number; label: string; hint: string; tone: 'todo' | 'ok' | 'warn' | 'soon'; onClick?: () => void; aria?: string }[] = [
    { n: 1, label: 'Perguntas', hint: plural(h.questions, 'pergunta', 'perguntas'), tone: h.questions > 0 ? 'ok' : 'todo', onClick: () => onGo('perguntas') },
    {
      n: 2, label: 'Dados técnicos', hint: dataText || `${plural(h.constants, 'constante', 'constantes')} · ${plural(h.tables, 'tabela', 'tabelas')}`, tone: dataText ? 'warn' : 'ok',
      onClick: () => onGo('dados-tecnicos', firstEmptyConstant >= 0 ? `constante-${firstEmptyConstant}` : firstToValidate >= 0 ? `constante-${firstToValidate}` : undefined),
    },
    { n: 3, label: 'Cálculos', hint: draft.variables.length === 0 ? 'opcional' : plural(draft.variables.length, 'cálculo', 'cálculos'), tone: draft.variables.some((v) => (v.issues?.length ?? 0) > 0) ? 'warn' : draft.variables.length > 0 ? 'ok' : 'todo', onClick: () => onGo('calculos') },
    { n: 4, label: 'Regras de material', hint: !draft.productRule ? 'defina o Produto' : plural(draft.lines.length, 'regra', 'regras'), tone: !draft.productRule || draft.lines.length === 0 ? 'todo' : rulesBroken ? 'warn' : 'ok', onClick: () => onGo('regras-de-material') },
    { n: 5, label: 'Verificações', hint: draft.checks.length === 0 ? 'opcional' : plural(draft.checks.length, 'verificação', 'verificações'), tone: draft.checks.some((c) => (c.issues?.length ?? 0) > 0) ? 'warn' : draft.checks.length > 0 ? 'ok' : 'todo', onClick: () => onGo('verificacoes') },
    { n: 6, label: 'Simular', hint: simulateHint, tone: simulateOk ? 'ok' : 'todo', onClick: onSimulate },
    { n: 7, label: 'Liberar', hint: released ? 'revisão liberada' : canRelease ? 'liberar a revisão' : h.questions === 0 ? 'precisa de uma pergunta' : 'sem permissão para liberar', tone: released ? 'ok' : 'todo', onClick: canRelease ? onRelease : undefined },
  ]
  return (
    <nav aria-label="Roteiro de montagem" className="sticky top-0 z-10 -mx-1 overflow-x-auto bg-background/95 px-1 py-2 backdrop-blur">
      <ol className="flex min-w-max gap-2">
        {steps.map((s) => {
          const body = (
            <>
              <span aria-hidden="true" className={cn('grid size-6 shrink-0 place-items-center rounded-full text-xs font-bold tabular-nums', s.tone === 'ok' ? 'bg-ok-soft text-ok-ink' : s.tone === 'warn' ? 'bg-warn-soft text-warn-ink' : 'bg-muted text-muted-foreground')}>
                {s.tone === 'ok' ? <Check className="size-3.5" /> : s.tone === 'soon' ? <Lock className="size-3" /> : s.n}
              </span>
              <span className="text-left"><span className="block text-sm font-semibold">{s.n} {s.label}</span><span className="block text-xs text-muted-foreground">{s.hint}</span></span>
            </>
          )
          const classes = cn('flex items-center gap-2 rounded-md border px-3 py-1.5', STEP_TAB[s.n] === active ? 'border-primary bg-primary-soft' : 'border-border bg-card', s.tone === 'soon' && 'opacity-70')
          return (
            <li key={s.n}>
              {s.onClick ? <button type="button" onClick={s.onClick} className={classes}>{body}</button> : <div className={classes} aria-disabled={s.tone === 'soon' ? true : undefined}>{body}</div>}
            </li>
          )
        })}
      </ol>
    </nav>
  )
}

/** "Liberar revisão" (CA 28): resumo, erros que impedem e o aviso de responsabilidade completo; o 2FA recente é pedido no ato (diálogo padrão). */
export function ReleaseDialog({ detail, revision, dirty, open, onOpenChange, onRelease, onGoFinding, scenarioNote, onSeeChanges }: {
  detail: ConfiguratorDetail
  revision: RevisionView
  dirty: boolean
  open: boolean
  onOpenChange: (open: boolean) => void
  onRelease: () => Promise<unknown>
  /** Leva ao lugar onde se corrige o problema (aba e regra). */
  onGoFinding?: (tab: string, id: string | null) => void
  /** "3 de 15 cenários com diferença": só informa, não trava a liberação (CFG-02b CA 20). */
  scenarioNote?: string | null
  /** "Ver tudo" do resumo "O que muda em relação à revisão anterior": abre a comparação com a revisão liberada hoje (CFG-02d CA 13). */
  onSeeChanges?: (releasedRevisionId: string) => void
}) {
  const preview = useGetConfiguratorReleasePreview(detail.id, revision.id, { query: { enabled: open && !dirty, gcTime: 0 } })
  const data = preview.data
  const found = new Set((data?.findings ?? []).map((f) => f.message))
  const otherProblems = (data?.problems ?? []).filter((p) => !found.has(p))
  const hasPrevious = !!detail.releasedRevisionId
  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} size="lg" verb="Liberar revisão" done={`Revisão ${revision.revision} liberada`}
      title={`Liberar a revisão ${revision.revision}?`}
      description={hasPrevious ? 'A revisão liberada hoje fica substituída. Pede o código da verificação em duas etapas, se não foi confirmado nos últimos 15 minutos.' : 'Pede o código da verificação em duas etapas, se não foi confirmado nos últimos 15 minutos.'}
      preconditions={[
        { ok: !dirty, text: 'Salve o rascunho antes de liberar.' },
        { ok: !preview.isPending || dirty, text: 'Conferindo o rascunho…' },
        ...(data ? [{ ok: data.canRelease, text: data.problems.join(' ') || 'O rascunho tem problemas que impedem a liberação.' }] : []),
      ]}
      onReload={async () => { await preview.refetch() }}
      onConfirm={onRelease}>
      {preview.isError ? <ErrorState title="Não foi possível conferir o rascunho." message="Tente de novo." onRetry={() => preview.refetch()} />
        : data ? (
          <div className="space-y-3 text-sm">
            <ul aria-label="Resumo da revisão" className="grid gap-1 tabular-nums sm:grid-cols-2">
              <li>{plural(data.questions, 'pergunta', 'perguntas')}</li>
              <li>{data.constantsToValidate} {data.constantsToValidate === 1 ? 'constante a validar' : 'constantes a validar'}</li>
              <li>{data.constantsEmpty} {data.constantsEmpty === 1 ? 'valor não cadastrado' : 'valores não cadastrados'}</li>
              <li>{data.inactiveItems} {data.inactiveItems === 1 ? 'item inativo' : 'itens inativos'}</li>
            </ul>
            {data.changes && detail.releasedRevisionId ? (
              <p role="note" className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-muted px-2 py-1">
                <span><b className="font-semibold">O que muda em relação à revisão {data.changes.previousRevision}:</b> {countsText(data.changes.added, data.changes.removed, data.changes.changed)}.</span>
                {onSeeChanges ? <button type="button" className={btn} onClick={() => onSeeChanges(detail.releasedRevisionId!)}>Ver tudo</button> : null}
              </p>
            ) : null}
            {scenarioNote ? <p role="note" className="rounded-md border border-border bg-muted px-2 py-1">{scenarioNote}</p> : null}
            {otherProblems.length > 0 ? <ul aria-label="Problemas que impedem a liberação" className="list-disc space-y-0.5 pl-5 text-crit-ink">{otherProblems.map((p) => <li key={p}>{p}</li>)}</ul> : null}
            {(data.findings ?? []).length > 0 ? (
              <ul aria-label="O que corrigir antes de liberar" className="space-y-1">
                {(data.findings ?? []).map((f, i) => (
                  <li key={i} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-crit bg-crit-soft px-2 py-1 text-crit-ink">
                    <span>{f.message}</span>
                    {onGoFinding ? <button type="button" className={btn} onClick={() => { onOpenChange(false); onGoFinding(f.tab, f.id ?? null) }}>Corrigir</button> : null}
                  </li>
                ))}
              </ul>
            ) : null}
            {(data.warnings ?? []).length > 0 ? <ul aria-label="Avisos" className="list-disc space-y-0.5 pl-5 text-warn-ink">{(data.warnings ?? []).map((w) => <li key={w}>{w}</li>)}</ul> : null}
            <figure className="rounded-md border border-border bg-muted p-3">
              <figcaption className="mb-1 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Aviso de responsabilidade<Dica nome="Liberar" texto={CONFIGURATOR_DICAS.liberar} /></figcaption>
              <blockquote className="whitespace-pre-line">{data.responsibilityNotice}</blockquote>
            </figure>
          </div>
        ) : dirty ? null : <Skeleton className="h-24" />}
    </ConfirmDialog>
  )
}

/** Cabeçalho do configurador (CA 6): nome, descrição e aviso de responsabilidade; o código não muda. */
export function EditDetailsDialog({ detail, open, onOpenChange, onSaved }: { detail: ConfiguratorDetail; open: boolean; onOpenChange: (open: boolean) => void; onSaved: () => Promise<unknown> }) {
  const [name, setName] = useState(detail.name)
  const [description, setDescription] = useState(detail.description ?? '')
  const [notice, setNotice] = useState(detail.responsibilityNotice)
  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} verb="Salvar dados" done="Dados salvos" title="Dados do configurador" description={`O código ${detail.code} não muda depois de criado.`}
      onOpen={() => { setName(detail.name); setDescription(detail.description ?? ''); setNotice(detail.responsibilityNotice) }}
      preconditions={[{ ok: name.trim() !== '', text: 'Informe o nome.' }, { ok: notice.trim() !== '', text: 'Informe o aviso de responsabilidade.' }]}
      onReload={onSaved}
      onConfirm={async () => { await updateConfigurator(detail.id, { name: name.trim(), description: description.trim() || null, responsibilityNotice: notice.trim(), version: detail.version }); await onSaved() }}>
      <div className="space-y-3">
        <Field label="Nome">{(p) => <input {...p} value={name} maxLength={100} onChange={(e) => setName(e.target.value)} className={input} />}</Field>
        <Field label="Descrição (opcional)">{(p) => <textarea {...p} value={description} maxLength={500} rows={2} onChange={(e) => setDescription(e.target.value)} className={input} />}</Field>
        <Field label="Aviso de responsabilidade">{(p) => <textarea {...p} value={notice} maxLength={500} rows={4} onChange={(e) => setNotice(e.target.value)} className={input} />}</Field>
      </div>
    </ConfirmDialog>
  )
}

/** "Histórico de alterações" (CA 37): as entradas de auditoria da revisão (por resumo) e do cabeçalho. */
export function HistoryDialog({ detailId, open, onOpenChange }: { detailId: string; open: boolean; onOpenChange: (open: boolean) => void }) {
  const [page, setPage] = useState(1)
  const query = useGetConfiguratorHistory(detailId, { page, pageSize: 20 }, { query: { enabled: open, gcTime: 0 } })
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-[10vh] z-50 max-h-[80vh] w-[min(640px,calc(100vw-24px))] -translate-x-1/2 overflow-y-auto rounded-md border border-border bg-popover p-5 text-popover-foreground shadow-lg">
          <Dialog.Title className="text-base font-semibold">Histórico de alterações</Dialog.Title>
          <Dialog.Description className="mb-3 text-sm text-muted-foreground">Cada salvamento aparece como um resumo do que mudou, com quem e quando.</Dialog.Description>
          <HistoryEntries query={query} page={page} setPage={setPage} empty="Criar, salvar, validar, liberar, revisar e descartar aparecem aqui." />
          <div className="mt-4 flex justify-end"><Dialog.Close className={btn}>Fechar</Dialog.Close></div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

/** Conflito de gravação (CA 27): o conteúdo local é mantido; "Ver o que mudou" mostra o resumo do que a outra pessoa gravou. */
export function ConflictBanner({ detailId, revisionId, opened, onReload }: { detailId: string; revisionId: string; opened: Draft; onReload: () => void }) {
  const [state, setState] = useState<{ loading: boolean; error: boolean; changed: WhatChanged | null }>({ loading: false, error: false, changed: null })
  const see = async () => {
    setState({ loading: true, error: false, changed: null })
    try {
      const current = await getConfiguratorRevision(detailId, revisionId)
      setState({ loading: false, error: false, changed: whatChanged(opened, draftFrom(current)) })
    } catch {
      setState({ loading: false, error: true, changed: null })
    }
  }
  return (
    <div role="alert" className="space-y-2 rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
      <p><b className="font-semibold">Outra pessoa gravou este rascunho antes de você.</b> O que você digitou foi mantido nesta tela e ainda não foi gravado.</p>
      <div className="flex flex-wrap gap-2">
        <button type="button" className={btn} onClick={see} disabled={state.loading}>{state.loading ? 'Conferindo…' : 'Ver o que mudou'}</button>
        <button type="button" className={btn} onClick={onReload}>Recarregar e descartar o meu</button>
      </div>
      {state.error ? <p>Não foi possível ver o que mudou. A revisão pode ter sido liberada ou descartada; recarregue.</p> : null}
      {state.changed ? (
        <ul aria-label="O que mudou" className="list-disc pl-5">
          <li>{changeText('Perguntas', state.changed.questions)}</li>
          <li>{changeText('Constantes técnicas', state.changed.constants)}</li>
          <li>{changeText('Tabelas técnicas', state.changed.tables)}</li>
        </ul>
      ) : null}
    </div>
  )
}
