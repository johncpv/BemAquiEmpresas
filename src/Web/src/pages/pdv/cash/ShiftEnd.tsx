import { useState } from 'react'
import { FloorButton, FloorState } from '@/components/shopfloor/kit'
import { type AbandonedShift, abandonedMessage, type CashCountLine, type CashOperator, endShiftBySupervisor } from '@/pdv/cash/cash-session'
import type { CatalogPaymentMethod } from '@/pdv/local-store/catalog-types'
import type { LocalStore } from '@/pdv/local-store/local-store'
import { type Cents, formatCents } from '@/pdv/money'
import { ReasonPicker, type SupervisorApi, type SupervisorApproval, SupervisorDialog } from '@/pages/pdv/sale/supervisor'
import { CashCountScreen } from './CashCountScreen'

export const END_SHIFT = 'Encerrar turno com o supervisor'
export const END_NEEDS_NETWORK = 'Encerrar o turno de outro operador precisa de internet: o PIN do supervisor é conferido no servidor.'

type Step = 'reason' | 'count' | 'pin'
const countedTotal = (lines: readonly CashCountLine[]): Cents => lines.reduce((sum, l) => sum + l.countedCents, 0)

/**
 * "Encerrar turno com o supervisor" (PDV-18, ADR 0065): quem abriu o caixa foi embora sem fechar, ou o turno ficou num aparelho que foi trocado.
 * Três passos: o motivo; a contagem cega da gaveta, feita pelo supervisor (a tela não mostra esperado nem total de vendas); e o PIN do supervisor,
 * que assina a contagem. O servidor confere a aprovação (só este turno, uma vez), calcula a quebra e manda o fechamento para a conferência de outra pessoa.
 */
export function SupervisorShiftEnd({ store, shift, operator, methods, supervisor, online, onDone, onCancel }: {
  store: LocalStore
  shift: AbandonedShift
  operator: CashOperator
  methods: readonly CatalogPaymentMethod[]
  supervisor: SupervisorApi | null
  online: boolean
  onDone: (keptCents: Cents) => void
  onCancel: () => void
}) {
  const [step, setStep] = useState<Step>('reason')
  const [reason, setReason] = useState('')
  const [count, setCount] = useState<{ lines: CashCountLine[]; keptCents: Cents } | null>(null)
  const cashMethodIds = new Set(methods.filter((m) => m.kind === 'Cash').map((m) => m.id))

  if (!supervisor || supervisor.offline || !online) {
    return <FloorState title={END_NEEDS_NETWORK} message="Quando a conexão voltar, toque de novo em “Encerrar turno com o supervisor”."
      action={<FloorButton tone="secondary" onClick={onCancel}>Voltar</FloorButton>} />
  }

  const approved = async (approval: SupervisorApproval) => {
    if (!count) return
    await endShiftBySupervisor(store, {
      shift, operator, supervisorId: approval.supervisorId, approvalId: approval.approvalId, reason, lines: count.lines, keptCents: count.keptCents, cashMethodIds,
    })
    onDone(count.keptCents)
  }

  if (step === 'reason') {
    return (
      <section aria-label="Encerrar turno" className="mx-auto max-w-2xl space-y-4">
        <div>
          <h2 className="font-display text-[26px] font-bold">Encerrar o turno de {shift.operatorName}</h2>
          <p className="text-[18px] text-muted-foreground">
            Chame o supervisor. Ele conta o dinheiro da gaveta e os comprovantes, sem ver quanto deveria haver, e confirma com o PIN dele. O turno fica encerrado e você abre o seu caixa em seguida.
          </p>
        </div>
        <ReasonPicker action="CloseShift" value={reason} onChange={setReason} />
        <div className="flex gap-[16px]">
          <FloorButton tone="secondary" className="flex-1" onClick={onCancel}>Voltar</FloorButton>
          <FloorButton className="flex-1" disabled={reason.trim().length < 3} onClick={() => setStep('count')}>Continuar para a contagem</FloorButton>
        </div>
      </section>
    )
  }

  return (
    <>
      <CashCountScreen methods={methods} operatorName="Supervisor" defaultKeptCents={0} confirmVerb="Conferir com o PIN do supervisor"
        confirmImpact={<p>O supervisor confirma esta contagem com o PIN dele. Depois disso, o turno de {shift.operatorName} fica encerrado e a contagem não pode ser refeita aqui.</p>}
        onConfirm={async (lines, keptCents) => { setCount({ lines, keptCents }); setStep('pin') }} />
      <SupervisorDialog api={supervisor} online={online} onApproved={approved} onCancel={() => setStep('count')}
        request={step === 'pin' && count ? {
          action: 'CloseShift', title: `Encerrar o turno de ${shift.operatorName}`,
          summary: `${abandonedMessage(shift)} Total contado (dinheiro e comprovantes): ${formatCents(countedTotal(count.lines))}; fundo que fica: ${formatCents(count.keptCents)}.`,
          // A aprovação leva o total contado e o fundo que fica: o servidor só aceita a contagem que o supervisor confirmou.
          saleId: shift.id, lineId: null, beforeCents: countedTotal(count.lines), afterCents: count.keptCents, reason,
        } : null} />
    </>
  )
}
