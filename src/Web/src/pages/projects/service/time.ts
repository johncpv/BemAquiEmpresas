import type { ProjectTimeStageView } from '@/api/generated/model'

/** Limites do lançamento (EXE-04a CA 1 e 5), os mesmos do servidor. */
export const TIME_MAX_MINUTES = 24 * 60
export const TIME_DESCRIPTION_MAX = 500
export const TIME_REASON_MAX = 200

/**
 * Duração digitada em minutos: "1:30" (horas e minutos), "1,5" ou "1.5" (horas decimais), "2h", "45min" ou só minutos com "m". Número puro é em
 * horas (o mais comum no lançamento). Inválida ou vazia, null.
 */
export function parseDuration(text: string): number | null {
  const t = text.trim().toLowerCase().replace(/\s+/g, '')
  if (!t) return null
  const hm = /^(\d{1,2}):([0-5]\d)$/.exec(t)
  if (hm) return Number(hm[1]) * 60 + Number(hm[2])
  const hmin = /^(\d{1,2})h([0-5]?\d)(?:min|m)?$/.exec(t)
  if (hmin) return Number(hmin[1]) * 60 + Number(hmin[2])
  const min = /^(\d{1,4})(?:min|m)$/.exec(t)
  if (min) return Number(min[1])
  const hours = /^(\d{1,2}(?:[.,]\d{1,2})?)h?$/.exec(t)
  if (hours) return Math.round(Number(hours[1].replace(',', '.')) * 60)
  return null
}

/** Erro da duração (CA 1): de 1 minuto a 24 horas. */
export function durationError(minutes: number | null): string | null {
  if (minutes === null) return 'Informe a duração (ex.: 1:30 ou 1,5).'
  return minutes < 1 || minutes > TIME_MAX_MINUTES ? 'Informe de 1 minuto a 24 horas.' : null
}

/** "1 h 30 min", "45 min", "8 h". */
export function durationText(minutes: number): string {
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  if (h === 0) return `${m} min`
  return m === 0 ? `${h} h` : `${h} h ${m} min`
}

/** "1:30" para o campo ao corrigir. */
export function durationInput(minutes: number): string {
  return `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}`
}

/** Barra do previsto × lançado (CA 9): âmbar acima de 90%, vermelha acima de 100%; sem previsto, neutra. */
export function barTone(percent: number | null | undefined): 'ok' | 'warn' | 'crit' | 'neutral' {
  if (percent === null || percent === undefined) return 'neutral'
  if (percent > 100) return 'crit'
  return percent > 90 ? 'warn' : 'ok'
}

/** Texto da barra, sempre com o número: "6 h de 8 h (75%)" ou "3 h lançadas (sem previsto)". */
export function barText(stage: Pick<ProjectTimeStageView, 'plannedHours' | 'loggedHours' | 'percent'>): string {
  const fmt = (n: number) => n.toLocaleString('pt-BR', { maximumFractionDigits: 2 })
  if (stage.plannedHours <= 0) return `${fmt(stage.loggedHours)} h lançadas (sem previsto)`
  return `${fmt(stage.loggedHours)} h de ${fmt(stage.plannedHours)} h (${(stage.percent ?? 0).toLocaleString('pt-BR', { maximumFractionDigits: 1 })}%)`
}

/** Largura da barra em %, presa em 100. */
export function barWidth(percent: number | null | undefined): number {
  return Math.max(0, Math.min(100, percent ?? 0))
}

/** Etapas que aceitam lançamento (CA 1): pronta, em andamento, aguardando aprovação; concluída só para quem edita (com motivo). */
export function loggableStages<T extends Pick<ProjectTimeStageView, 'status'>>(stages: readonly T[], canEdit: boolean): T[] {
  return stages.filter((s) => s.status === 'Ready' || s.status === 'InProgress' || s.status === 'AwaitingApproval' || (canEdit && s.status === 'Done'))
}

/** Etapa já marcada no diálogo: a atual, se aceita lançamento; senão a primeira que aceita. */
export function defaultStage<T extends Pick<ProjectTimeStageView, 'id' | 'status' | 'current'>>(stages: readonly T[], canEdit: boolean): string {
  const options = loggableStages(stages, canEdit)
  return (options.find((s) => s.current) ?? options[0])?.id ?? ''
}

/** Data mínima do lançamento (CA 1): hoje menos o prazo retroativo, em "yyyy-MM-dd". */
export function minWorkDate(today: string, retroactiveDays: number): string {
  const d = new Date(`${today}T12:00:00Z`)
  d.setUTCDate(d.getUTCDate() - retroactiveDays)
  return d.toISOString().slice(0, 10)
}

export const TIME_DICAS = {
  previstas: 'Horas previstas da etapa: as horas por unidade do modelo de etapas vezes a quantidade do item. A barra fica âmbar acima de 90% e vermelha acima de 100%.',
  semCusto: 'O cargo do funcionário não tinha custo-hora quando as horas foram lançadas: o custo ficou zero. Cadastre o custo-hora do cargo no RH.',
  retroativo: 'Você lança e corrige as próprias horas de hoje e dos últimos dias (o prazo aparece no campo da data). Depois desse prazo, só quem edita o projeto corrige, com motivo.',
}
