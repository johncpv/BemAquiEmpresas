import { useNavigate } from '@tanstack/react-router'
import { useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { acceptPartnerClosing, getListPartnerClosingsQueryKey, rejectPartnerClosing } from '@/api/generated/bemaqui'
import type { PartnerClosingDetail } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { NextSteps } from '@/components/ui/next-steps'
import { Dica } from '@/help/Dica'
import { formatDateTime } from '@/lib/format'
import { useCan } from '@/pages/use-can'
import { competenceLabel, DICAS, type InactiveContract, inactiveContractsOf, inactiveLabel } from './partner-closings'

const MAX_REASON = 500

/**
 * Decisão do fechamento (INT-09b): "Aceitar fechamento" e "Recusar" para quem tem finance.approve, enquanto aguarda aceite; depois, quem decidiu e quando (ou "Aceito
 * automaticamente"), o motivo da recusa e o próximo passo (DRE e resultado do contrato). O aceite confirma o resultado mostrado e, com contrato que ficou inativo depois do
 * envio, a confirmação explícita (decisão pendente de confirmação do PO).
 */
export function ClosingDecision({ closing, onReload }: { closing: PartnerClosingDetail; onReload: () => Promise<unknown> }) {
  const s = closing.summary
  const canApprove = useCan('finance.approve')
  const [dismissed, setDismissed] = useState(false)
  const navigate = useNavigate()
  const decision = closing.decision

  if (s.status !== 'AwaitingAcceptance') {
    if (!decision) return null
    const firstContract = closing.contracts[0]
    const steps = s.status === 'Accepted' && !dismissed
      ? [
          { label: 'Ver no DRE', onSelect: () => void navigate({ to: '/app/financeiro/dre' as never }) },
          ...(firstContract
            ? [{ label: closing.contracts.length > 1 ? `Ver resultado do contrato ${firstContract.contractNumber}` : 'Ver resultado do contrato',
                onSelect: () => void navigate({ to: '/app/contratos/$id' as never, params: { id: firstContract.contractId } as never, search: { aba: 'resultado' } as never }) }]
            : []),
        ]
      : []
    return (
      <section aria-label="Decisão" className="space-y-3">
        <div className="rounded-md border border-border bg-card p-4 text-sm">
          {s.status === 'Accepted' ? (
            <p>
              {decision.autoAccepted ? 'Aceito automaticamente' : `Aceito por ${decision.decidedByName ?? 'um usuário'}`} em {formatDateTime(decision.decidedAt)}.{' '}
              {decision.entries} lançamento(s) na competência {competenceLabel(s.competence)}. O mês está travado para o aplicativo.
              {decision.inactiveContractsConfirmed ? ' Inclui contrato que ficou inativo depois do envio, com a confirmação de quem aceitou.' : ''}
            </p>
          ) : (
            <p>
              Recusado por {decision.decidedByName ?? 'um usuário'} em {formatDateTime(decision.decidedAt)}.
              <span className="mt-1 block">Motivo: {decision.rejectionReason}</span>
              <span className="mt-1 block text-xs text-muted-foreground">O aplicativo recebeu o motivo e pode mandar outro fechamento desta competência.</span>
            </p>
          )}
        </div>
        {steps.length > 0 ? <NextSteps steps={steps} onDismiss={() => setDismissed(true)} /> : null}
      </section>
    )
  }

  if (!canApprove) {
    return <p role="note" className="text-sm text-muted-foreground">Quem tem a permissão de aprovar no Financeiro aceita ou recusa este fechamento.</p>
  }

  return (
    <section aria-label="Decisão" className="flex flex-wrap items-center gap-2">
      <AcceptDialog closing={closing} onReload={onReload} />
      <RejectDialog closing={closing} onReload={onReload} />
      <Dica nome="Aceitar fechamento" texto={DICAS.aceite} />
    </section>
  )
}

function AcceptDialog({ closing, onReload }: { closing: PartnerClosingDetail; onReload: () => Promise<unknown> }) {
  const s = closing.summary
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const [confirmInactive, setConfirmInactive] = useState(false)
  const [late, setLate] = useState<InactiveContract[]>([])
  const checkId = useId()
  const inactive = mergeInactive(closing.inactiveContracts ?? [], late)

  const accept = async () => {
    try {
      await acceptPartnerClosing(s.id, { result: s.result, confirmInactiveContracts: confirmInactive }, idempotency.options)
    } catch (e) {
      if (e instanceof ApiError && e.code === 'closing_contracts_inactive') setLate(inactiveContractsOf(e.data))
      throw e
    } finally {
      idempotency.renew()
    }

    await Promise.all([onReload(), client.invalidateQueries({ queryKey: getListPartnerClosingsQueryKey() })])
  }

  return (
    <ConfirmDialog size="lg" verb="Aceitar" done="Fechamento aceito" title={`Aceitar o fechamento ${competenceLabel(s.competence)} de ${s.appName}?`}
      description="O resultado de cada contrato entra no DRE e no resultado do contrato, na competência, e o mês trava para o aplicativo. Não há reabrir: a correção é por ajuste no próximo fechamento."
      onOpen={() => { setConfirmInactive(false); setLate([]) }} onReload={onReload}
      preconditions={inactive.length > 0 ? [{ ok: confirmInactive, text: 'Confirme o lançamento nos contratos que não estão mais ativos.' }] : []}
      impact={(
        <dl className="grid grid-cols-2 gap-2 text-sm sm:grid-cols-3">
          <Line label="Receita" value={s.revenue} />
          <Line label="Deduções" value={-s.taxDeductions} />
          <Line label="Repasses" value={-s.passThroughCosts} />
          <Line label="Taxas" value={-s.fees} />
          <Line label="Ajustes" value={s.adjustments} />
          <Line label="Resultado" value={s.result} strong />
          {closing.customerAdvances && closing.customerAdvances.consumed > 0 ? <Line label="Baixa de adiantamentos" value={-closing.customerAdvances.consumed} /> : null}
        </dl>
      )}
      trigger={<button type="button" className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Aceitar fechamento</button>}
      onConfirm={accept}>
      {closing.warnings.length > 0 ? (
        <p role="note" className="text-sm text-warn-ink">{closing.warnings.length === 1 ? 'Há 1 aviso' : `Há ${closing.warnings.length} avisos`} nas conferências. Confira antes de aceitar.</p>
      ) : null}
      {inactive.length > 0 ? (
        <div className="rounded-md border border-warn-soft bg-warn-soft px-3 py-2 text-sm text-warn-ink">
          <p className="font-semibold">Contratos que não estão mais ativos</p>
          <ul className="mt-1 list-disc pl-5">
            {inactive.map((c) => <li key={c.contractExternalId}>{c.number || c.contractExternalId}: {inactiveLabel(c.status)}</li>)}
          </ul>
          <label htmlFor={checkId} className="mt-2 flex items-start gap-2">
            <input id={checkId} type="checkbox" checked={confirmInactive} onChange={(e) => setConfirmInactive(e.target.checked)} className="mt-0.5 size-4 accent-primary" />
            <span>Confirmo o lançamento nos contratos inativos.</span>
          </label>
        </div>
      ) : null}
    </ConfirmDialog>
  )
}

function RejectDialog({ closing, onReload }: { closing: PartnerClosingDetail; onReload: () => Promise<unknown> }) {
  const s = closing.summary
  const client = useQueryClient()
  const idempotency = useIdempotencyKey()
  const [reason, setReason] = useState('')
  const id = useId()

  const reject = async () => {
    try {
      await rejectPartnerClosing(s.id, { reason }, idempotency.options)
    } finally {
      idempotency.renew()
    }

    await Promise.all([onReload(), client.invalidateQueries({ queryKey: getListPartnerClosingsQueryKey() })])
  }

  return (
    <ConfirmDialog verb="Recusar" done="Fechamento recusado" title={`Recusar o fechamento ${competenceLabel(s.competence)}?`}
      description={DICAS.recusa} onOpen={() => setReason('')} onReload={onReload}
      preconditions={[{ ok: reason.trim().length > 0, text: 'Escreva o motivo da recusa.' }]}
      trigger={<button type="button" className="rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold text-foreground">Recusar</button>}
      onConfirm={reject}>
      <label htmlFor={id} className="block text-sm font-medium">Motivo (vai para o aplicativo)</label>
      <textarea id={id} value={reason} maxLength={MAX_REASON} rows={3} onChange={(e) => setReason(e.target.value)} className={inputClass}
        placeholder="Ex.: a receita do contrato CTR-0001 não bate com o extrato do mês." />
      <p className="text-xs text-muted-foreground">Sem nome, CPF, e-mail ou telefone. Até {MAX_REASON} caracteres.</p>
    </ConfirmDialog>
  )
}

function Line({ label, value, strong = false }: { label: string; value: number; strong?: boolean }) {
  return (
    <div>
      <dt className="text-xs text-muted-foreground">{label}</dt>
      <dd className={strong ? 'font-semibold' : undefined}><Money value={value} highlightNegative /></dd>
    </div>
  )
}

function mergeInactive(fromDetail: InactiveContract[], late: InactiveContract[]): InactiveContract[] {
  const all = new Map<string, InactiveContract>()
  for (const c of [...fromDetail, ...late]) all.set(c.contractExternalId, c)
  return [...all.values()]
}
