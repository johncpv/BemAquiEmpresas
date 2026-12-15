import type { TimerStopOutcome } from '@/api/generated/model'

/** Intervalo da consulta do cronômetro (EXE-04b CA 4): a cada 60 s e quando a tela volta a ficar visível. */
export const TIMER_POLL_MS = 60_000

/** Segunda-feira da semana (seg–dom) de um dia "yyyy-MM-dd", deslocada em <delta> semanas. */
export function shiftWeek(day: string, delta: number): string {
  const d = new Date(`${day}T12:00:00Z`)
  const back = (d.getUTCDay() + 6) % 7
  d.setUTCDate(d.getUTCDate() - back + delta * 7)
  return d.toISOString().slice(0, 10)
}

/**
 * Segundos do cronômetro agora: o que o servidor contou na consulta mais o tempo desde então no relógio local (só para o visor andar entre as
 * consultas; a duração gravada é sempre a do servidor).
 */
export function elapsedNow(serverSeconds: number, fetchedAt: number, now: number): number {
  return Math.max(0, Math.floor(serverSeconds + (now - fetchedAt) / 1000))
}

/** "0:05:09", "13:00:00". */
export function clockText(seconds: number): string {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  const s = seconds % 60
  return `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
}

/** O resultado pede "Corrigir à mão" (CA 2): passou de 24 h ou o dia passaria de 24 h. */
export function needsManualFix(outcome: TimerStopOutcome): boolean {
  return outcome === 'TooLong' || outcome === 'DayLimit'
}

/** "Seg, 23/11" para o título do dia. */
export function dayTitle(day: string): string {
  const d = new Date(`${day}T12:00:00Z`)
  const week = ['Dom', 'Seg', 'Ter', 'Qua', 'Qui', 'Sex', 'Sáb'][d.getUTCDay()]
  return `${week}, ${day.slice(8, 10)}/${day.slice(5, 7)}`
}

export const MY_TIME_DICAS = {
  cronometro: 'O início e o fim do cronômetro são marcados pelo relógio do servidor. Ao parar, as horas viram um lançamento no dia em que ele começou.',
}
