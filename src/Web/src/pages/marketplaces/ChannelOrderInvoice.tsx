import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { resendChannelOrderInvoice, sendChannelOrderExternalInvoice } from '@/api/generated/bemaqui'
import type { ChannelOrderInvoiceView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { MOBILE, useMediaQuery } from '@/hooks/useMediaQuery'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { DESKTOP_ONLY, EXTERNAL, externalDifferences, IN_CHANNEL_HINT, INVOICE_DICAS, NEXT_LABEL, RESEND, sendStatusLook } from './invoices'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'
const MAX_BYTES = 2 * 1024 * 1024

/**
 * A nota no canal (MKT-00p CA 13 e 14): se a nota autorizada já foi ao canal e se ele aceitou. Na recusa, a mensagem segura do canal e "Reenviar nota"
 * (`marketplaces.edit`). MKT-00p3: "Enviar o XML da nota" emitida por fora, quando o pedido aceita (sem nota do sistema e antes de o canal aceitar). Sem nota e sem
 * essa saída, nada aparece.
 */
export function ChannelOrderInvoice({ channelOrderId, invoice, onDone }: { channelOrderId: string; invoice?: ChannelOrderInvoiceView | null; onDone: () => Promise<unknown> }) {
  const canEdit = useCan('marketplaces.edit')
  const mobile = useMediaQuery(MOBILE)
  const [busy, setBusy] = useState(false)
  const [sending, setSending] = useState(false)
  if (!invoice?.sendStatus && !invoice?.canSendExternal) return null
  const look = invoice.sendStatus ? sendStatusLook(invoice.sendStatus) : null
  const resend = async () => {
    setBusy(true)
    try {
      await resendChannelOrderInvoice(channelOrderId)
      notifySuccess('Nota reenviada ao canal')
      await onDone()
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível reenviar a nota. Tente de novo.')
    } finally {
      setBusy(false)
    }
  }
  const external = !!invoice.external
  return (
    <section aria-label="Nota no canal" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <p className="inline-flex flex-wrap items-center gap-2">
        <b>Nota no canal</b>
        {look ? <StatusChip tone={look.tone}>{look.label}</StatusChip> : null}
        {invoice.sendStatus === 'Sent' ? <Dica nome="Aguardando o canal aceitar a nota" texto={INVOICE_DICAS.aguardando} /> : null}
        {external ? <StatusChip tone="info">{EXTERNAL.label}</StatusChip> : null}
      </p>
      {invoice.accessKey ? <p className="break-all text-xs text-muted-foreground tabular-nums">Chave {invoice.accessKey}</p> : null}
      {external && invoice.externalAt ? <p className="tabular-nums">XML enviado em {formatDateTime(invoice.externalAt)}</p> : null}
      {invoice.sentAt ? <p className="tabular-nums">Enviada em {formatDateTime(invoice.sentAt)}{invoice.acceptedAt ? ` · aceita em ${formatDateTime(invoice.acceptedAt)}` : ''}</p> : null}
      {invoice.sendStatus === 'InChannel' ? (
        <>
          {invoice.sendError ? <p className="text-warn-ink">{invoice.sendError}</p> : null}
          <p className="text-muted-foreground">{IN_CHANNEL_HINT}</p>
        </>
      ) : null}
      {invoice.sendStatus === 'Accepted' ? (
        <p><Link to="/app/canais/pedidos" search={{ etapa: 'ToLabel' } as never} className="font-semibold text-primary">Próximo passo: {NEXT_LABEL}</Link></p>
      ) : null}
      {invoice.sendStatus === 'Failed' ? (
        <>
          {invoice.sendError ? <p className="text-crit-ink">{invoice.sendError}</p> : null}
          {canEdit ? <button type="button" className={secondary} disabled={busy} onClick={() => void resend()}>{RESEND}</button> : null}
        </>
      ) : null}
      {invoice.canSendExternal && canEdit ? (
        mobile ? (
          <p className="text-muted-foreground">{EXTERNAL.send}: {DESKTOP_ONLY}</p>
        ) : sending ? (
          <ExternalInvoiceForm channelOrderId={channelOrderId} replacing={external} onCancel={() => setSending(false)}
            onDone={async () => { setSending(false); await onDone() }} />
        ) : (
          <p className="inline-flex flex-wrap items-center gap-1">
            <button type="button" className={secondary} onClick={() => setSending(true)}>{external ? EXTERNAL.replace : EXTERNAL.send}</button>
            <Dica nome={EXTERNAL.send} texto={EXTERNAL.dica} />
          </p>
        )
      ) : null}
    </section>
  )
}

/**
 * O envio do XML (MKT-00p3 CA 18 a 20): o arquivo vai ao servidor, que confere tudo. Recusado, aparece o motivo (sem o conteúdo do arquivo). Diferente do pedido,
 * aparecem as diferenças e, para quem pode emitir notas, "Encaminhar mesmo assim" com o motivo. Trocar o XML pede o motivo.
 */
function ExternalInvoiceForm({ channelOrderId, replacing, onCancel, onDone }: { channelOrderId: string; replacing: boolean; onCancel: () => void; onDone: () => Promise<unknown> }) {
  const canIssue = useCan('fiscal.create')
  const [file, setFile] = useState<File | null>(null)
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [differences, setDifferences] = useState<string[]>([])
  const needsReason = replacing || differences.length > 0
  const submit = async (confirm: boolean) => {
    if (!file) {
      setMessage('Escolha o arquivo XML da nota.')
      return
    }
    if (file.size > MAX_BYTES) {
      setMessage('O arquivo precisa ter até 2 MB.')
      return
    }
    setBusy(true)
    setMessage(null)
    try {
      await sendChannelOrderExternalInvoice(channelOrderId, { file, confirm, reason: needsReason ? reason.trim() : undefined })
      notifySuccess(EXTERNAL.done)
      await onDone()
    } catch (e) {
      if (e instanceof ApiError && e.code === 'external_invoice_differs') {
        setDifferences(externalDifferences(e.fields))
        setMessage(e.message)
      } else setMessage(e instanceof ApiError ? e.message : EXTERNAL.error)
    } finally {
      setBusy(false)
    }
  }
  return (
    <form aria-label={EXTERNAL.send} aria-busy={busy} className="space-y-2" onSubmit={(e) => { e.preventDefault(); void submit(false) }}>
      <label className="flex flex-col gap-1 font-medium">{EXTERNAL.file}
        <input type="file" accept=".xml,application/xml,text/xml" disabled={busy} className="text-sm"
          onChange={(e) => { setFile(e.target.files?.[0] ?? null); setDifferences([]); setMessage(null) }} />
      </label>
      {needsReason ? (
        <label className="flex flex-col gap-1 font-medium">{EXTERNAL.reason}
          <textarea className="min-h-20 rounded-md border border-border bg-background p-2 text-sm" maxLength={300} value={reason} disabled={busy}
            onChange={(e) => setReason(e.target.value)} />
          <span className="text-xs font-normal text-muted-foreground">{EXTERNAL.reasonHint}</span>
        </label>
      ) : null}
      <div role="alert" aria-live="polite" className="space-y-1 text-crit-ink empty:hidden">
        {message ? <p>{message}</p> : null}
        {differences.length > 0 ? (
          <ul className="list-disc pl-5" aria-label={EXTERNAL.differs}>
            {differences.map((d) => <li key={d}>{d}</li>)}
          </ul>
        ) : null}
        {differences.length > 0 && !canIssue ? <p>{EXTERNAL.noConfirm}</p> : null}
      </div>
      <div className="flex flex-wrap gap-2">
        {differences.length > 0 ? (
          canIssue ? <button type="button" className={primary} disabled={busy} onClick={() => void submit(true)}>{EXTERNAL.confirm}</button> : null
        ) : (
          <button type="submit" className={primary} disabled={busy || !file}>{replacing ? EXTERNAL.replace : EXTERNAL.send}</button>
        )}
        <button type="button" className={secondary} disabled={busy} onClick={onCancel}>Cancelar</button>
      </div>
    </form>
  )
}
