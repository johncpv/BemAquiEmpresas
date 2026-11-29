import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import {
  getGetMyPermissionsQueryKey, getGetPricingPolicyQueryKey, getListPricingCategoryRulesQueryKey, previewPricingPolicy, removePricingCategoryRule,
  savePricingCategoryRule, savePricingPolicy, useGetPricingPolicy, useListPricingCategories, useListPricingCategoryRules,
} from '@/api/generated/bemaqui'
import type { PricingCategoryRuleView, PricingExample, PricingPolicyView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { RecordHistory } from '@/components/history/RecordHistory'
import { ToggleGroup } from '@/components/form/choice'
import { Field, FormError, FormGrid, FormSection } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { PercentInput } from '@/components/form/inputs'
import { FormLayout } from '@/components/layout/form-layout'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { formatMoney } from '@/lib/format'
import { PageHeading } from '@/shell/PageHeading'
import { type PolicyDraft, draftOf, firstConfigurationNote, formatPct, inputOf, usePricingState, variableOf } from './pricing'

const COST_BASIS = [
  { value: 'AverageCost', label: 'Custo médio do estoque' },
  { value: 'LastPurchase', label: 'Última compra' },
  { value: 'Manual', label: 'Manual (na ficha do item)' },
] as const
const MODES = [
  { value: 'Markup', label: 'Markup sobre o custo' },
  { value: 'Margin', label: 'Margem sobre o preço' },
] as const
const ROUNDINGS = [
  { value: 'Cent', label: 'Centavo (sem arredondar)' },
  { value: 'Up010', label: 'Para cima em R$ 0,10' },
  { value: 'Up050', label: 'Para cima em R$ 0,50' },
  { value: 'Up100', label: 'Para cima em R$ 1,00' },
  { value: 'End90', label: 'Terminar em ,90' },
  { value: 'End99', label: 'Terminar em ,99' },
] as const

const DICA_BASIS = 'De onde vem o custo de cada item para formar o preço. Custo médio é o que o estoque mantém a cada entrada; última compra é o preço do pedido de compra mais recente; manual é o valor digitado na ficha do item.'
const DICA_INSIDE = 'Impostos, comissão e despesas são percentuais sobre o PREÇO, não sobre o custo ("por dentro"). O sistema divide o custo pelo que sobra (markup divisor), para o preço pagar essas despesas e ainda deixar a margem. Com tudo em 0%, o preço é o mesmo de hoje.'
const DICA_MIN = 'O menor preço aceito: o que deixa exatamente esta margem de contribuição depois das despesas. Vazio = sem preço mínimo. Por enquanto só aparece no exemplo; o bloqueio de venda abaixo dele chega depois.'
const DICA_ALERT = 'Quando o custo de um item mudar e o preço sugerido variar mais que este percentual, o item entra na lista "Preços a revisar". O preço da tabela nunca muda sozinho.'

const label = (options: readonly { value: string; label: string }[], value?: string | null) => options.find((o) => o.value === value)?.label ?? '—'

/** Precificação → Política de preço (PRC-01 CA 7 a 15): a política e as exceções por categoria do Estoque. */
export function PricingPolicyPage() {
  const query = useGetPricingPolicy()
  return (
    <>
      <PageHeading title="Precificação: Política de preço" description="Como a empresa forma o preço sugerido a partir do custo: uma regra só para o orçamento, o catálogo e as tabelas." />
      {query.isPending ? <Skeleton className="h-96" /> : query.isError || !query.data ? (
        <ErrorState message="A política de preço não carregou. Verifique a conexão e tente de novo." onRetry={() => void query.refetch()} />
      ) : (
        <PolicyScreen key={`${String(query.data.version)}-${String(query.data.configured)}`} view={query.data} />
      )}
    </>
  )
}

function PolicyScreen({ view }: { view: PricingPolicyView }) {
  const { canEdit } = usePricingState()
  const client = useQueryClient()
  const [draft, setDraft] = useState<PolicyDraft>(() => draftOf(view))
  const [example, setExample] = useState<PricingExample>(view.example)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [note, setNote] = useState<string | null>(null)
  const dirty = JSON.stringify(draft) !== JSON.stringify(draftOf(view))
  const set = (patch: Partial<PolicyDraft>) => setDraft((d) => ({ ...d, ...patch }))

  // Exemplo vivo (CA 7): o mesmo motor do servidor, 300 ms depois da última tecla.
  useEffect(() => {
    if (!dirty) return
    const timer = setTimeout(() => {
      previewPricingPolicy(inputOf(draft)).then((e) => { setExample(e); setErrors({}) }).catch((e: unknown) => {
        if (e instanceof ApiError) setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0]])))
      })
    }, 300)
    return () => clearTimeout(timer)
  }, [draft, dirty])

  const save = async () => {
    try {
      const saved = await savePricingPolicy(inputOf(draft, view.version))
      client.setQueryData(getGetPricingPolicyQueryKey(), saved.policy)
      void client.invalidateQueries({ queryKey: getListPricingCategoryRulesQueryKey() })
      if (saved.firstConfiguration) {
        // Sai do "aguardando configuração": o menu passa a mostrar a Precificação.
        void client.invalidateQueries({ queryKey: getGetMyPermissionsQueryKey() })
        setNote(firstConfigurationNote(saved.copiedRules, saved.unmatchedCatalogCategories))
      }
      setErrors({})
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fields).length > 0) setErrors(Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0]])))
      throw e
    }
  }

  const verb = view.configured ? 'Salvar política' : 'Configurar política'
  const aside = <ExampleCard example={dirty ? example : view.example} variable={variableOf(draft)} mode={draft.mode} />

  return (
    <FormLayout aside={aside} asideLabel="Exemplo com a política">
      <div className="space-y-5">
        {!view.configured ? (
          <p role="status" className="rounded-md border border-info-soft bg-card px-3 py-2 text-sm">
            A política ainda não foi configurada: os valores abaixo são os de hoje (modo e % padrão de Parâmetros, despesas em 0%). Nada muda até alguém clicar em <strong>Configurar política</strong>.
          </p>
        ) : null}
        {note ? <p role="status" className="rounded-md border border-ok-soft bg-card px-3 py-2 text-sm">{note}</p> : null}
        <FormSection title="Política" description="Vale para todo item, menos as categorias com exceção." grid="none">
          <fieldset disabled={!canEdit} className="space-y-4">
            <FormError message={errors.mode} />
            <FormGrid>
              <Field label="Base de custo" size="lg" dica={DICA_BASIS}>
                {(p) => (
                  <select {...p} value={draft.costBasis} onChange={(e) => set({ costBasis: e.target.value as PolicyDraft['costBasis'] })} className={inputClass}>
                    {COST_BASIS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                  </select>
                )}
              </Field>
              <Field label="Arredondamento" size="lg">
                {(p) => (
                  <select {...p} value={draft.rounding ?? ""} onChange={(e) => set({ rounding: e.target.value as PolicyDraft['rounding'] })} className={inputClass}>
                    {ROUNDINGS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
                  </select>
                )}
              </Field>
            </FormGrid>
            <div className="space-y-1">
              <p className="text-sm font-semibold">Modo</p>
              <ToggleGroup label="Modo" options={[...MODES]} value={draft.mode} onChange={(mode) => set({ mode })} disabled={!canEdit} />
            </div>
            <FormGrid>
              <Field label={draft.mode === 'Margin' ? '% padrão de margem' : '% padrão de markup'} size="md" error={errors.defaultPct}
                hint={draft.mode === 'Margin' ? 'Margem de contribuição desejada, sobre o preço.' : 'Sobre o custo.'}>
                {(p) => <PercentInput {...p} scale={4} value={draft.defaultPct} onChange={(v) => set({ defaultPct: v })} />}
              </Field>
              <Field label="Margem mínima" size="md" error={errors.minMarginPct} dica={DICA_MIN} hint="Vazio: sem preço mínimo.">
                {(p) => <PercentInput {...p} scale={4} value={draft.minMarginPct} onChange={(v) => set({ minMarginPct: v })} />}
              </Field>
            </FormGrid>
          </fieldset>
        </FormSection>
        <FormSection title="Despesas no preço (por dentro)" description="Percentuais sobre o preço de venda. Estimativa: o imposto real continua no Fiscal." grid="none">
          <fieldset disabled={!canEdit} className="space-y-4">
            <FormGrid>
              <Field label="Impostos sobre a venda" size="md" error={errors.taxPct} dica={DICA_INSIDE} hint="Ex.: alíquota efetiva do Simples. A confirmar com a contadora.">
                {(p) => <PercentInput {...p} scale={4} value={draft.taxPct} onChange={(v) => set({ taxPct: v })} />}
              </Field>
              <Field label="Comissão" size="md" error={errors.commissionPct}>
                {(p) => <PercentInput {...p} scale={4} value={draft.commissionPct} onChange={(v) => set({ commissionPct: v })} />}
              </Field>
              <Field label="Despesas variáveis" size="md" error={errors.expensesPct} hint="Cartão, frete grátis e outras que crescem com a venda.">
                {(p) => <PercentInput {...p} scale={4} value={draft.expensesPct} onChange={(v) => set({ expensesPct: v })} />}
              </Field>
              <Field label="Aviso de custo" size="md" error={errors.costAlertPct} dica={DICA_ALERT}>
                {(p) => <PercentInput {...p} value={draft.costAlertPct} onChange={(v) => set({ costAlertPct: v })} />}
              </Field>
            </FormGrid>
          </fieldset>
        </FormSection>
        {canEdit ? (
          <div className="flex justify-end">
            <ConfirmDialog verb={verb} done={view.configured ? 'Política salva' : 'Política configurada'} title={`${verb}?`}
              description={view.configured
                ? 'Os próximos preços sugeridos usam a política nova. Orçamentos e documentos já feitos não mudam.'
                : 'A Precificação passa a aparecer no menu, o modo e o % padrão do orçamento passam a vir daqui e a margem por categoria do Catálogo vira exceção desta política.'}
              onConfirm={save}
              trigger={<button type="button" disabled={view.configured && !dirty} className="min-h-11 rounded-md bg-primary px-4 py-2 text-sm font-semibold text-primary-foreground disabled:opacity-60">{verb}</button>} />
          </div>
        ) : null}
        {view.configured && view.id ? (
          <details className="rounded-md border border-border bg-card px-3 py-2 text-sm">
            <summary className="cursor-pointer font-semibold">Histórico de alterações</summary>
            <div className="mt-3"><RecordHistory entity="PricingPolicy" id={view.id} /></div>
          </details>
        ) : null}
        {view.configured ? <CategoryRules policy={view} /> : null}
      </div>
    </FormLayout>
  )
}

function ExampleCard({ example, variable, mode }: { example: PricingExample; variable: number; mode: PolicyDraft['mode'] }) {
  return (
    <section aria-live="polite" className="space-y-2 rounded-md border border-border bg-card p-4">
      <h2 className="font-display text-sm font-bold">Exemplo</h2>
      <dl className="grid grid-cols-[1fr_auto] gap-x-3 gap-y-1 text-sm tabular-nums">
        <dt className="text-muted-foreground">Custo</dt><dd className="text-right">{formatMoney(example.cost)}</dd>
        <dt className="text-muted-foreground">Despesas por dentro</dt><dd className="text-right">{formatPct(variable)}</dd>
        <dt className="font-semibold">Preço sugerido</dt>
        <dd className="text-right font-display text-lg font-bold">{example.suggestedPrice == null ? '—' : formatMoney(example.suggestedPrice)}</dd>
        <dt className="text-muted-foreground">Margem de contribuição</dt><dd className="text-right">{formatPct(example.contributionMarginPct)}</dd>
        <dt className="text-muted-foreground">Preço mínimo</dt><dd className="text-right">{example.minimumPrice == null ? 'Sem mínimo' : formatMoney(example.minimumPrice)}</dd>
      </dl>
      <p className="text-xs text-muted-foreground">
        {example.suggestedPrice == null ? 'Não existe preço com essa soma de percentuais.' : mode === 'Margin' ? 'Custo ÷ (1 − despesas − margem).' : 'Custo × (1 + markup) ÷ (1 − despesas).'}
      </p>
    </section>
  )
}

/** Exceções por categoria do Estoque (CA 11 a 13): lista em cartões (cabe em 400 px) e o painel de edição. */
function CategoryRules({ policy }: { policy: PricingPolicyView }) {
  const query = useListPricingCategoryRules()
  const { canEdit } = usePricingState()
  const [editing, setEditing] = useState<PricingCategoryRuleView | 'new' | null>(null)
  const client = useQueryClient()
  const reload = () => void client.invalidateQueries({ queryKey: getListPricingCategoryRulesQueryKey() })
  const add = canEdit ? <button type="button" onClick={() => setEditing('new')} className="min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Adicionar exceção</button> : null

  return (
    <FormSection title="Exceções por categoria do Estoque" description="Uma categoria pode ter base de custo, % e despesas próprias. Campo vazio segue a política." grid="none">
      {query.isPending ? <Skeleton className="h-32" /> : query.isError ? (
        <ErrorState message="As exceções não carregaram." onRetry={() => void query.refetch()} />
      ) : query.data.length === 0 ? (
        <EmptyState title="Nenhuma exceção. Toda categoria usa a política." description="Crie uma exceção quando uma categoria tiver margem, imposto ou comissão diferentes." action={add} />
      ) : (
        <div className="space-y-3">
          {add ? <div className="flex justify-end">{add}</div> : null}
          <ul className="grid gap-3 md:grid-cols-2">
            {query.data.map((r) => (
              <li key={r.id}>
                <button type="button" onClick={() => setEditing(r)} className="w-full space-y-1 rounded-md border border-border bg-card p-3 text-left">
                  <span className="flex flex-wrap items-center gap-2">
                    <span className="font-semibold">{r.categoryName}</span>
                    {r.copiedFromCatalog ? <StatusChip tone="info">Copiada do Catálogo</StatusChip> : null}
                    {!r.categoryActive ? <StatusChip tone="warn">Categoria inativa</StatusChip> : null}
                  </span>
                  <span className="block text-sm tabular-nums text-muted-foreground">
                    {policy.mode === 'Margin' ? 'Margem' : 'Markup'} {formatPct(r.effective.pct)} · despesas {formatPct(r.effective.taxPct + r.effective.commissionPct + r.effective.expensesPct)}
                    {' · '}R$ 100,00 → {r.effective.example.suggestedPrice == null ? '—' : formatMoney(r.effective.example.suggestedPrice)}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
      {editing ? <RulePanel rule={editing === 'new' ? null : editing} policy={policy} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); reload() }} /> : null}
    </FormSection>
  )
}

interface RuleDraft { categoryId: string; costBasis: string; pct: string | null; taxPct: string | null; commissionPct: string | null; expensesPct: string | null; minMarginPct: string | null }

const t = (n: number | null | undefined) => (n === null || n === undefined ? null : String(n))
const n = (s: string | null) => (s === null || s.trim() === '' ? null : Number(s))

function RulePanel({ rule, policy, onClose, onSaved }: { rule: PricingCategoryRuleView | null; policy: PricingPolicyView; onClose: () => void; onSaved: () => void }) {
  const { canEdit } = usePricingState()
  const categories = useListPricingCategories()
  const initial: RuleDraft = {
    categoryId: rule?.categoryId ?? '', costBasis: rule?.costBasis ?? '', pct: t(rule?.pct), taxPct: t(rule?.taxPct), commissionPct: t(rule?.commissionPct),
    expensesPct: t(rule?.expensesPct), minMarginPct: t(rule?.minMarginPct),
  }
  const [draft, setDraft] = useState(initial)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const set = (patch: Partial<RuleDraft>) => setDraft((d) => ({ ...d, ...patch }))
  const inherit = (value: number | null | undefined) => `Vazio segue a política: ${formatPct(value)}`

  const save = async () => {
    if (!draft.categoryId) { setErrors({ categoryId: 'Escolha a categoria.' }); return false }
    try {
      await savePricingCategoryRule(draft.categoryId, {
        costBasis: draft.costBasis ? (draft.costBasis as PolicyDraft['costBasis']) : null, pct: n(draft.pct), taxPct: n(draft.taxPct), commissionPct: n(draft.commissionPct),
        expensesPct: n(draft.expensesPct), minMarginPct: n(draft.minMarginPct), version: rule?.version ?? null,
      })
      notifySuccess('Exceção salva')
      onSaved()
      return true
    } catch (e) {
      setErrors(e instanceof ApiError && Object.keys(e.fields).length > 0
        ? Object.fromEntries(Object.entries(e.fields).map(([k, v]) => [k, v[0]]))
        : { form: e instanceof ApiError ? e.message : 'Não foi possível salvar a exceção.' })
      return false
    }
  }

  const options = (categories.data ?? []).filter((c) => c.id === rule?.categoryId || (!c.hasRule && c.isActive))
  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={rule ? `Exceção: ${rule.categoryName}` : 'Nova exceção'} dirty={dirty && canEdit} onSave={save}
      footer={(
        <>
          {rule && canEdit ? (
            <span className="mr-auto">
              <ConfirmDialog verb="Remover exceção" done="Exceção removida" destructive title={`Remover a exceção de ${rule.categoryName}?`}
                description="A categoria volta a seguir a política. A exceção fica no histórico."
                onConfirm={async () => { await removePricingCategoryRule(rule.categoryId); onSaved() }}
                trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold text-crit-ink">Remover</button>} />
            </span>
          ) : null}
          <button type="button" onClick={onClose} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</button>
          {canEdit ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar exceção</button> : null}
        </>
      )}>
      <fieldset disabled={!canEdit} className="space-y-3">
        <FormError message={errors.form} />
        <FormGrid>
          <Field label="Categoria do Estoque" required size="lg" error={errors.categoryId}>
            {(p) => categories.isError ? <p className="text-sm text-crit-ink">As categorias não carregaram. Feche e abra de novo.</p> : (
              <select {...p} value={draft.categoryId} disabled={!!rule || categories.isPending} onChange={(e) => set({ categoryId: e.target.value })} className={inputClass}>
                <option value="">{categories.isPending ? 'Carregando…' : options.length === 0 ? 'Toda categoria já tem exceção' : 'Escolha'}</option>
                {options.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                {rule && !options.some((c) => c.id === rule.categoryId) ? <option value={rule.categoryId}>{rule.categoryName}</option> : null}
              </select>
            )}
          </Field>
          <Field label="Base de custo" size="lg" dica={DICA_BASIS} hint={`Vazio segue a política: ${label(COST_BASIS, policy.costBasis)}`}>
            {(p) => (
              <select {...p} value={draft.costBasis} onChange={(e) => set({ costBasis: e.target.value })} className={inputClass}>
                <option value="">Seguir a política</option>
                {COST_BASIS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
              </select>
            )}
          </Field>
          <Field label={policy.mode === 'Margin' ? 'Margem' : 'Markup'} size="md" error={errors.pct} hint={inherit(policy.defaultPct)}>
            {(p) => <PercentInput {...p} scale={4} value={draft.pct} onChange={(v) => set({ pct: v })} />}
          </Field>
          <Field label="Margem mínima" size="md" error={errors.minMarginPct} hint={inherit(policy.minMarginPct)}>
            {(p) => <PercentInput {...p} scale={4} value={draft.minMarginPct} onChange={(v) => set({ minMarginPct: v })} />}
          </Field>
          <Field label="Impostos" size="md" error={errors.taxPct} hint={inherit(policy.taxPct)}>
            {(p) => <PercentInput {...p} scale={4} value={draft.taxPct} onChange={(v) => set({ taxPct: v })} />}
          </Field>
          <Field label="Comissão" size="md" error={errors.commissionPct} hint={inherit(policy.commissionPct)}>
            {(p) => <PercentInput {...p} scale={4} value={draft.commissionPct} onChange={(v) => set({ commissionPct: v })} />}
          </Field>
          <Field label="Despesas variáveis" size="md" error={errors.expensesPct} hint={inherit(policy.expensesPct)}>
            {(p) => <PercentInput {...p} scale={4} value={draft.expensesPct} onChange={(v) => set({ expensesPct: v })} />}
          </Field>
        </FormGrid>
      </fieldset>
    </SidePanel>
  )
}
