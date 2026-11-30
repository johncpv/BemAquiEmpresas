import { useState } from 'react'
import { updateQuote, useListQuoteCustomerAddresses, useListQuoteCustomerContacts } from '@/api/generated/bemaqui'
import type { QuoteDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormActions, FormError, FormGrid } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { FormLayout } from '@/components/layout/form-layout'
import { notifySuccess } from '@/components/ui/messages'

/** ATD-03b (LGPD): o texto veio do cliente pelo aplicativo; não acrescente documento nem dado sensível. */
export const REQUEST_NOTES_DICA = 'Não registre documento nem dado sensível aqui'

/** Aba Dados (CA 4 a 6): contato e obra do cliente, prazo prometido e observações. */
/** `proposedDays`: o prazo da simulação (PLN-05 CA 6) entra no campo, sem gravar; só "Salvar orçamento" grava. */
export function QuoteHeaderTab({ quote, editable, refresh, proposedDays, onSaved }: {
  quote: QuoteDetail
  editable: boolean
  refresh: () => Promise<void>
  proposedDays?: { days: number; nonce: number } | null
  onSaved?: () => void
}) {
  const contacts = useListQuoteCustomerContacts(quote.partyId)
  const addresses = useListQuoteCustomerAddresses(quote.partyId)
  const [contact, setContact] = useState(quote.contactId ?? '')
  const [site, setSite] = useState(quote.siteAddressId ?? '')
  const [days, setDays] = useState(quote.deliveryDays === null || quote.deliveryDays === undefined ? '' : String(quote.deliveryDays))
  const [notes, setNotes] = useState(quote.notes ?? '')
  const [applied, setApplied] = useState<number | null>(null)
  if (editable && proposedDays && proposedDays.nonce !== applied) {
    setApplied(proposedDays.nonce)
    setDays(String(proposedDays.days))
  }
  const fromSimulation = applied !== null && proposedDays?.nonce === applied && days === String(proposedDays.days)
  const [error, setError] = useState<{ message: string; fields: Record<string, string[]> } | null>(null)
  const save = async () => {
    try {
      await updateQuote(quote.id, { contactId: contact || null, siteAddressId: site || null, deliveryDays: days === '' ? null : Number(days), notes: notes.trim() || null, version: quote.version })
      notifySuccess('Orçamento salvo')
      onSaved?.()
      setError(null)
      await refresh()
    } catch (e) {
      setError(e instanceof ApiError ? { message: e.message, fields: e.fields } : { message: 'Não foi possível salvar o orçamento.', fields: {} })
    }
  }

  const field = (k: string) => error?.fields[k]?.[0]
  return (
    // Aba que é formulário (ADR 0044): coluna de 896 px e uma grade de 12 trilhas. Contato 6 · Obra 6 / Prazo 4 / Observações 12.
    <FormLayout>
    <fieldset disabled={!editable} className="space-y-4">
      <FormError message={error && Object.keys(error.fields).length === 0 ? error.message : undefined} />
      <p className="text-sm"><span className="text-muted-foreground">Cliente: </span><b>{quote.partyName}</b></p>
      <FormGrid>
        <Field label="Contato" size="lg" error={field('contactId')} hint="Vem com o contato de cobrança do cliente.">
          {(p) => <select {...p} value={contact} onChange={(e) => setContact(e.target.value)} className={inputClass}><option value="">Sem contato</option>{(contacts.data ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}{c.role ? ` · ${c.role}` : ''}</option>)}</select>}
        </Field>
        <Field label="Endereço da obra" size="lg" error={field('siteAddressId')} hint="Vem com o endereço de obra padrão do cliente.">
          {(p) => <select {...p} value={site} onChange={(e) => setSite(e.target.value)} className={inputClass}><option value="">Sem endereço</option>{(addresses.data ?? []).map((a) => <option key={a.id} value={a.id}>{a.street}, {a.number} · {a.city}/{a.state}</option>)}</select>}
        </Field>
        <Field label="Prazo de entrega prometido (dias)" size="md" error={field('deliveryDays')} hint={fromSimulation ? 'Preenchido pela simulação de prazo. Salve o orçamento para gravar.' : 'Dias corridos depois da aprovação.'}>
          {(p) => <input {...p} inputMode="numeric" maxLength={4} value={days} onChange={(e) => setDays(e.target.value.replace(/\D/g, ''))} className={inputClass + ' tabular-nums'} />}
        </Field>
        <Field label="Observações" size="full" error={field('notes')} dica={quote.origin === 'Conecta' || quote.origin === 'Api' ? REQUEST_NOTES_DICA : undefined}>{(p) => <textarea {...p} rows={4} maxLength={2200} value={notes} onChange={(e) => setNotes(e.target.value)} className={inputClass} />}</Field>
      </FormGrid>
      {editable ? <FormActions><button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar orçamento</button></FormActions> : null}
    </fieldset>
    </FormLayout>
  )
}
