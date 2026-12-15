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
import { retroactiveDaysError, riskDaysError } from './stage-risk'

/**
 * Prazos do projeto de serviço: "Em risco" da etapa (EXE-03c CA 6, projects.stage_risk_days) e prazo retroativo das horas (EXE-04a CA 1,
 * time.retroactive_days). Só no perfil Serviços; edita com settings.edit.
 */
export function StageRiskSection({ canEdit }: { canEdit: boolean }) {
  const services = useHasProfile(SERVICE_PROFILES)
  const query = useGetCommercialParameters({ query: { enabled: services } })
  if (!services) return null
  if (query.isPending) return <Skeleton className="h-24" />
  if (query.isError || !query.data) return null
  return <StageRiskForm key={`${query.data.stageRiskDays}-${query.data.timeRetroactiveDays}`} params={query.data} canEdit={canEdit} />
}

function StageRiskForm({ params, canEdit }: { params: CommercialParametersView; canEdit: boolean }) {
  const client = useQueryClient()
  const [days, setDays] = useState(String(params.stageRiskDays ?? 2))
  const [retroactive, setRetroactive] = useState(String(params.timeRetroactiveDays ?? 7))
  const [error, setError] = useState<string | undefined>()
  const [retroactiveError, setRetroactiveError] = useState<string | undefined>()
  const save = async () => {
    const invalid = riskDaysError(days)
    const invalidRetroactive = retroactiveDaysError(retroactive)
    setError(invalid)
    setRetroactiveError(invalidRetroactive)
    if (invalid || invalidRetroactive) return

    try {
      const saved = await updateCommercialParameters({ defaultPct: params.defaultPct ?? null, validityDays: params.validityDays ?? 15, stageRiskDays: Number(days), timeRetroactiveDays: Number(retroactive) })
      client.setQueryData(getGetCommercialParametersQueryKey(), saved)
      notifySuccess('Prazos salvos')
    } catch (e) {
      if (e instanceof ApiError && e.fields.timeRetroactiveDays?.[0]) setRetroactiveError(e.fields.timeRetroactiveDays[0])
      else setError(e instanceof ApiError ? e.fields.stageRiskDays?.[0] ?? e.message : 'Não foi possível salvar os prazos.')
    }
  }

  return (
    <FormSection title="Prazos dos projetos de serviço" description="A etapa fica Em risco quando faltam até estes dias para o fim previsto; depois do fim, Atrasada. As horas podem ser lançadas até o prazo retroativo." grid="none">
      <fieldset disabled={!canEdit} className="space-y-3">
        <Field label="Avisar &quot;Em risco&quot; com quantos dias de antecedência" size="md" error={error} hint="De 0 a 30 dias. Padrão: 2.">
          {(p) => <input {...p} inputMode="numeric" maxLength={2} value={days} onChange={(e) => { setDays(e.target.value.replace(/[^0-9]/g, '')); setError(undefined) }} className={inputClass + ' tabular-nums'} />}
        </Field>
        <Field label="Lançar horas de até quantos dias atrás" size="md" error={retroactiveError} hint="De 0 a 31 dias. Padrão: 7. Depois disso, só quem edita o projeto corrige, com motivo.">
          {(p) => <input {...p} inputMode="numeric" maxLength={2} value={retroactive} onChange={(e) => { setRetroactive(e.target.value.replace(/[^0-9]/g, '')); setRetroactiveError(undefined) }} className={inputClass + ' tabular-nums'} />}
        </Field>
        {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar prazos</button> : null}
      </fieldset>
    </FormSection>
  )
}
