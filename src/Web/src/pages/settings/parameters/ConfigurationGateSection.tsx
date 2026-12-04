import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetCommercialParametersQueryKey, updateCommercialParameters, useGetCommercialParameters } from '@/api/generated/bemaqui'
import { ApiError } from '@/api/http'
import { Field, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'

/** Opções da trava (CFG-03b CA 29): quando a validação da Engenharia é exigida no orçamento com memorial de cálculo. */
const GATE_OPTIONS = [
  { value: 'BeforeSend', label: 'Antes de enviar o orçamento' },
  { value: 'BeforeApprove', label: 'Antes de aprovar o orçamento' },
  { value: 'BeforeBom', label: 'Só antes da lista de materiais' },
] as const

/** "Orçamento com memorial de cálculo": só aparece com o módulo Configurador liberado (o servidor devolve nulo sem ele). */
export function ConfigurationGateSection({ canEdit }: { canEdit: boolean }) {
  const query = useGetCommercialParameters()
  if (!query.data?.configurationGate) return null
  return <GateForm key={query.data.configurationGate} current={query.data.configurationGate} validity={query.data.validityDays ?? 15} canEdit={canEdit} />
}

function GateForm({ current, validity, canEdit }: { current: string; validity: number; canEdit: boolean }) {
  const client = useQueryClient()
  const [value, setValue] = useState(current)
  const [error, setError] = useState<string | undefined>()
  const save = async () => {
    try {
      const saved = await updateCommercialParameters({ defaultPct: null, validityDays: validity, configurationGate: value })
      client.setQueryData(getGetCommercialParametersQueryKey(), saved)
      notifySuccess('Regra salva')
      setError(undefined)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar a regra.')
    }
  }

  return (
    <FormSection title="Orçamento com memorial de cálculo" description="Quando a validação da Engenharia é exigida no orçamento com item configurado." grid="none">
      <fieldset disabled={!canEdit} className="space-y-3">
        <Field label="Exigir a validação" size="md" error={error} hint="O padrão é antes de enviar. Quem aprova o preço também enxerga o aviso no envio.">
          {(p) => <select {...p} value={value} onChange={(e) => setValue(e.target.value)} className={inputClass}>{GATE_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}</select>}
        </Field>
        {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar regra</button> : null}
      </fieldset>
    </FormSection>
  )
}
