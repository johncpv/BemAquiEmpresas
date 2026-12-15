import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { Link, useSearch } from '@tanstack/react-router'
import { getGetTenantParametersQueryKey, saveEmailDispatchLimit, savePayrollCharges, savePricingMode, useGetPositionsSummary, useGetTenantParameters } from '@/api/generated/bemaqui'
import { PricingMode, type TenantParametersDto } from '@/api/generated/model'
import { RecordHistory } from '@/components/history/RecordHistory'
import { FormLayout } from '@/components/layout/form-layout'
import { ToggleGroup } from '@/components/form/choice'
import { Field, FormGrid, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { PercentInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { PageHeading } from '@/shell/PageHeading'
import { useCan } from '@/pages/use-can'
import { AssetsParametersSection } from './AssetsParametersSection'
import { CommercialPricingSection } from './CommercialPricingSection'
import { SubscriptionUsageSection } from './SubscriptionUsageSection'
import { ConfigurationGateSection } from './ConfigurationGateSection'
import { DreParametersSection } from './DreParametersSection'
import { FinanceLimitsSection } from './FinanceLimitsSection'
import { HrParametersSection } from './HrParametersSection'
import { ProductionParametersSection } from './ProductionParametersSection'
import { PurchasingParametersSection } from './PurchasingParametersSection'
import { RevenueTargetsSection } from './RevenueTargetsSection'
import { SellWithoutStockSection } from './SellWithoutStockSection'
import { StageRiskSection } from './StageRiskSection'
import { StageSelfApprovalSection } from './StageSelfApprovalSection'
import { SalesOrderParametersSection } from './SalesOrderParametersSection'
import { COMMERCE_PROFILES } from '@/navigation/modules'
import { useHasProfile } from '@/navigation/navigation-context'
import { useCanSettings } from '../use-can-settings'
import { POLICY_PATH, usePricingState } from '@/pages/pricing/pricing'

// EXE-RH CA 5: a mesma dica para quem tem o RH completo e para quem tem só o cadastro de pessoas (perfil Serviços).
const CHARGES_DICA = 'Encargos sobre o salário usados no custo-hora dos cargos: salário × (1 + % de encargos) ÷ horas do mês. Valor sugerido. Confirme com a contadora.'
const MODES = [
  { value: PricingMode.Markup, label: 'Markup sobre o custo' },
  { value: PricingMode.Margin, label: 'Margem sobre o preço' },
]

/** Configurações → Parâmetros (CAD-06 CA 15 a 18, FIN-01, PRD-04, PAT-01b): encargos, precificação, limites do financeiro, a produção e o patrimônio. */
export function ParametersPage() {
  const query = useGetTenantParameters()
  const canEdit = useCanSettings('edit')
  const search = useSearch({ strict: false }) as Record<string, unknown>
  const commerce = useHasProfile(COMMERCE_PROFILES)
  const loaded = !!query.data
  // ?secao=rh (RH-02a CA 3): abre já na seção do módulo dono.
  useEffect(() => {
    if (!loaded || typeof search.secao !== 'string') return
    const t = setTimeout(() => document.getElementById('secao-' + String(search.secao))?.scrollIntoView({ block: 'start' }), 300)
    return () => clearTimeout(t)
  }, [loaded, search.secao])
  return (
    <>
      <PageHeading title="Configurações: Parâmetros" />
      {/* Rota form (ADR 0044): as seções na coluna de 896 px, alinhada ao título; cada seção salva o seu bloco. */}
      <FormLayout>
      {query.isPending ? <Skeleton className="h-96" /> : query.isError || !query.data ? <ErrorState onRetry={() => query.refetch()} /> : (
        <div className="space-y-5">
          <ChargesSection key={`c${query.data.payrollChargesPct}`} params={query.data} canEdit={canEdit} />
          <PricingSection key={`p${query.data.pricingMode}`} params={query.data} canEdit={canEdit} />
          <CommercialPricingSection canEdit={canEdit} />
          <SubscriptionUsageSection canEdit={canEdit} />
          <ConfigurationGateSection canEdit={canEdit} />
          <StageSelfApprovalSection />
          <StageRiskSection canEdit={canEdit} />
          <FinanceLimitsSection canEdit={canEdit} />
          <DreParametersSection canEdit={canEdit} />
          <RevenueTargetsSection canEdit={canEdit} />
          <ProductionParametersSection canEdit={canEdit} />
          <PurchasingParametersSection canEdit={canEdit} />
          <HrParametersSection canEdit={canEdit} />
          <div id="secao-patrimonio"><AssetsParametersSection canEdit={canEdit} /></div>
          <EmailDispatchSection key={`e${query.data.emailDispatchMaxPerUserDay}`} params={query.data} canEdit={canEdit} />
          {commerce ? <div id="secao-loja"><SellWithoutStockSection key={`s${String(query.data.sellWithoutStock)}`} params={query.data} canEdit={canEdit} /></div> : null}
          <div id="secao-pedidos"><SalesOrderParametersSection canEdit={canEdit} /></div>
        </div>
      )}
      </FormLayout>
    </>
  )
}

function useSaved() {
  const client = useQueryClient()
  return (saved: TenantParametersDto) => {
    client.setQueryData(getGetTenantParametersQueryKey(), saved)
    void client.invalidateQueries({ predicate: (q) => String(q.queryKey[0]).startsWith('/api/v1/audit/TenantSetting/') })
  }
}

function ChargesSection({ params, canEdit }: { params: TenantParametersDto; canEdit: boolean }) {
  const [value, setValue] = useState<string | null>(String(params.payrollChargesPct))
  const saved = useSaved()
  const pct = value === null ? NaN : Number(value)
  const error = value === null ? 'Informe o percentual.' : pct < 0 || pct > 200 ? 'Informe um percentual entre 0 e 200, com até 2 casas.' : undefined
  const dirty = pct !== params.payrollChargesPct
  // Com hr.view, o diálogo diz quantos cargos mudam (CAD-04a CA 7); sem, o texto genérico.
  const canHr = useCan('hr.view')
  const positions = useGetPositionsSummary({ query: { enabled: canHr } })
  const impact = canHr && typeof positions.data?.calculated === 'number' ? (positions.data.calculated === 1 ? '1 cargo será recalculado.' : positions.data.calculated + ' cargos serão recalculados.') : 'Os cargos com custo-hora calculado serão recalculados.'

  return (
    <FormSection title="Encargos" description="Usado no custo-hora dos cargos (RH) e no custo das ordens de serviço." grid="none">
      <div className="space-y-3">
      <FormGrid>
        <Field label="% de encargos estimados" required size="md" error={error} dica={CHARGES_DICA}>
          {(p) => <PercentInput {...p} value={value} onChange={setValue} disabled={!canEdit} />}
        </Field>
      </FormGrid>
      {canEdit ? (
        <div className="flex justify-end">
          <ConfirmDialog verb="Salvar % de encargos" done="% de encargos salvo" title="Salvar % de encargos?"
            description={impact}
            onConfirm={async () => saved(await savePayrollCharges({ pct }))}
            trigger={<button type="button" disabled={!dirty || !!error} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">Salvar % de encargos</button>} />
        </div>
      ) : null}
      {params.chargesSettingId ? <History id={params.chargesSettingId} /> : null}
      </div>
    </FormSection>
  )
}

function PricingSection({ params, canEdit }: { params: TenantParametersDto; canEdit: boolean }) {
  const [mode, setMode] = useState<PricingMode>(params.pricingMode)
  const saved = useSaved()
  // PRC-01: configurada a política de preço, o modo é dela (só leitura aqui); antes, quem tem pricing.edit vê a chamada para configurar.
  const pricing = usePricingState()
  if (pricing.configured) return <PricingMovedSection canView={pricing.canView} />
  return (
    <FormSection title="Precificação" description="Como o orçamento sugere o preço a partir do custo. O % padrão entra com o módulo Comercial." grid="none">
      <div className="space-y-3">
      {pricing.released && pricing.canEdit ? (
        <p className="rounded-md border border-info-soft bg-card px-3 py-2 text-sm">
          Quer impostos, comissão e despesas no preço? <Link to={POLICY_PATH} className="font-semibold text-primary underline">Configurar política de preço</Link>
        </p>
      ) : null}
      <div className="space-y-1">
        <p className="text-sm font-semibold">Modo de precificação</p>
        <ToggleGroup label="Modo de precificação" options={MODES} value={mode} onChange={setMode} disabled={!canEdit} />
      </div>
      {canEdit ? (
        <div className="flex justify-end">
          <ConfirmDialog verb="Salvar modo de precificação" done="Modo de precificação salvo" title="Salvar modo de precificação?"
            description="Os orçamentos novos passam a usar este modo. Os já emitidos não mudam."
            onConfirm={async () => saved(await savePricingMode({ mode }))}
            trigger={<button type="button" disabled={mode === params.pricingMode} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">Salvar modo de precificação</button>} />
        </div>
      ) : null}
      {params.pricingSettingId ? <History id={params.pricingSettingId} /> : null}
      </div>
    </FormSection>
  )
}

/** PRC-01 CA 10: depois de configurada, o modo e o % padrão moram na Política de preço. */
function PricingMovedSection({ canView }: { canView: boolean }) {
  return (
    <FormSection title="Precificação" description="O modo e o % padrão do orçamento agora vêm da Política de preço." grid="none">
      <p className="text-sm">
        Agora em Precificação → Política de preço.{' '}
        {canView ? <Link to={POLICY_PATH} className="font-semibold text-primary underline">Abrir a política</Link> : 'Peça a quem tem acesso à Precificação.'}
      </p>
    </FormSection>
  )
}

const DISPATCH_DICA = 'Quantos orçamentos e pedidos de compra cada usuário pode mandar por e-mail por dia, somados. A empresa tem também o teto de 50 por dia. Passou do limite, o usuário baixa o PDF e manda por fora.'

/** Envios por e-mail (CMP-03b CA 5, email.dispatch_max_per_user_day): por usuário por dia, de 1 a 50 (padrão 20). */
function EmailDispatchSection({ params, canEdit }: { params: TenantParametersDto; canEdit: boolean }) {
  const current = params.emailDispatchMaxPerUserDay ?? 20
  const [value, setValue] = useState(String(current))
  const saved = useSaved()
  const max = Number(value)
  const error = value.trim() === '' || !Number.isInteger(max) || max < 1 || max > 50 ? 'Informe de 1 a 50 envios por dia.' : undefined
  return (
    <FormSection title="Envios por e-mail" description="Limite diário de envios de orçamento e de pedido de compra por e-mail. O total da empresa é 50 por dia." grid="none">
      <div className="space-y-3">
      <FormGrid>
        <Field label="Envios por usuário por dia" required size="md" error={error} dica={DISPATCH_DICA}>
          {(p) => <input {...p} inputMode="numeric" value={value} onChange={(e) => setValue(e.target.value.replace(/[^0-9]/g, ''))} disabled={!canEdit} className={inputClass + ' tabular-nums'} />}
        </Field>
      </FormGrid>
      {canEdit ? (
        <div className="flex justify-end">
          <ConfirmDialog verb="Salvar limite de envios" done="Limite de envios salvo" title="Salvar limite de envios?"
            description={`Cada usuário poderá mandar até ${max} orçamentos e pedidos por e-mail por dia, somados. Vale a partir de agora.`}
            onConfirm={async () => saved(await saveEmailDispatchLimit({ maxPerUserDay: max }))}
            trigger={<button type="button" disabled={max === current || !!error} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">Salvar limite de envios</button>} />
        </div>
      ) : null}
      {params.emailDispatchSettingId ? <History id={params.emailDispatchSettingId} /> : null}
      </div>
    </FormSection>
  )
}

function History({ id }: { id: string }) {
  return (
    <details className="rounded-md border border-border bg-card px-3 py-2 text-sm">
      <summary className="cursor-pointer font-semibold">Histórico de alterações</summary>
      <div className="mt-3"><RecordHistory entity="TenantSetting" id={id} /></div>
    </details>
  )
}
