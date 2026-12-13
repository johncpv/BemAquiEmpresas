import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  authorizeChannelAutoInvoice, getGetChannelAccountQueryKey, getGetChannelAutoInvoiceGeneralQueryKey, getGetChannelAutoInvoiceQueryKey, pauseAllChannelAutoInvoice,
  pauseChannelAutoInvoice, resumeAllChannelAutoInvoice, revokeChannelAutoInvoice, useGetChannelAutoInvoice, useGetChannelAutoInvoiceGeneral,
} from '@/api/generated/bemaqui'
import type { ChannelAutoInvoiceGeneralView, ChannelAutoInvoiceView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError } from '@/components/form/form'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatBrDecimal, parseBrDecimal } from '@/lib/decimal'
import { formatDateTime, formatMoney } from '@/lib/format'
import { AUTO_INVOICE } from './invoices'

const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm tabular-nums aria-[invalid=true]:border-crit'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-input bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * "Emitir a nota sem clique" na Conta do canal → Parâmetros (MKT-00p2 CA 11, U-9). Autorizar e retomar pedem `fiscal.approve`, `marketplaces.edit` e o código do
 * 2FA (o servidor recusa com two_factor_required e o diálogo único pede o código); pausar e desligar não pedem 2FA. O texto aceito vem do servidor.
 */
export function ChannelAutoInvoice({ accountId }: { accountId: string }) {
  const query = useGetChannelAutoInvoice(accountId)
  const general = useGetChannelAutoInvoiceGeneral()
  if (query.isPending) return <div className="mt-6 max-w-xl" aria-busy="true" aria-label={AUTO_INVOICE.title}><Skeleton className="h-28" /></div>
  if (query.isError || !query.data) {
    return <ErrorState className="mt-6" title={AUTO_INVOICE.loadError} message="O resto da conta continua funcionando." onRetry={() => void query.refetch()} />
  }
  return <AutoInvoicePanel key={query.data.version} accountId={accountId} view={query.data} general={general.data} />
}

export function AutoInvoicePanel({ accountId, view, general }: { accountId: string; view: ChannelAutoInvoiceView; general?: ChannelAutoInvoiceGeneralView }) {
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getGetChannelAutoInvoiceQueryKey(accountId) })
    await client.invalidateQueries({ queryKey: getGetChannelAutoInvoiceGeneralQueryKey() })
    await client.invalidateQueries({ queryKey: getGetChannelAccountQueryKey(accountId) })
  }
  const paused = view.enabled && view.pausedAt != null
  const generalPaused = general?.pausedAt != null
  return (
    <section className="mt-6 max-w-xl space-y-3" aria-label={AUTO_INVOICE.title}>
      <h2 className="inline-flex items-center font-semibold">{AUTO_INVOICE.title}<Dica nome={AUTO_INVOICE.title} texto={AUTO_INVOICE.dica} /></h2>
      <p className="flex flex-wrap items-center gap-2 text-sm">
        {!view.enabled ? <StatusChip tone="neutral">Desligada</StatusChip> : paused ? <StatusChip tone="warn">Pausada</StatusChip> : <StatusChip tone="ok">Ligada</StatusChip>}
        {generalPaused ? <StatusChip tone="warn">Pausada em todas as contas</StatusChip> : null}
      </p>
      {view.enabled ? (
        <div className="space-y-1 text-sm">
          <p>Autorizada por {view.authorizedBy ?? 'pessoa'}{view.authorizedAt ? ` em ${formatDateTime(view.authorizedAt)}` : ''}.</p>
          <p className="tabular-nums">Teto do dia: {view.dailyCount} notas e {formatMoney(view.dailyAmount)}. Hoje: {view.todayCount} {view.todayCount === 1 ? 'nota' : 'notas'}, {formatMoney(view.todayAmount)}.</p>
          {paused ? <p className="text-warn-ink">{view.pauseReason ?? 'Pausada.'}</p> : null}
        </div>
      ) : (
        <div className="space-y-1 text-sm">
          <p>{AUTO_INVOICE.off}</p>
          {view.endReason ? <p className="text-muted-foreground">Última autorização encerrada: {view.endReason}</p> : null}
        </div>
      )}
      <div className="flex flex-wrap gap-2">
        {view.canAuthorize && !editing ? (
          <button type="button" className={primary} onClick={() => setEditing(true)}>{view.enabled ? (paused ? 'Retomar' : 'Mudar os limites') : AUTO_INVOICE.start}</button>
        ) : null}
        {view.canPause && view.enabled && !paused ? (
          <ConfirmDialog verb="Pausar" done="Pausada" title="Pausar a emissão sem clique desta conta?" description="As notas param de sair sozinhas na hora. Para voltar, autorize de novo."
            onConfirm={async () => { await pauseChannelAutoInvoice(accountId); await refresh() }} trigger={<button type="button" className={secondary}>Pausar</button>} />
        ) : null}
        {view.canPause && view.enabled ? (
          <ConfirmDialog verb="Desligar" done="Desligada" title="Desligar a emissão sem clique?" description="A autorização acaba. As notas voltam a sair só pelo botão Emitir nota."
            onConfirm={async () => { await revokeChannelAutoInvoice(accountId); await refresh() }} trigger={<button type="button" className={secondary}>Desligar</button>} />
        ) : null}
      </div>
      {editing ? <GrantForm accountId={accountId} view={view} onDone={async () => { setEditing(false); await refresh() }} onCancel={() => setEditing(false)} /> : null}
      {general ? <GeneralPause general={general} onChanged={refresh} /> : null}
    </section>
  )
}

function GrantForm({ accountId, view, onDone, onCancel }: { accountId: string; view: ChannelAutoInvoiceView; onDone: () => Promise<void>; onCancel: () => void }) {
  const [count, setCount] = useState(view.dailyCount > 0 ? String(view.dailyCount) : '')
  const [amount, setAmount] = useState(view.dailyAmount > 0 ? formatBrDecimal(String(view.dailyAmount), 2) : '')
  const [failures, setFailures] = useState(String(view.failureLimit || 3))
  const [accepted, setAccepted] = useState(false)
  const [saving, setSaving] = useState(false)
  const [fields, setFields] = useState<Record<string, string>>({})
  const [error, setError] = useState<string>()
  const submit = async () => {
    setError(undefined)
    setFields({})
    if (!accepted) {
      setFields({ accepted: 'Marque que você autoriza a emissão sem clique.' })
      return
    }
    const parsedAmount = parseBrDecimal(amount, 2)
    if (parsedAmount === null) {
      setFields({ dailyAmount: 'Informe o valor máximo por dia, em reais e centavos.' })
      return
    }
    setSaving(true)
    try {
      await authorizeChannelAutoInvoice(accountId, {
        dailyCount: Number(count), dailyAmount: Number(parsedAmount), failureLimit: Number(failures), accepted, termsHash: view.termsHash, version: view.version,
      })
      notifySuccess('Autorizada')
      await onDone()
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setFields(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v.join(' ')])))
      else if (e instanceof ApiError && (e.code === 'concurrency_conflict' || e.code === 'auto_invoice_terms_changed')) setError(e.code === 'auto_invoice_terms_changed' ? e.message : 'Outra pessoa alterou esta conta. Recarregue a página e refaça a autorização.')
      else setError(e instanceof ApiError ? e.message : 'Não foi possível autorizar. Tente de novo.')
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="space-y-3 rounded-md border border-border p-3" aria-label="Autorizar a emissão sem clique" noValidate onSubmit={(e) => { e.preventDefault(); void submit() }}>
      <p className="text-sm font-semibold">{AUTO_INVOICE.effect}</p>
      <FormError message={error} />
      <Field label="Teto do dia em notas" required error={fields.dailyCount} hint="Até 500 notas por dia nesta conta.">
        {(p) => <input {...p} inputMode="numeric" value={count} onChange={(e) => setCount(e.target.value)} className={input} />}
      </Field>
      <Field label="Teto do dia em valor (R$)" required error={fields.dailyAmount} hint="A soma das notas emitidas sem clique no dia.">
        {(p) => <input {...p} inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} className={input} />}
      </Field>
      <Field label="Falhas seguidas que pausam" required error={fields.failureLimit} hint="De 1 a 10. Ao chegar, a emissão pausa e você é avisado.">
        {(p) => <input {...p} inputMode="numeric" value={failures} onChange={(e) => setFailures(e.target.value)} className={input} />}
      </Field>
      <label className="flex min-h-11 items-start gap-2 text-sm">
        <input type="checkbox" className="mt-1 size-4" checked={accepted} onChange={(e) => setAccepted(e.target.checked)} aria-invalid={fields.accepted ? true : undefined} />
        <span>{view.terms}</span>
      </label>
      {fields.accepted ? <p className="text-sm text-crit-ink" role="alert">{fields.accepted}</p> : null}
      <p className="text-xs text-muted-foreground">Pede o código da verificação em duas etapas.</p>
      <div className="flex flex-wrap gap-2">
        <button type="submit" className={primary} disabled={saving}>Autorizar</button>
        <button type="button" className={secondary} onClick={onCancel}>Cancelar</button>
      </div>
    </form>
  )
}

function GeneralPause({ general, onChanged }: { general: ChannelAutoInvoiceGeneralView; onChanged: () => Promise<void> }) {
  if (general.pausedAt != null) {
    return (
      <p className="flex flex-wrap items-center gap-2 text-sm">
        <span>Pausada em todas as contas{general.pausedBy ? ` por ${general.pausedBy}` : ''} em {formatDateTime(general.pausedAt)}.</span>
        {general.canResume ? (
          <ConfirmDialog verb="Retomar em todas" done="Retomada" title="Retomar a emissão sem clique em todas as contas?" description="As contas autorizadas voltam a emitir sozinhas. Pede o código da verificação em duas etapas."
            onConfirm={async () => { await resumeAllChannelAutoInvoice(); await onChanged() }} trigger={<button type="button" className={secondary}>Retomar em todas</button>} />
        ) : null}
      </p>
    )
  }
  return general.canPause ? (
    <ConfirmDialog verb="Pausar em todas" done="Pausada em todas" title="Pausar a emissão sem clique em todas as contas?" description="Nenhuma conta da empresa emite nota sem clique até alguém retomar."
      onConfirm={async () => { await pauseAllChannelAutoInvoice(); await onChanged() }} trigger={<button type="button" className={secondary}>Pausar em todas as contas</button>} />
  ) : null
}
