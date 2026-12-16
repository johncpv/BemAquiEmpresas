import type { StatusTone } from '@/components/ui/status-chip'

/** Confiança da sugestão (CA 1): Alta (ok) e Média (alerta). */
export const CONFIDENCE: Record<string, { label: string; tone: StatusTone }> = {
  High: { label: 'Alta', tone: 'ok' },
  Medium: { label: 'Média', tone: 'warn' },
}

/** Como a conciliação foi feita. */
export const KIND_LABEL: Record<string, string> = {
  Suggested: 'Sugestão aceita',
  Manual: 'Escolhida à mão',
  BankEntry: 'Lançamento sem OP',
  Settlement: 'Baixa de título',
  SettlementGroup: 'Grupo do lote do aplicativo',
  Redemption: 'Resgate de aplicação',
  Application: 'Aplicação financeira',
  Launch: 'Lançado a partir do extrato',
}

/** Tipos do lançamento sem OP que a conciliação aceita (CA 8): na saída, só tarifa, IOF e juros. */
export const ENTRY_KINDS = [
  { value: 'BankFee', label: 'Tarifa bancária', out: true },
  { value: 'Iof', label: 'IOF', out: true },
  { value: 'InterestPaid', label: 'Juros pagos', out: true },
  { value: 'InterestReceived', label: 'Juros recebidos', out: false },
  { value: 'Yield', label: 'Rendimento', out: false },
  { value: 'OtherIn', label: 'Outra entrada', out: false },
] as const

export type EntryKindValue = (typeof ENTRY_KINDS)[number]['value']

export const entryKindsFor = (amount: number) => ENTRY_KINDS.filter((k) => k.out === amount < 0)

export const brl = (v: number) => v.toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' })

/** Soma do vínculo (CA 4), a mesma regra do servidor: nulo quando bate. */
export function sumMismatch(lines: number[], transactions: number[]): string | null {
  if (lines.length === 0 || transactions.length === 0) return 'Escolha a linha do banco e ao menos uma transação do sistema.'
  if (lines.length > 1 && transactions.length > 1) return 'Concilie uma linha com várias transações, ou várias linhas com uma transação.'
  const round = (v: number) => Math.round(v * 100) / 100
  const l = round(lines.reduce((a, b) => a + b, 0))
  const t = round(transactions.reduce((a, b) => a + b, 0))
  if (l === t) return null
  return lines.length === 1 ? `A soma das transações (${brl(t)}) não bate com a linha (${brl(l)}).` : `A soma das linhas (${brl(l)}) não bate com a transação (${brl(t)}).`
}

/** "dd/mm/aaaa" de uma data de negócio (yyyy-mm-dd), sem converter fuso. */
export function fullDate(iso: string): string {
  const [y, m, d] = iso.split('-')
  return `${d}/${m}/${y}`
}

/** Dia seguinte (yyyy-mm-dd) e o mês que começa nele: o próximo período depois de fechar (propositivo). */
export function nextPeriod(until: string): { from: string; to: string } {
  const next = new Date(Date.parse(until + 'T12:00:00Z') + 86_400_000)
  const from = next.toISOString().slice(0, 10)
  const end = new Date(Date.UTC(next.getUTCFullYear(), next.getUTCMonth() + 1, 0)).toISOString().slice(0, 10)
  return { from, to: end }
}

/** Palavra sugerida para "Criar regra a partir desta linha": a primeira palavra útil da descrição. */
export function ruleKeyword(description: string): string {
  const words = description.toUpperCase().split(/[^A-Z0-9ÇÃÕÁÉÍÓÚÂÊÔ]+/).filter((w) => w.length >= 3 && !['PIX', 'TED', 'DOC', 'DEB', 'CRED'].includes(w))
  return words[0] ?? description.trim().slice(0, 20)
}

/** Recebível de cartão em aberto, como a lista do depósito precisa (CX-03 CA 8). */
export type CardOption = { id: string; partyId: string; balance: number }

export const CARD_DEPOSIT_DICA =
  'Recebido − previsto. Depósito menor que o previsto: o último recebível (pelo vencimento) fica com a diferença em aberto, para conferir com o extrato da maquininha.'

const cents = (n: number) => Math.round(n * 100) / 100

/**
 * Totais do depósito da maquininha (CX-03 CA 8): o líquido previsto dos escolhidos, a diferença (recebido − previsto) e se são de uma maquininha só.
 * `suggested`: os primeiros recebíveis (na ordem da lista, por vencimento) da maquininha do primeiro, até cobrir o depósito.
 */
export function cardDeposit(items: CardOption[], chosen: string[], amount: number) {
  const picked = items.filter((i) => chosen.includes(i.id))
  const expected = cents(picked.reduce((s, i) => s + i.balance, 0))
  const suggested: string[] = []
  let sum = 0
  for (const i of items) {
    if (sum >= amount || i.partyId !== items[0]?.partyId) continue
    suggested.push(i.id)
    sum = cents(sum + i.balance)
  }
  return { count: picked.length, expected, difference: cents(amount - expected), sameParty: new Set(picked.map((i) => i.partyId)).size <= 1, suggested }
}

/** FIN-10b: selo da conciliação confirmada por quem importou o OFX. */
export const SELF_CONFIRMED = 'Confirmada por quem importou o extrato'

export const SELF_CONFIRM_WARNING = 'Você importou este extrato. A conciliação ficará registrada como confirmada por quem importou.'

export const SELF_CONFIRM_SHORTCUT = 'Permitir que eu confirme o que importei'

/** FIN-10b CA 11: o par pode ser conciliado por mim? Linha de outra pessoa, ou minha com a autoconfirmação liberada pelo servidor. */
export const canConfirm = (pair: { line: { blocked: boolean }; selfConfirm?: boolean }) => !pair.line.blocked || !!pair.selfConfirm

/** INT-14b: o que é o lançamento resumido (a <Dica> da seção dos grupos). */
export const RESUMIDO_DICA =
  'Um lançamento só para tudo o que uma linha do lote do aplicativo resume (por exemplo, os 38 repasses do dia). Ele é conciliado com o grupo das linhas do extrato do dia que somam o valor dele.'

export type GroupAction = 'complete' | 'partial' | 'exceeds' | 'empty'

/**
 * INT-14b CA 1, 3 e 5: a soma das linhas marcadas, a diferença para o que falta no lançamento e o que a pessoa pode fazer, a mesma regra do servidor:
 * soma igual concilia; menor, só parcial; maior, nada (tire as linhas que não são da operação).
 */
export function groupState(remaining: number, amounts: number[]): { sum: number; count: number; difference: number; action: GroupAction } {
  const sum = cents(amounts.reduce((a, b) => a + b, 0))
  const difference = cents(remaining - sum)
  if (amounts.length === 0) return { sum, count: 0, difference, action: 'empty' }
  if (difference === 0) return { sum, count: amounts.length, difference, action: 'complete' }
  const exceeds = Math.sign(difference) !== Math.sign(remaining)
  return { sum, count: amounts.length, difference, action: exceeds ? 'exceeds' : 'partial' }
}

/** BNK-05b: o aviso da linha que parece aplicação financeira. */
export const REDEMPTION_WARNING = 'Resgate de aplicação não é receita: só o rendimento entra na DRE. O valor aplicado volta como transferência entre contas.'

/** BNK-05b: o exemplo concreto da <Dica> do aviso. */
export const REDEMPTION_DICA = 'Você aplicou R$ 400,00 e resgatou R$ 400,80: R$ 400,00 é transferência e R$ 0,80 é rendimento.'

/** BNK-05b: o texto do "Lançar sem OP" nas linhas que parecem aplicação (vem depois do resgate). */
export const ONLY_YIELD = 'Só rendimento (sem resgate)'

/** Palavras que sozinhas indicam aplicação: CDB, LCI, LCA, resgate e poupança. */
const STRONG_WORDS = /\b(CDB|LCI|LCA|RESGAT\w*|RESG|POUPANCA)\b/
/** "Aplicação" e "fundo" só com contexto financeiro: "XYZ Aplicações Industriais" é nome de cliente, não aplicação. */
const CONTEXT_WORDS = /\b(APLICA\w*|APLIC|FUNDOS?)\b/
const FINANCIAL_CONTEXT = /\b(AUTOMATICA|PROGRAMADA|FINANCEIRA|RENDA|FIXA|DI|INVEST\w*|RF)\b/

/** Na saída, só estas palavras indicam aplicação: "resgate" numa saída é outra coisa (a ação de resgate só existe na entrada). */
const STRONG_OUT_WORDS = /\b(CDB|LCI|LCA|POUPANCA)\b/

export type InvestmentSignal = 'redemption' | 'yield' | 'application'

/**
 * BNK-05b: a linha de entrada parece aplicação financeira? A única regra da tela para o aviso e a ação.
 * - `redemption`: a descrição fala de resgate (CDB, LCI, LCA, resgate, poupança; aplicação ou fundo com contexto financeiro, como "Fundo DI" ou
 *   "Aplicação automática"). O resgate é a ação principal e vem com a linha inteira como valor aplicado.
 * - `yield`: só o tipo do extrato é Rendimento. "Só rendimento" é a ação principal e o resgate fica como segunda opção, sem principal preenchido.
 * - `application` (BNK-05c): só para SAÍDA, com CDB, LCI, LCA, poupança, ou aplicação/fundo com contexto financeiro. Entrada nunca é aplicação e saída nunca é resgate.
 * A comparação ignora acento e caixa.
 */
export function investmentSignal(line: { amount: number; kind?: string | null; description: string }): InvestmentSignal | null {
  const text = line.description.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toUpperCase()
  if (line.amount < 0) return STRONG_OUT_WORDS.test(text) || (CONTEXT_WORDS.test(text) && FINANCIAL_CONTEXT.test(text)) ? 'application' : null
  if (line.amount === 0) return null
  if (STRONG_WORDS.test(text) || (CONTEXT_WORDS.test(text) && (line.kind === 'Yield' || FINANCIAL_CONTEXT.test(text)))) return 'redemption'
  return line.kind === 'Yield' ? 'yield' : null
}

export const looksLikeInvestment = (line: { amount: number; kind?: string | null; description: string }) => investmentSignal(line) !== null

/** O "Motivo da data" só é exigido pelo servidor com data mais antiga que o limite de dias para trás ou em período de conciliação fechado. */
export function dateReasonRequired(date: string, backdateDays: number, closedUntil: string | null | undefined, todayIso: string): boolean {
  if (closedUntil && date <= closedUntil) return true
  const limit = new Date(`${todayIso}T00:00:00Z`)
  limit.setUTCDate(limit.getUTCDate() - backdateDays)
  return date < limit.toISOString().slice(0, 10)
}

/** BNK-05b/05c: o saldo que a conta de aplicação terá depois da operação, para a dica sob "Quanto estava aplicado". */
export function balanceAfterText(balance: number, what: string): string {
  const rounded = Math.round(balance * 100) / 100
  if (rounded === 0) return `a conta fica em zero depois ${what}`
  if (rounded < 0) return `a conta fica negativa (${brl(rounded)}) depois ${what}: confira o valor informado`
  return `a conta fica com ${brl(rounded)} depois ${what}`
}

/** BNK-05a: a opção de criar o fornecedor ou cliente só com o nome, em vez de escolher um cadastrado. */
export const LAUNCH_NEW_PARTY = 'Não cadastrado: criar só com o nome'

/** Revisão de segurança B3: a palavra mínima da regra "Lembrar" (o servidor recusa menos). */
export const RULE_KEYWORD_MIN = 5

/** BNK-05a: a palavra da regra "Lembrar": o nome do fornecedor, senão a contraparte do extrato, senão o começo da descrição (3 a 60 caracteres). */
export function launchKeyword(partyName: string, counterparty: string | null | undefined, description: string): string {
  const raw = (partyName.trim() || counterparty?.trim() || description.trim()).replace(/\s+/g, ' ')
  return raw.slice(0, 60).trim()
}

/** BNK-05a: desfazer um lançamento a partir do extrato oferece estornar o título e a transação juntos. */
export const LAUNCH_UNDO = 'A linha volta a pendente. Marque "Estornar também o título e a transação" para cancelar o título e estornar a transação juntos; sem a marca, nada é estornado.'

/** BNK-05c: o aviso da saída que parece aplicação financeira. */
export const APPLICATION_WARNING = 'Aplicação financeira não é despesa: o dinheiro sai da conta corrente para a conta de aplicação, como transferência, e não entra na DRE.'

/** BNK-05c: o exemplo concreto da <Dica> do aviso. */
export const APPLICATION_DICA = 'Em 12/12 você aplicou R$ 1.000,00 em CDB: sai R$ 1.000,00 da corrente e entra R$ 1.000,00 na conta de aplicação. Em 20/12, o resgate de R$ 1.012,00 volta como R$ 1.000,00 de transferência e R$ 12,00 de rendimento.'

/** BNK-05c: desfazer a aplicação não estorna a transferência. */
export const APPLICATION_UNDO =
  'A linha volta a pendente e a transação a não conciliada. Nada é estornado: estorne a transferência no extrato da conta antes de conciliar de novo.'

/** BNK-05c: o valor da aplicação, a mesma regra do servidor (o valor da linha, sem sinal). Nulo quando bate. */
export function applicationMismatch(lineAmount: number, amount: number): string | null {
  if (amount <= 0) return 'Informe o valor aplicado, maior que zero.'
  return cents(amount) === cents(Math.abs(lineAmount)) ? null : `O valor aplicado (${brl(amount)}) precisa ser o valor da linha (${brl(Math.abs(lineAmount))}).`
}

/** Revisão B1: desfazer o resgate não estorna nada. */
export const REDEMPTION_UNDO =
  'A linha volta a pendente e as transações a não conciliadas. Nada é estornado: estorne a transferência e o rendimento no extrato da conta antes de conciliar de novo.'

/** BNK-05b: a soma do resgate, a mesma regra do servidor (principal > 0, rendimento ≥ 0, principal + rendimento = linha). Nulo quando bate. */
export function redemptionMismatch(lineAmount: number, principal: number, yieldAmount: number): string | null {
  if (principal <= 0) return 'Informe o valor aplicado que voltou, maior que zero.'
  if (yieldAmount < 0) return 'O rendimento não pode ser negativo.'
  const total = cents(principal + yieldAmount)
  return total === cents(lineAmount) ? null : `O valor aplicado mais o rendimento (${brl(total)}) precisa ser o valor da linha (${brl(lineAmount)}).`
}

/** BNK-05b: o valor aplicado sugerido quando a pessoa informa o rendimento (o resto da linha). */
export const principalFor = (lineAmount: number, yieldAmount: number) => cents(lineAmount - Math.max(0, yieldAmount))

/** BNK-05b: nome sugerido para a conta de aplicação criada no diálogo ("Conta de aplicação Inter"). */
export const investmentAccountName = (accountName: string) => `Conta de aplicação ${accountName.trim()}`.slice(0, 100)
