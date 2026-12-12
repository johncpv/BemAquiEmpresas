import { useState } from 'react'
import { resendChannelOrderInvoice } from '@/api/generated/bemaqui'
import type { ChannelOrderInvoiceView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { INVOICE_DICAS, RESEND, sendStatusLook } from './invoices'

const secondary = 'inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold disabled:opacity-60'

/**
 * A nota no canal (MKT-00p CA 13 e 14): se a nota autorizada já foi ao canal e se ele aceitou. Na recusa, a mensagem segura do canal e "Reenviar nota"
 * (`marketplaces.edit`). Sem nota ainda, nada aparece.
 */
export function ChannelOrderInvoice({ channelOrderId, invoice, onDone }: { channelOrderId: string; invoice?: ChannelOrderInvoiceView | null; onDone: () => Promise<unknown> }) {
  const canEdit = useCan('marketplaces.edit')
  const [busy, setBusy] = useState(false)
  if (!invoice?.sendStatus) return null
  const look = sendStatusLook(invoice.sendStatus)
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
  return (
    <section aria-label="Nota no canal" className="space-y-2 rounded-md border border-border bg-card p-3 text-sm">
      <p className="inline-flex flex-wrap items-center gap-2">
        <b>Nota no canal</b>
        <StatusChip tone={look.tone}>{look.label}</StatusChip>
        {invoice.sendStatus === 'Sent' ? <Dica nome="Aguardando o canal aceitar a nota" texto={INVOICE_DICAS.aguardando} /> : null}
      </p>
      {invoice.accessKey ? <p className="break-all text-xs text-muted-foreground tabular-nums">Chave {invoice.accessKey}</p> : null}
      {invoice.sentAt ? <p className="tabular-nums">Enviada em {formatDateTime(invoice.sentAt)}{invoice.acceptedAt ? ` · aceita em ${formatDateTime(invoice.acceptedAt)}` : ''}</p> : null}
      {invoice.sendStatus === 'Failed' ? (
        <>
          {invoice.sendError ? <p className="text-crit-ink">{invoice.sendError}</p> : null}
          {canEdit ? <button type="button" className={secondary} disabled={busy} onClick={() => void resend()}>{RESEND}</button> : null}
        </>
      ) : null}
    </section>
  )
}
