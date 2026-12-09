import { useState } from 'react'
import { completeChannelOrderBuyer } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'

const input = 'min-h-11 w-full rounded-md border border-input bg-card px-3 py-2 text-sm'
const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60'

const FIELDS = [
  { key: 'name', label: 'Nome ou razão social', max: 200, mode: undefined },
  { key: 'document', label: 'CPF ou CNPJ', max: 18, mode: 'numeric' },
  { key: 'zip', label: 'CEP', max: 9, mode: 'numeric' },
  { key: 'street', label: 'Logradouro', max: 200, mode: undefined },
  { key: 'number', label: 'Número', max: 20, mode: undefined },
  { key: 'complement', label: 'Complemento', max: 100, mode: undefined },
  { key: 'district', label: 'Bairro', max: 100, mode: undefined },
  { key: 'city', label: 'Cidade', max: 100, mode: undefined },
  { key: 'state', label: 'UF', max: 2, mode: undefined },
] as const

type Key = (typeof FIELDS)[number]['key']

/**
 * "Completar o cadastro do comprador" (MKT-00j2 CA 5): o nome e o documento (e, se quiser, o endereço de cobrança) do comprador que o canal não informou. Só vale
 * para o cadastro criado pelo canal; o servidor confere o documento e recusa o que já pertence a outro cadastro.
 */
export function BuyerPanel({ orderId, onClose, onDone }: { orderId: string; onClose: () => void; onDone: () => Promise<void> }) {
  const [values, setValues] = useState<Record<Key, string>>({ name: '', document: '', zip: '', street: '', number: '', complement: '', district: '', city: '', state: '' })
  const [errors, setErrors] = useState<Partial<Record<string, string>>>({})
  const [message, setMessage] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const dirty = Object.values(values).some((v) => v.trim() !== '')
  const save = async () => {
    setSaving(true)
    setErrors({})
    setMessage(null)
    const opt = (v: string) => (v.trim() ? v.trim() : null)
    try {
      await completeChannelOrderBuyer(orderId, {
        name: values.name.trim(), document: values.document.trim(), zip: opt(values.zip), street: opt(values.street), number: opt(values.number), complement: opt(values.complement),
        district: opt(values.district), city: opt(values.city), state: opt(values.state.toUpperCase()), ibgeCode: null,
      })
      notifySuccess('Cadastro do comprador completado')
      await onDone()
      onClose()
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
    <SidePanel open onOpenChange={(open) => { if (!open) onClose() }} title="Completar o cadastro do comprador" dirty={dirty}
      description="O canal não informou um documento válido. Os dados vão ao cadastro do comprador criado pelo canal e ao pedido." initialFocus="first-field">
      <form className="space-y-3" data-panel-body onSubmit={(e) => { e.preventDefault(); void save() }} noValidate>
        {FIELDS.map((f) => (
          <label key={f.key} className="flex flex-col gap-1 text-sm font-semibold">
            {f.label}
            <input value={values[f.key]} maxLength={f.max} inputMode={f.mode} aria-invalid={!!errors[f.key]} className={input}
              onChange={(e) => setValues((v) => ({ ...v, [f.key]: e.target.value }))} />
            {errors[f.key] ? <span className="text-xs font-normal text-crit-ink">{errors[f.key]}</span> : null}
          </label>
        ))}
        {message ? <p role="alert" className="text-sm text-crit-ink">{message}</p> : null}
        <button type="submit" className={primary} disabled={saving || values.name.trim().length < 2 || !values.document.trim()}>Salvar o cadastro</button>
      </form>
    </SidePanel>
  )
}
