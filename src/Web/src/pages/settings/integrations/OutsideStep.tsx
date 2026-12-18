import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  getExportFiscalSettingsPdfUrl,
  getGetIntegrationOverviewQueryKey,
  useMarkFiscalOutsideStep,
  useMarkInterOutsideStep,
  useUndoFiscalOutsideStep,
  useUndoInterOutsideStep,
} from '@/api/generated/bemaqui'
import type { HelpDocument, IntegrationStepState } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { formatDate } from '@/lib/format'
import { cn } from '@/lib/utils'
import { type ChecklistKey, DONE_PREFIX, INTER_SECTIONS, businessToday, chaseText, firstLink, pendingFieldsText, plain, sectionBody, sectionItems, waitText } from './overview'

const small = 'inline-flex min-h-11 items-center justify-center rounded-md border border-border bg-card px-3 py-1.5 text-sm font-semibold'
const primary = 'inline-flex min-h-11 items-center justify-center rounded-md bg-primary px-3 py-1.5 text-sm font-semibold text-primary-foreground'

/** O que marcar e o que não marcar no Inter e o link do Internet Banking (CA 4), da ajuda do Inter. */
function InterRequestGuide({ help }: { help?: HelpDocument }) {
  const mark = sectionItems(help, INTER_SECTIONS.mark)
  const dontMark = sectionItems(help, INTER_SECTIONS.dontMark)
  const bank = sectionBody(help, INTER_SECTIONS.bank)
  const link = firstLink(bank)
  if (mark.length === 0 && dontMark.length === 0 && !link) return null
  return (
    <details className="rounded-md border border-border p-2">
      <summary className="min-h-11 cursor-pointer py-2 text-sm font-semibold text-primary">Como pedir no Inter</summary>
      <div className="space-y-2 text-sm">
        {link ? (
          <p>
            <a href={link.href} target="_blank" rel="noopener noreferrer" className="font-semibold text-primary underline">
              Abrir o {link.label}
            </a>{' '}
            (pelo computador, com acesso de administrador).
          </p>
        ) : null}
        {mark.length > 0 ? (
          <div>
            <p className="font-semibold">Marque</p>
            <ul className="list-disc space-y-0.5 pl-5">
              {mark.map((m) => (
                <li key={m}>{plain(m)}</li>
              ))}
            </ul>
          </div>
        ) : null}
        {dontMark.length > 0 ? (
          <div>
            <p className="font-semibold text-crit">Não marque</p>
            <ul className="list-disc space-y-0.5 pl-5">
              {dontMark.map((m) => (
                <li key={m}>{plain(m)}</li>
              ))}
            </ul>
          </div>
        ) : null}
      </div>
    </details>
  )
}

/** Texto pronto para cobrar o gerente (CA 3): só copiar; o sistema não envia nada. */
function ChaseText({ help, requestedOn }: { help?: HelpDocument; requestedOn?: string | null }) {
  const [copied, setCopied] = useState(false)
  const template = sectionBody(help, INTER_SECTIONS.chase)
  if (!template.trim()) return null
  const text = chaseText(template, requestedOn)
  return (
    <div className="space-y-2 rounded-md border border-border bg-muted p-2 text-sm">
      <p className="font-semibold">Texto pronto para o gerente do Inter</p>
      <p className="whitespace-pre-line">{text}</p>
      <button
        type="button"
        className={small}
        onClick={async () => {
          await navigator.clipboard?.writeText(text)
          setCopied(true)
        }}
      >
        {copied ? 'Copiado' : 'Copiar texto'}
      </button>
    </div>
  )
}

/**
 * O passo da contadora no checklist do fiscal (ITG-04 CA 2): quantos campos faltam conferir e "Baixar para a contadora" (o mesmo PDF de Configurações →
 * Fiscal; só quem edita as Configurações baixa, como lá).
 */
function AccountantGuide({ pending, canAct }: { pending?: number | null; canAct: boolean }) {
  const [failed, setFailed] = useState(false)
  return (
    <div className="space-y-1">
      {pending ? <p className="text-xs font-semibold tabular-nums text-warn">{pendingFieldsText(pending)} com a contadora.</p> : null}
      {canAct ? (
        <button
          type="button"
          className={small}
          onClick={() => {
            setFailed(false)
            apiDownload(getExportFiscalSettingsPdfUrl(), 'configuracao-fiscal-para-a-contadora.pdf').catch(() => setFailed(true))
          }}
        >
          Baixar para a contadora
        </button>
      ) : null}
      {failed ? <p role="alert" className="text-xs text-crit">O PDF não foi gerado. Verifique a conexão e tente de novo.</p> : null}
    </div>
  )
}

/**
 * Passo de fora anotável do checklist do Inter (ITG-03 CA 2 a 4) e do fiscal (ITG-04, sem prazo de espera): "Marcar como feito" com a data (não futura), "Desfazer", a espera do banco em dias úteis
 * e, com 15 dias úteis, o texto para cobrar o gerente. Só quem edita as Configurações anota; quem só vê enxerga a anotação.
 */
export function OutsideStepActions({ integration = 'inter', step, steps, accountId, canAct, help }: {
  integration?: ChecklistKey
  step: IntegrationStepState
  steps: readonly IntegrationStepState[]
  accountId?: string | null
  canAct: boolean
  help?: HelpDocument
}) {
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [doneOn, setDoneOn] = useState(businessToday())
  const [message, setMessage] = useState<string | null>(null)
  const refresh = () => client.invalidateQueries({ queryKey: getGetIntegrationOverviewQueryKey() })
  const onMarked = () => { setEditing(false); setMessage('Anotado'); void refresh() }
  const onUndone = () => { setMessage('Desfeito'); void refresh() }
  const markInter = useMarkInterOutsideStep({ mutation: { onSuccess: onMarked } })
  const undoInter = useUndoInterOutsideStep({ mutation: { onSuccess: onUndone } })
  const markFiscal = useMarkFiscalOutsideStep({ mutation: { onSuccess: onMarked } })
  const undoFiscal = useUndoFiscalOutsideStep({ mutation: { onSuccess: onUndone } })
  const fiscal = integration === 'fiscal'
  const markPending = fiscal ? markFiscal.isPending : markInter.isPending
  const undoPending = fiscal ? undoFiscal.isPending : undoInter.isPending
  const error = fiscal ? (markFiscal.error ?? undoFiscal.error) : (markInter.error ?? undoInter.error)
  const doMark = () =>
    fiscal ? markFiscal.mutate({ stepKey: step.code, data: { doneOn } }) : markInter.mutate({ stepKey: step.code, data: { bankAccountId: accountId ?? null, doneOn } })
  const doUndo = () =>
    fiscal ? undoFiscal.mutate({ stepKey: step.code }) : undoInter.mutate({ stepKey: step.code, params: accountId ? { bankAccountId: accountId } : undefined })
  const today = businessToday()
  const requestedOn = steps.find((s) => s.code === 'bank_request')?.doneOn

  return (
    <div className="mt-1 space-y-2">
      {step.done && step.doneOn ? (
        <p className="text-xs text-muted-foreground tabular-nums">
          {DONE_PREFIX[step.code] ?? 'Feito em'} {formatDate(step.doneOn)}
        </p>
      ) : null}
      {step.wait ? (
        <p role={step.wait.overdue ? 'alert' : undefined} className={cn('text-xs tabular-nums', step.wait.overdue ? 'font-semibold text-warn' : 'text-muted-foreground')}>
          {waitText(step.wait)}
        </p>
      ) : null}
      {step.wait?.chase ? <ChaseText help={help} requestedOn={requestedOn} /> : null}
      {!fiscal && step.code === 'bank_request' && !step.done ? <InterRequestGuide help={help} /> : null}
      {fiscal && step.code === 'accountant' ? <AccountantGuide pending={step.pending} canAct={canAct} /> : null}
      {canAct && !editing ? (
        <div className="flex flex-wrap gap-2">
          {!step.done ? (
            <button type="button" className={small} onClick={() => { setMessage(null); setEditing(true) }}>
              Marcar como feito
            </button>
          ) : null}
          {step.done && step.doneOn ? (
            <button
              type="button"
              className={small}
              disabled={undoPending}
              onClick={() => { setMessage(null); doUndo() }}
            >
              Desfazer
            </button>
          ) : null}
        </div>
      ) : null}
      {canAct && editing ? (
        <form
          className="flex flex-wrap items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault()
            doMark()
          }}
        >
          <label className="flex flex-col gap-1 text-xs">
            {DONE_PREFIX[step.code] ?? 'Feito em'}
            <input
              type="date"
              required
              max={today}
              value={doneOn}
              onChange={(e) => setDoneOn(e.target.value)}
              className="min-h-11 rounded-md border border-border bg-background px-2 text-sm tabular-nums"
            />
          </label>
          <button type="submit" className={primary} disabled={markPending}>
            Salvar anotação
          </button>
          <button type="button" className={small} onClick={() => setEditing(false)}>
            Cancelar
          </button>
        </form>
      ) : null}
      {message ? <p className="text-xs font-semibold text-ok" role="status">{message}</p> : null}
      {error ? (
        <p role="alert" className="text-xs text-crit">
          {error instanceof ApiError ? error.message : 'A anotação não foi gravada. Verifique a conexão e tente de novo.'}
        </p>
      ) : null}
    </div>
  )
}
