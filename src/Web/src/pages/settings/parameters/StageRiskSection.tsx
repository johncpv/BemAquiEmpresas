import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { getGetCommercialParametersQueryKey, updateCommercialParameters, useGetCommercialParameters } from '@/api/generated/bemaqui'
import type { CommercialParametersView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { notifySuccess } from '@/components/ui/messages'
import { Skeleton } from '@/components/ui/states'
import { SERVICE_PROFILES } from '@/navigation/modules'
import { useHasProfile } from '@/navigation/navigation-context'
import { riskDaysError } from './stage-risk'

/** "Em risco" da etapa do projeto de serviço (EXE-03c CA 6, parâmetro projects.stage_risk_days): só no perfil Serviços; edita com settings.edit. */
export function StageRiskSection({ canEdit }: { canEdit: boolean }) {
  const services = useHasProfile(SERVICE_PROFILES)
  const query = useGetCommercialParameters({ query: { enabled: services } })
  if (!services) return null
  if (query.isPending) return <Skeleton className="h-24" />
  if (query.isError || !query.data) return null
  return <StageRiskForm key={String(query.data.stageRiskDays)} params={query.data} canEdit={canEdit} />
}

function StageRiskForm({ params, canEdit }: { params: CommercialParametersView; canEdit: boolean }) {
  const client = useQueryClient()
  const [days, setDays] = useState(String(params.stageRiskDays ?? 2))
  const [error, setError] = useState<string | undefined>()
  const save = async () => {
    const invalid = riskDaysError(days)
    if (invalid) {
      setError(invalid)
      return
    }

    try {
      const saved = await updateCommercialParameters({ defaultPct: params.defaultPct ?? null, validityDays: params.validityDays ?? 15, stageRiskDays: Number(days) })
      client.setQueryData(getGetCommercialParametersQueryKey(), saved)
      notifySuccess('Prazo de aviso salvo')
      setError(undefined)
    } catch (e) {
      setError(e instanceof ApiError ? e.fields.stageRiskDays?.[0] ?? e.message : 'Não foi possível salvar o prazo de aviso.')
    }
  }

  return (
    <FormSection title="Prazo das etapas" description="A etapa fica Em risco quando faltam até estes dias para o fim previsto; depois do fim, Atrasada." grid="none">
      <fieldset disabled={!canEdit} className="space-y-3">
        <Field label="Avisar &quot;Em risco&quot; com quantos dias de antecedência" size="md" error={error} hint="De 0 a 30 dias. Padrão: 2.">
          {(p) => <input {...p} inputMode="numeric" maxLength={2} value={days} onChange={(e) => { setDays(e.target.value.replace(/[^0-9]/g, '')); setError(undefined) }} className={inputClass + ' tabular-nums'} />}
        </Field>
        {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar prazo de aviso</button> : null}
      </fieldset>
    </FormSection>
  )
}
