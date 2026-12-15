import { useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import {
  getGetChannelOrderDeliveryQueryKey, printChannelOrderLabel, updateChannelOrderDelivery, useGetChannelOrderBuyer, useGetChannelOrderDelivery,
} from '@/api/generated/bemaqui'
import type { ChannelBuyerAddressView, ChannelDeliveryView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { formatDate } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { BuyerPanel } from './BuyerPanel'
import {
  ADDRESS_LABELS, type AddressFields, addressChanges, ASK_ACCESS, ASK_ACCESS_TEXT, BUYER_ERROR, DELIVERY_ERROR, NO_ADDRESS, PROTECTED_DICA, PROTECTED_FULL, PROTECTED_SR,
  purgedText, READ_LOGGED,
} from './buyerData'

const card = 'space-y-2 rounded-md border border-border bg-card p-3 text-sm'
const button = 'inline-flex min-h-11 items-center rounded-md border border-border px-3 py-2 text-sm font-semibold'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'
const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm'

/** "Dado protegido" (CA 14): sem botão de revelar; o leitor de tela lê "dado protegido", não as bolinhas. */
export function ProtectedData() {
  return (
    <span className="inline-flex items-center gap-1 text-muted-foreground">
      <span aria-label={PROTECTED_SR} role="img">{PROTECTED_FULL}</span>
      <Dica nome="Dado protegido" texto={PROTECTED_DICA} />
    </span>
  )
}

function AskAccess() {
  return (
    <p className="text-sm">
      <b>{ASK_ACCESS}</b>: {ASK_ACCESS_TEXT}
    </p>
  )
}

function addressLine(a?: ChannelBuyerAddressView | null) {
  if (!a) return null
  return [[a.street, a.number].filter(Boolean).join(', '), a.complement, a.district, [a.city, a.state].filter(Boolean).join('/'), a.zip].filter(Boolean).join(' · ')
}

/**
 * Blocos Comprador e Entrega da aba Canal (MKT-00o CA 4, 5 e 14). Cada bloco é um cartão, com a sua rota e a leitura registrada no servidor: o Comprador
 * completo só com "Ver dados do comprador"; a Entrega com ela ou com "Imprimir etiqueta e corrigir o endereço de entrega", sempre com o documento mascarado.
 */
export function BuyerDataBlocks({ channelOrderId, purgedAt }: { channelOrderId: string; purgedAt?: string | null }) {
  const canView = useCan('marketplaces.view_buyer_data')
  const canShip = useCan('marketplaces.ship')
  return (
    <div className="grid gap-3 md:grid-cols-2">
      <section aria-label="Comprador" className={card}>
        <h3 className="font-semibold">Comprador</h3>
        {purgedAt ? <p>{purgedText(formatDate(purgedAt))}</p> : null}
        {canView ? <BuyerFull channelOrderId={channelOrderId} /> : (<><ProtectedData />{!canShip ? <AskAccess /> : null}</>)}
      </section>
      <section aria-label="Entrega" className={card}>
        <h3 className="font-semibold">Entrega</h3>
        {canView || canShip ? <Delivery channelOrderId={channelOrderId} /> : (<><ProtectedData /><AskAccess /></>)}
      </section>
    </div>
  )
}

function BuyerFull({ channelOrderId }: { channelOrderId: string }) {
  const query = useGetChannelOrderBuyer(channelOrderId)
  if (query.isPending) return <div aria-busy="true"><Skeleton className="h-16" /></div>
  if (query.isError || !query.data) return <ErrorState title={BUYER_ERROR} message="Tente de novo; o resto do pedido continua funcionando." onRetry={() => void query.refetch()} />
  const b = query.data
  if (b.purgedAt && !b.fiscalKept) return <p className="text-muted-foreground">O pedido continua com número, valores, tarifas e resultado.</p>
  return (
    <>
      <dl className="grid gap-1">
        <div><dt className="text-xs text-muted-foreground">Nome</dt><dd className="font-semibold">{b.name ?? '—'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">CPF ou CNPJ</dt><dd className="font-semibold tabular-nums">{b.document ?? '—'}</dd></div>
        <div><dt className="text-xs text-muted-foreground">Endereço fiscal</dt><dd>{addressLine(b.fiscalAddress) ?? NO_ADDRESS}</dd></div>
        {b.nickname ? <div><dt className="text-xs text-muted-foreground">Apelido no canal</dt><dd>{b.nickname}</dd></div> : null}
      </dl>
      <p className="text-xs text-muted-foreground">{READ_LOGGED}</p>
    </>
  )
}

const toFields = (d: ChannelDeliveryView): AddressFields => ({
  recipient: d.recipient ?? '', zip: d.address?.zip ?? '', street: d.address?.street ?? '', number: d.address?.number ?? '', complement: d.address?.complement ?? '',
  district: d.address?.district ?? '', city: d.address?.city ?? '', state: d.address?.state ?? '',
})

function Delivery({ channelOrderId }: { channelOrderId: string }) {
  // Revisão B3: corrigir o endereço é só de quem despacha (marketplaces.ship); ver o dado inteiro não basta.
  const canShip = useCan('marketplaces.ship')
  const query = useGetChannelOrderDelivery(channelOrderId)
  const client = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [completing, setCompleting] = useState(false)
  const [labelMessage, setLabelMessage] = useState<string | null>(null)
  const canComplete = useCan('marketplaces.edit')
  if (query.isPending) return <div aria-busy="true"><Skeleton className="h-16" /></div>
  if (query.isError || !query.data) return <ErrorState title={DELIVERY_ERROR} message="Tente de novo; o resto do pedido continua funcionando." onRetry={() => void query.refetch()} />
  const d = query.data
  const printLabel = async () => {
    setLabelMessage(null)
    try {
      await printChannelOrderLabel(channelOrderId)
    } catch (e) {
      setLabelMessage(e instanceof ApiError ? e.message : 'Não foi possível buscar a etiqueta. Tente de novo.')
    }
  }
  const refresh = () => client.invalidateQueries({ queryKey: getGetChannelOrderDeliveryQueryKey(channelOrderId) })
  return (
    <>
      {d.purgedAt ? <p className="text-muted-foreground">Endereço de entrega eliminado.</p> : !d.address ? (
        <div className="space-y-2">
          <p className="text-muted-foreground">{NO_ADDRESS}</p>
          {canComplete ? <button type="button" className={button} onClick={() => setCompleting(true)}>Completar o cadastro do comprador</button> : null}
        </div>
      ) : (
        <dl className="grid gap-1">
          <div><dt className="text-xs text-muted-foreground">Destinatário</dt><dd className="font-semibold">{d.recipient ?? '—'}</dd></div>
          <div><dt className="text-xs text-muted-foreground">Endereço de entrega</dt><dd>{addressLine(d.address)}</dd></div>
          <div><dt className="text-xs text-muted-foreground">Documento do comprador</dt><dd className="tabular-nums" aria-label={PROTECTED_SR}>{d.documentMasked ?? '—'}</dd></div>
        </dl>
      )}
      <p className="text-xs text-muted-foreground">{READ_LOGGED}</p>
      <div className="flex flex-wrap gap-2">
        <button type="button" className={primary} onClick={() => void printLabel()}>Imprimir etiqueta</button>
        {canShip && d.hasSalesOrder && d.canChange && !d.purgedAt ? <button type="button" className={button} onClick={() => setEditing(true)}>Corrigir endereço</button> : null}
      </div>
      {labelMessage ? <p role="status" className="text-sm text-warn-ink">{labelMessage}</p> : null}
      {editing ? <DeliveryForm channelOrderId={channelOrderId} current={d} onClose={() => setEditing(false)} onSaved={async () => { await refresh(); setEditing(false) }} /> : null}
      {completing ? <BuyerPanel orderId={channelOrderId} onClose={() => setCompleting(false)} onDone={async () => { await refresh() }} /> : null}
    </>
  )
}

function DeliveryForm({ channelOrderId, current, onClose, onSaved }: { channelOrderId: string; current: ChannelDeliveryView; onClose: () => void; onSaved: () => Promise<void> }) {
  const before = toFields(current)
  const [values, setValues] = useState<AddressFields>(before)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [message, setMessage] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const changes = addressChanges(before, values)
  const save = async () => {
    setSaving(true)
    setErrors({})
    setMessage(null)
    const opt = (v: string) => (v.trim() ? v.trim() : null)
    try {
      await updateChannelOrderDelivery(channelOrderId, {
        recipient: opt(values.recipient), zip: opt(values.zip), street: opt(values.street), number: opt(values.number), complement: opt(values.complement),
        district: opt(values.district), city: opt(values.city), state: opt(values.state.toUpperCase()), ibgeCode: null, notes: null,
      })
      notifySuccess('Endereço salvo')
      await onSaved()
    } catch (e) {
      if (e instanceof ApiError) {
        setErrors(Object.fromEntries(Object.entries(e.fields ?? {}).map(([k, v]) => [k, v[0]])))
        setMessage(e.message)
      } else {
        setMessage('Não foi possível salvar. Tente de novo.')
      }
    } finally {
      setSaving(false)
    }
  }
  return (
    <form className="space-y-2" aria-label="Corrigir endereço" onSubmit={(e) => { e.preventDefault(); void save() }}>
      {(Object.keys(ADDRESS_LABELS) as (keyof AddressFields)[]).map((k) => (
        <label key={k} className="block text-sm font-medium">
          {ADDRESS_LABELS[k]}
          <input className={input + ' mt-1'} value={values[k]} maxLength={k === 'state' ? 2 : 200} onChange={(e) => setValues({ ...values, [k]: e.target.value })}
            aria-invalid={errors[k] ? true : undefined} />
          {errors[k] ? <span className="block text-xs text-crit-ink">{errors[k]}</span> : null}
        </label>
      ))}
      {changes.length > 0 ? (
        <div className="rounded-md bg-muted p-2" aria-label="O que muda">
          <b className="block text-sm">O que muda</b>
          <ul className="list-disc pl-5">{changes.map((c) => <li key={c}>{c}</li>)}</ul>
        </div>
      ) : <p className="text-muted-foreground">Nada mudou ainda.</p>}
      {message ? <p role="alert" className="text-sm text-crit-ink">{message}</p> : null}
      <div className="flex gap-2">
        <button type="button" className={button} onClick={onClose}>Voltar</button>
        <button type="submit" className={primary} disabled={saving || changes.length === 0}>Salvar endereço</button>
      </div>
    </form>
  )
}
