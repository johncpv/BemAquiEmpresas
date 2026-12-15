import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import { approveQuote, useGetQuoteApproval, useGetQuoteApprovalCosts } from '@/api/generated/bemaqui'
import type { ApprovalResult, QuoteDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { DateInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { StatusChip } from '@/components/ui/status-chip'
import { Tag } from '@/components/ui/tag'
import { Dica } from '@/help/Dica'
import { useCan } from '@/pages/use-can'
import { CONTRACT_DICAS } from '../contracts/contracts'
import { type OnboardingDraft, onboardingBody } from './onboarding'
import { OnboardingFields } from './OnboardingFields'
import { formatDate } from '@/lib/format'
import { today } from '../finance/receivables/receivables'

const pct = (v: number) => v.toLocaleString('pt-BR', { maximumFractionDigits: 4 })

/**
 * "Aprovar e gerar contrato" (COM-04a CA 1 a 3, 11): pré-condições com o caminho para corrigir, o que vai ser criado,
 * data de assinatura e conta de receita; destaques de preço só para quem vê custo. Não bloqueia pela margem.
 */
export function ApproveDialog({ quote, open, onOpenChange, onApproved }: { quote: QuoteDetail; open?: boolean; onOpenChange?: (open: boolean) => void; onApproved: (result: ApprovalResult) => void }) {
  const navigate = useNavigate()
  const canCost = useCan('quotes.view_cost')
  const [shown, setShown] = useState(open ?? false)
  const isOpen = open ?? shown
  const preview = useGetQuoteApproval(quote.id, { query: { enabled: isOpen } })
  const costs = useGetQuoteApprovalCosts(quote.id, { query: { enabled: isOpen && canCost } })
  const [signedAt, setSignedAt] = useState(today())
  const [account, setAccount] = useState('')
  const [onboarding, setOnboarding] = useState<OnboardingDraft>({ enabled: false, milestones: {} })
  const idempotency = useIdempotencyKey()
  // EXE-01b CA 15: o 422 de marco inválido para serviço (EXE-01a CA 27) abre a aba Condições com o marco em destaque.
  const [badMilestone, setBadMilestone] = useState<number | null>(null)
  const p = preview.data
  const revenueAccountId = account || p?.suggestedRevenueAccountId || ''
  const fix = (tab: string | null | undefined) => tab ? { label: 'Corrigir', onSelect: () => { setOpen(false); void navigate({ to: '/app/orcamentos/$id', params: { id: quote.id }, search: { aba: tab } } as never) } } : undefined
  const setOpen = (v: boolean) => { setShown(v); onOpenChange?.(v) }
  const preconditions = p
    ? [
        ...p.preconditions.map((c) => ({ ok: c.ok, text: c.text, fix: fix(c.fixTab) })),
        { ok: !!signedAt && signedAt <= today(), text: 'A data de assinatura não pode ser no futuro.' },
        { ok: !!revenueAccountId, text: 'Escolha a conta de receita das parcelas.' },
      ]
    : [{ ok: false, text: preview.isError ? 'Não foi possível carregar as pré-condições. Feche e abra de novo.' : 'Conferindo as pré-condições…' }]
  const promised = p?.deliveryDays && signedAt ? addDays(signedAt, p.deliveryDays) : null
  // REC-01a CA 6: só com planos de assinatura, nasce o contrato com as assinaturas e nenhum projeto.
  const plansOnly = p ? !p.createsProject : false

  return (
    <ConfirmDialog size="lg" open={isOpen} onOpenChange={setOpen} verb="Aprovar e gerar contrato" done={plansOnly ? 'Aprovado: contrato e assinatura criados.' : 'Aprovado: contrato e projeto criados. Gerando as parcelas…'}
      title={`Aprovar ${quote.number}${quote.revision > 0 ? ` rev. ${quote.revision}` : ''} e gerar o contrato?`}
      description={plansOnly ? 'O orçamento vira contrato congelado com a assinatura de cada plano. Sem projeto e sem marcos.' : 'O orçamento vira contrato congelado e nasce o projeto com os itens e o orçado por natureza. O financeiro gera as parcelas a receber pelos marcos.'}
      preconditions={preconditions}
      onOpen={() => { setSignedAt(today()); setAccount(''); setOnboarding({ enabled: false, milestones: {} }) }}
      impact={p ? (
        <div aria-live="polite" className="space-y-1 text-sm">
          {plansOnly ? <p>Contrato sem projeto</p> : (
            <>
              <p>Contrato de <Money value={p.totalValue} className="font-semibold" /> · projeto "{p.projectName}" com {p.items} {p.items === 1 ? 'item' : 'itens'}</p>
              <p>Data prometida: {promised ? formatDate(promised) : 'sem prazo de entrega no orçamento'}</p>
            </>
          )}
          {(p.subscriptions ?? []).map((s) => <p key={s.planName}>Assinatura "{s.planName}": {s.summary}</p>)}
          <ul className="list-disc pl-5">
            {p.milestones.map((m) => <li key={m.description + m.when}>{m.description}: {pct(m.percent)}% · <Money value={m.amount} /> {m.when}</li>)}
          </ul>
        </div>
      ) : null}
      onConfirm={async () => {
        let result: ApprovalResult
        try {
          result = await approveQuote(quote.id, { signedAt, revenueAccountId, version: quote.version, ...onboardingBody(onboarding) }, idempotency.options)
        } catch (e) {
          setBadMilestone(e instanceof ApiError && (e.code === 'milestone_trigger_not_allowed' || e.code === 'milestone_stage_missing') && typeof e.data.milestoneIndex === 'number' ? e.data.milestoneIndex : null)
          throw e
        }
        idempotency.renew()
        onApproved(result)
      }}
      recovery={{ verb: 'Abrir as condições', when: (code) => code === 'milestone_trigger_not_allowed' || code === 'milestone_stage_missing', onSelect: async () => { await navigate({ to: '/app/orcamentos/$id', params: { id: quote.id }, search: { aba: 'condicoes', ...(badMilestone !== null ? { marco: badMilestone + 1 } : {}) } } as never) } }}
      trigger={open === undefined ? <button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Aprovar e gerar contrato</button> : undefined}>
      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <label className="space-y-1 text-sm font-medium"><span className="inline-flex items-center">Data de assinatura<Dica nome="Data de assinatura" texto={CONTRACT_DICAS.assinatura} /></span>
          <DateInput value={signedAt} onChange={setSignedAt} />
        </label>
        <label className="space-y-1 text-sm font-medium"><span className="inline-flex items-center">Conta de receita das parcelas<Dica nome="Conta de receita das parcelas" texto={CONTRACT_DICAS.receita} /></span>
          <select value={revenueAccountId} onChange={(e) => setAccount(e.target.value)} className={inputClass}>
            {(p?.revenueAccounts ?? []).map((a) => <option key={a.id} value={a.id}>{a.label}</option>)}
          </select>
        </label>
      </div>
      {p ? <OnboardingFields preview={p} signedAt={signedAt} value={onboarding} onChange={setOnboarding} /> : null}
      {canCost && costs.data ? (
        <div className="mt-3 space-y-1 text-sm" aria-label="Atenção ao preço">
          <p>Margem do orçamento: <b className={(costs.data.marginPct ?? 0) < 0 ? 'text-crit-ink tabular-nums' : 'tabular-nums'}>{costs.data.marginPct === null || costs.data.marginPct === undefined ? '—' : `${pct(costs.data.marginPct)}%`}</b></p>
          {costs.data.alerts.map((a) => (
            <p key={a.sequence} className="flex flex-wrap items-center gap-2">{a.sequence}. {a.description}
              {a.belowCost ? <StatusChip tone="crit">Preço abaixo do custo</StatusChip> : null}
              {a.priceOverridden ? <Tag>Digitado à mão</Tag> : null}
            </p>
          ))}
        </div>
      ) : null}
    </ConfirmDialog>
  )
}

function addDays(iso: string, days: number) {
  const d = new Date(iso + 'T00:00:00Z')
  d.setUTCDate(d.getUTCDate() + days)
  return d.toISOString().slice(0, 10)
}
