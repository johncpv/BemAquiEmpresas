import type { SelfApprovalModeName } from './self-approval'

/** Autoconfirmação da conciliação (FIN-10b): as três opções, na ordem da tela; desligada por padrão em todos os tenants. */
export const SELF_CONFIRM_QUESTION = 'Quem importou o extrato pode confirmar a conciliação dele?'

export const SELF_CONFIRM_OPTIONS: readonly { value: SelfApprovalModeName; label: string; description: string }[] = [
  { value: 'Never', label: 'Nunca', description: 'Outra pessoa do Financeiro confirma a conciliação do extrato que você importou (recomendado).' },
  { value: 'OwnerOnly', label: 'Só o Proprietário', description: 'Quem é do Proprietário e aprova em Caixa e pagamentos confirma o próprio extrato, dentro dos limites, e fica registrado.' },
  { value: 'AnyApprover', label: 'Qualquer aprovador', description: 'Quem aprova em Caixa e pagamentos confirma o próprio extrato, dentro dos limites, e fica registrado.' },
]

export const SELF_CONFIRM_DICA =
  'Vale só para casar uma linha de arquivo OFX com uma transação que já existe: o par exato e único (sugestão de confiança alta, sem outro valor igual perto da data), até o valor máximo e, na saída, só com o pagamento de uma OP, um lançamento sem OP ou uma transferência. Lançar ou baixar a partir da linha continua com outra pessoa. A conciliação ganha o selo "Confirmada por quem importou o extrato" e os outros Proprietários são avisados.'

const cents = (v: number) => Math.round(v * 100)

/** O código do autenticador é pedido quando o modo ou o valor máximo mudam (FIN-10b CA 3). */
export function selfConfirmChanged(seenMode: SelfApprovalModeName, mode: SelfApprovalModeName, seenCap: number, cap: number): boolean {
  return seenMode !== mode || cents(seenCap) !== cents(cap)
}

export function selfConfirmLabel(mode: SelfApprovalModeName): string {
  return SELF_CONFIRM_OPTIONS.find((o) => o.value === mode)?.label ?? 'Nunca'
}
