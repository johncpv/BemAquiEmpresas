import type { MrrMonthView, RevenueSituation, RevenueUpcomingKind } from '@/api/generated/model'
import type { StatusTone } from '@/components/ui/status-chip'

/** Rota do painel (REC-01f): Comercial → Assinaturas. */
export const REVENUE_ROUTE = '/app/assinaturas'

/** Ação do estado vazio (CA 7): o plano nasce de um item de serviço marcado como recorrente, vendido no orçamento. */
export const FIRST_PLAN_ROUTE = '/app/estoque/itens/novo'

export const DICAS = {
  mrr: 'Receita recorrente mensal: a soma das mensalidades do mês (por competência) das assinaturas com receita nele. Fora: a suspensa, a que ainda está na carência e a que não começou.',
  arr: 'Receita recorrente anual: o MRR do mês × 12. É uma projeção, não o que entrou no caixa.',
  churn: 'MRR perdido no mês (assinaturas que acabaram) ÷ MRR do início do mês. Mede o valor que saiu, não a quantidade de clientes.',
  delinquency: 'Saldo das mensalidades vencidas e não pagas ÷ MRR do mês. Vem do Financeiro.',
} as const

const SITUATIONS: Record<RevenueSituation, { label: string; tone: StatusTone }> = {
  Active: { label: 'Ativa', tone: 'ok' },
  Grace: { label: 'Em carência', tone: 'info' },
  Scheduled: { label: 'A começar', tone: 'info' },
  Suspended: { label: 'Suspensa', tone: 'warn' },
  Cancelling: { label: 'Cancelada (no aviso prévio)', tone: 'warn' },
  Cancelled: { label: 'Cancelada', tone: 'neutral' },
  Ended: { label: 'Encerrada', tone: 'neutral' },
}

export const situationOf = (s: RevenueSituation) => SITUATIONS[s] ?? { label: s, tone: 'neutral' as StatusTone }

const UPCOMING: Record<RevenueUpcomingKind, { label: string; tone: StatusTone }> = {
  Adjustment: { label: 'Reajuste', tone: 'info' },
  PlanChange: { label: 'Troca de plano', tone: 'info' },
  FidelityEnd: { label: 'Fim da fidelidade', tone: 'neutral' },
  Ending: { label: 'Termina', tone: 'warn' },
  Overdue: { label: 'Em atraso', tone: 'crit' },
}

export const upcomingOf = (k: RevenueUpcomingKind) => UPCOMING[k] ?? { label: k, tone: 'neutral' as StatusTone }

const MONTHS = ['jan', 'fev', 'mar', 'abr', 'mai', 'jun', 'jul', 'ago', 'set', 'out', 'nov', 'dez']

/** "2026-11-01" → "nov/26" (eixo e tabela do gráfico). */
export function monthLabel(competence: string): string {
  const [y, m] = competence.split('-').map(Number)
  return `${MONTHS[m - 1]}/${String(y).slice(2)}`
}

/** "2026-11-01" → "11/2026" (próxima competência na tabela). */
export function competenceLabel(competence?: string | null): string {
  if (!competence) return '—'
  const [y, m] = competence.split('-')
  return `${m}/${y}`
}

/** Percentual com uma casa, em pt-BR; nulo vira travessão. */
export function pct(value?: number | null): string {
  return value === null || value === undefined ? '—' : `${value.toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })}%`
}

/** Mês atual em aaaa-mm (o limite do filtro de competência). */
export function currentMonth(today = new Date()): string {
  return `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, '0')}`
}

/** Linha do gráfico de composição: entradas positivas, saídas negativas (a coluna desce abaixo do zero). */
export function compositionRows(series: readonly MrrMonthView[]) {
  return series.map((m) => ({
    mes: monthLabel(m.competence),
    novo: m.new + m.reactivation,
    expansao: m.expansion,
    contracao: -m.contraction,
    perdido: -(m.churn + m.paused),
  }))
}

/** Linha do gráfico de MRR. */
export function mrrRows(series: readonly MrrMonthView[]) {
  return series.map((m) => ({ mes: monthLabel(m.competence), mrr: m.mrr }))
}

/** Frase-resumo acima do gráfico (padrão 1 da família de gráficos): onde estava, onde está e quanto variou. */
export function seriesSummary(series: readonly MrrMonthView[], money: (v: number) => string): string {
  if (series.length < 2) return ''
  const first = series[0]
  const last = series[series.length - 1]
  const diff = last.mrr - first.mrr
  if (first.mrr === 0) return `O MRR chegou a ${money(last.mrr)} em ${monthLabel(last.competence)}.`
  const growth = (diff / first.mrr) * 100
  return `O MRR foi de ${money(first.mrr)} em ${monthLabel(first.competence)} para ${money(last.mrr)} em ${monthLabel(last.competence)} (${growth >= 0 ? '+' : ''}${pct(growth)}).`
}
