/** Regras de tela do ciclo de vida da assinatura (REC-01e): ações que cabem, rascunho da troca de plano e textos das dicas. */

export const LIFECYCLE_DICAS = {
  avisoPrevio: 'Dias entre o pedido de cancelamento e o fim da cobrança. A última mensalidade cobrada é a do mês em que o aviso termina.',
  fidelidade: 'Período mínimo combinado. Cancelar antes do fim gera a multa de rescisão sobre os meses que faltam depois da última mensalidade cobrada.',
  multa: 'Multa = mensalidade vigente × meses de fidelidade que faltam × % do contrato, com 2 casas. Dispensar ou reduzir é de quem aprova assinaturas.',
  vigencia: 'O plano novo vale a partir do primeiro mês que ainda não tem título. Os títulos já gerados não mudam.',
  diferenca: 'Opcional: cobra num título à parte o aumento proporcional dos dias que faltam no mês corrente (e dos meses já titulados até a vigência). Queda de plano não gera crédito.',
  motivo: "Texto livre de até 200 caracteres que fica no histórico e na auditoria. Não registre dado pessoal (CPF, telefone, saúde): descreva só o motivo comercial.",
  atraso: 'Com a regra ligada, o sistema avisa quando uma mensalidade passa dos dias de atraso e sugere suspender. Nunca suspende sozinho.',
} as const

export interface LifecycleFlags {
  canSuspend: boolean
  canResume: boolean
  canChangePlan: boolean
  canCancel: boolean
  canUndoCancel: boolean
}

export interface LifecyclePermissions {
  edit: boolean
  approve: boolean
  cancel: boolean
}

export type LifecycleAction = 'changePlan' | 'suspend' | 'resume' | 'cancel' | 'undoCancel'

/** Ações que aparecem no cartão: o que o estado permite e o que a permissão do usuário cobre (o servidor confere de novo). */
export function lifecycleActions(flags: LifecycleFlags | null | undefined, can: LifecyclePermissions): LifecycleAction[] {
  if (!flags) return []
  const actions: LifecycleAction[] = []
  if (flags.canChangePlan && can.edit) actions.push('changePlan')
  if (flags.canSuspend && can.edit) actions.push('suspend')
  if (flags.canResume && can.edit) actions.push('resume')
  if (flags.canCancel && can.cancel) actions.push('cancel')
  if (flags.canUndoCancel && can.approve) actions.push('undoCancel')
  return actions
}

export const ACTION_LABEL: Record<LifecycleAction, string> = {
  changePlan: 'Trocar plano',
  suspend: 'Suspender',
  resume: 'Retomar',
  cancel: 'Cancelar assinatura',
  undoCancel: 'Desfazer cancelamento',
}

export interface PlanChangeDraft {
  itemId: string
  monthlyAmount: string
  fidelityMonths: string
  restartFidelity: boolean
  autoRenew: boolean
  endsOn: string
  chargeDifference: boolean
  reason: string
}

/** Rascunho da troca: nasce com o plano e o valor vigentes (o mais provável é mudar só o valor ou o plano). */
export function initialPlanChange(current: { itemId?: string | null; currentAmount: number; fidelityMonths: number; autoRenew: boolean; endsOn?: string | null }): PlanChangeDraft {
  return {
    itemId: current.itemId ?? '',
    monthlyAmount: current.currentAmount.toFixed(2).replace('.', ','),
    fidelityMonths: String(current.fidelityMonths),
    restartFidelity: false,
    autoRenew: current.autoRenew,
    endsOn: current.endsOn ?? '',
    chargeDifference: false,
    reason: '',
  }
}

export function parseAmount(text: string): number | null {
  const normalized = text.trim().replace(/\./g, '').replace(',', '.')
  if (!/^\d+(\.\d{1,2})?$/.test(normalized)) return null
  const value = Number(normalized)
  return value > 0 ? value : null
}

/** O que falta no rascunho da troca (o botão diz por quê). */
export function planChangeProblems(d: PlanChangeDraft, today: string): string[] {
  const problems: string[] = []
  if (parseAmount(d.monthlyAmount) === null) problems.push('Informe a mensalidade, maior que zero.')
  const fidelity = Number(d.fidelityMonths)
  if (!Number.isInteger(fidelity) || fidelity < 0 || fidelity > 60) problems.push('A fidelidade vai de 0 a 60 meses.')
  if (!d.autoRenew && (!d.endsOn || d.endsOn <= today)) problems.push('Sem renovação automática, informe o fim do prazo (depois de hoje).')
  if (d.reason.trim().length === 0) problems.push('Informe o motivo da troca.')
  else if (d.reason.trim().length > REASON_MAX) problems.push(`O motivo vai até ${REASON_MAX} caracteres.`)
  return problems
}

/** Revisão da REC-01e (B5): o motivo livre tem até 200 caracteres. */
export const REASON_MAX = 200

/** Revisão da REC-01e (A2): sem aprovar assinaturas, a data do pedido volta no máximo 3 dias. */
export const REQUESTED_ON_BACK_DAYS = 3

/** Data mínima do pedido de cancelamento: livre para quem aprova assinaturas; senão, hoje − 3 dias ("aaaa-mm-dd"). */
export function requestedOnMin(today: string, canApprove: boolean): string | undefined {
  if (canApprove) return undefined
  const d = new Date(`${today}T12:00:00Z`)
  d.setUTCDate(d.getUTCDate() - REQUESTED_ON_BACK_DAYS)
  return d.toISOString().slice(0, 10)
}

/** "2027-01-01" → "jan/2027". */
export function competenceLabel(date: string | null | undefined): string {
  if (!date) return '-'
  const [y, m] = date.split('-')
  const names = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']
  return `${names[Number(m) - 1]}/${y}`
}

export const CHANGE_KIND_LABEL: Record<string, string> = {
  PlanChange: 'Troca de plano',
  Suspend: 'Suspensão',
  Resume: 'Retomada',
  Cancel: 'Cancelamento',
  CancelUndone: 'Cancelamento desfeito',
  FeeWaived: 'Multa dispensada',
  End: 'Encerramento',
  OverdueRule: 'Regra de atraso',
}
