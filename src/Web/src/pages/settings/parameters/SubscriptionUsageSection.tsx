import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetCommercialParametersQueryKey, updateCommercialParameters, useGetCommercialParameters } from '@/api/generated/bemaqui'
import type { CommercialParametersView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormGrid, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'
import { Skeleton } from '@/components/ui/states'

/** REC-01g CA 5: limite de variação da quantidade da assinatura por uso (padrão 30%); acima dele, o título espera confirmação. */
export function SubscriptionUsageSection({ canEdit }: { canEdit: boolean }) {
  const query = useGetCommercialParameters()
  if (query.isPending) return <Skeleton className="h-24" />
  if (query.isError) return null
  const value = query.data.subscriptionUsageVariationPct ?? 30
  return <VariationForm key={value} value={value} params={query.data} canEdit={canEdit} />
}

function VariationForm({ value, params, canEdit }: { value: number; params: CommercialParametersView; canEdit: boolean }) {
  const client = useQueryClient()
  const [pct, setPct] = useState(String(value))
  const [error, setError] = useState<string>()
  const save = async () => {
    const n = Number(pct)
    if (pct === '' || !Number.isInteger(n) || n < 0 || n > 1000) { setError('Informe um número inteiro de 0 a 1000.'); return }
    try {
      const saved = await updateCommercialParameters({ defaultPct: params.defaultPct ?? null, validityDays: params.validityDays ?? 15, subscriptionUsageVariationPct: n })
      client.setQueryData(getGetCommercialParametersQueryKey(), saved)
      notifySuccess('Limite salvo')
      setError(undefined)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar o limite.')
    }
  }

  return (
    <FormSection title="Assinatura por uso" description="Quando a quantidade informada pelo aplicativo muda o valor do mês mais que este limite, o título espera alguém confirmar." grid="none">
      <fieldset disabled={!canEdit} className="space-y-3">
        <FormGrid>
          <Field label="Variação sem confirmação (%)" size="md" error={error} hint="0 = toda mudança pede confirmação. Padrão: 30%.">{(p) => <input {...p} inputMode="numeric" maxLength={4} value={pct} onChange={(e) => setPct(e.target.value.replace(/[^0-9]/g, ''))} className={inputClass + ' tabular-nums'} />}</Field>
        </FormGrid>
        {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar limite</button> : null}
      </fieldset>
    </FormSection>
  )
}
