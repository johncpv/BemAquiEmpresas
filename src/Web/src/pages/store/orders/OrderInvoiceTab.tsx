import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { createSalesOrderInvoice, getDownloadOutgoingInvoiceDanfeUrl, getDownloadOutgoingInvoiceXmlUrl, registerOutsideSalesOrderInvoice } from '@/api/generated/bemaqui'
import type { SalesOrderDetail, SalesOrderInvoiceView } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { Field } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { DateInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { cleanAccessKey, INVOICE_BANDS, INVOICE_STATUS, isAccessKey, ORDER_DICAS } from './orders'

const today = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'America/Sao_Paulo' })
const button = 'min-h-11 rounded-md border border-border px-3 text-sm font-semibold'
const primaryButton = 'min-h-11 rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground'

/**
 * Aba Nota do pedido (VND-02b-2): a NF-e da venda (rascunho criado no pagamento), a faixa da situação e o próximo passo. "Emitir nota" e "Corrigir nota"
 * abrem a nota no Fiscal (a conferência e o botão de emitir ficam lá); "Nova nota" cria a tentativa seguinte; "Nota informada por fora" registra a NF-e
 * emitida em outro sistema. O DANFE e o XML só com <c>fiscal.view</c> (trazem CPF e endereço).
 */
export function OrderInvoiceTab({ order, onChanged }: { order: SalesOrderDetail; onChanged: () => void }) {
  const invoice = order.invoice
  const [outside, setOutside] = useState(false)
  const [error, setError] = useState<string | null>(null)
  if (!invoice) {
    return <p className="rounded-md border border-border p-4 text-sm text-muted-foreground">Sem nota ainda. A nota nasce quando o pedido é pago.</p>
  }

  const band = invoice.band ? INVOICE_BANDS[invoice.band] : null
  const fiscalLink = (verb: string) => invoice.invoiceId
    ? <Link to={'/app/fiscal/saida/$id' as never} params={{ id: invoice.invoiceId } as never} className={primaryButton + ' inline-flex items-center'}>{verb}</Link>
    : null
  const download = async (xml: boolean) => {
    if (!invoice.invoiceId) return
    setError(null)
    try {
      await apiDownload(xml ? getDownloadOutgoingInvoiceXmlUrl(invoice.invoiceId) : getDownloadOutgoingInvoiceDanfeUrl(invoice.invoiceId), `${invoice.accessKey ?? invoice.invoiceId}-${xml ? 'nfe.xml' : 'danfe.pdf'}`)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível baixar.')
    }
  }
  const newInvoice = async () => {
    setError(null)
    try {
      await createSalesOrderInvoice(order.id)
      onChanged()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível criar a nota.')
    }
  }

  return (
    <div className="grid gap-3 text-sm">
      {band ? (
        <div role="status" className={band.tone === 'crit' ? 'rounded-md border border-crit-soft bg-crit-soft px-3 py-2 text-crit-ink' : band.tone === 'warn' ? 'rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-warn-ink' : 'rounded-md border border-info-soft bg-info-soft px-3 py-2 text-info-ink'}>
          {band.text}
          {invoice.band === 'Rejected' && invoice.rejectionReason ? <span className="mt-1 block"><b>Motivo da SEFAZ:</b> {invoice.rejectionReason}</span> : null}
        </div>
      ) : null}
      {invoice.status ? (
        <dl className="grid gap-3 rounded-md border border-border bg-card p-4 sm:grid-cols-2 lg:grid-cols-4">
          <div><dt className="text-muted-foreground">Nota</dt><dd className="font-semibold">{invoice.label ?? 'NF-e (rascunho)'}{invoice.issuedOutside ? ' · informada por fora' : ''}</dd></div>
          <div><dt className="text-muted-foreground">Situação</dt><dd><StatusChip tone={invoice.status === 'Authorized' ? 'ok' : invoice.status === 'Rejected' || invoice.status === 'Denied' ? 'crit' : invoice.status === 'Cancelled' ? 'neutral' : 'info'}>{INVOICE_STATUS[invoice.status] ?? invoice.status}</StatusChip></dd></div>
          {invoice.totalAmount != null ? <div><dt className="text-muted-foreground">Total da nota</dt><dd className="font-semibold"><Money value={Number(invoice.totalAmount)} /></dd></div> : null}
          {invoice.issuedOn ? <div><dt className="text-muted-foreground">Emitida em</dt><dd className="tabular-nums">{formatDate(invoice.issuedOn)}</dd></div> : null}
          {invoice.accessKey ? <div className="sm:col-span-2 lg:col-span-4"><dt className="text-muted-foreground">Chave de acesso<Dica nome="Chave de acesso" texto={ORDER_DICAS.chave} /></dt><dd className="break-all tabular-nums">{invoice.accessKey}</dd></div> : null}
          {invoice.calculationError ? <div className="sm:col-span-2 lg:col-span-4 text-warn-ink">{invoice.calculationError}</div> : null}
        </dl>
      ) : (
        <p className="rounded-md border border-border p-4 text-muted-foreground">{invoice.fiscalReleased ? 'Sem nota ainda. A nota nasce quando o pedido é pago.' : 'O Fiscal não está liberado: a nota não é emitida por aqui.'}</p>
      )}
      <div className="flex flex-wrap gap-2">
        {invoice.canIssue ? fiscalLink('Emitir nota') : null}
        {invoice.canCorrect ? fiscalLink('Corrigir nota') : null}
        {invoice.canNewInvoice ? <button type="button" onClick={() => void newInvoice()} className={primaryButton}>Nova nota</button> : null}
        {invoice.canViewFiles && invoice.hasDanfe ? <button type="button" onClick={() => void download(false)} className={button}>Baixar DANFE</button> : null}
        {invoice.canViewFiles && invoice.hasXml ? <button type="button" onClick={() => void download(true)} className={button}>Baixar XML</button> : null}
        {invoice.canRegisterOutside ? <button type="button" onClick={() => setOutside(true)} className={button}>Nota informada por fora</button> : null}
        {invoice.canRegisterOutside ? <Dica nome="Nota informada por fora" texto={ORDER_DICAS.notaPorFora} /> : null}
      </div>
      {!invoice.canShipWithoutInvoice && invoice.withoutInvoiceRefusal && order.status === 'Picked' ? <p className="text-muted-foreground">{invoice.withoutInvoiceRefusal}</p> : null}
      {error ? <p role="alert" className="text-crit-ink">{error}</p> : null}
      <OutsideInvoiceDialog order={order} invoice={invoice} open={outside} onOpenChange={setOutside} onDone={() => { setOutside(false); onChanged() }} />
    </div>
  )
}

/** "Nota informada por fora" (CA 17): série, número, chave de 44 dígitos e data. O pedido fica faturado sem passar pelo Emissor. */
export function OutsideInvoiceDialog({ order, open, onOpenChange, onDone }: { order: SalesOrderDetail; invoice: SalesOrderInvoiceView; open: boolean; onOpenChange: (open: boolean) => void; onDone: () => void }) {
  const [series, setSeries] = useState('1')
  const [number, setNumber] = useState('')
  const [key, setKey] = useState('')
  const [issuedOn, setIssuedOn] = useState(today())
  const cleanKey = cleanAccessKey(key)
  const seriesOk = /^\d{1,3}$/.test(series)
  const numberOk = /^\d{1,9}$/.test(number) && Number(number) > 0
  return (
    <ConfirmDialog open={open} onOpenChange={onOpenChange} verb="Informar nota" done="Nota informada" title={`Nota informada por fora: pedido ${order.number}`}
      onOpen={() => { setSeries('1'); setNumber(''); setKey(''); setIssuedOn(today()) }}
      preconditions={[
        { ok: seriesOk, text: 'Informe a série (até 3 números).' },
        { ok: numberOk, text: 'Informe o número da nota.' },
        { ok: isAccessKey(cleanKey), text: 'A chave de acesso tem 44 caracteres.' },
        { ok: !!issuedOn && issuedOn <= today(), text: 'A data da nota não pode ser futura.' },
      ]}
      impact={<p>O pedido fica Faturado e a nota fica registrada sem passar pelo Emissor. O rascunho da nota, se houver, é descartado. O sistema confere a chave e avisa os Proprietários.</p>}
      onConfirm={async () => {
        await registerOutsideSalesOrderInvoice(order.id, { series: Number(series), number: Number(number), accessKey: cleanKey, issuedOn })
        onDone()
      }}>
      <Field label="Série" required>{(p) => <input {...p} autoFocus inputMode="numeric" maxLength={3} value={series} onChange={(e) => setSeries(e.target.value)} className={inputClass} />}</Field>
      <Field label="Número" required>{(p) => <input {...p} inputMode="numeric" maxLength={9} value={number} onChange={(e) => setNumber(e.target.value)} className={inputClass} />}</Field>
      <Field label="Chave de acesso" required dica={ORDER_DICAS.chave}>{(p) => <input {...p} maxLength={54} value={key} onChange={(e) => setKey(e.target.value)} className={inputClass} />}</Field>
      <Field label="Data da nota" required>{(p) => <DateInput {...p} value={issuedOn} onChange={setIssuedOn} />}</Field>
    </ConfirmDialog>
  )
}
