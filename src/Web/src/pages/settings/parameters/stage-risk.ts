/** Dias de 0 a 30 do "Em risco" da etapa (EXE-03c CA 6); vazio ou fora da faixa, a mensagem. */
export function riskDaysError(value: string): string | undefined {
  if (value === '') return 'Informe de 0 a 30 dias.'
  const days = Number(value)
  return Number.isInteger(days) && days >= 0 && days <= 30 ? undefined : 'Informe de 0 a 30 dias.'
}

/** Dias de 0 a 31 do prazo retroativo das horas (EXE-04a CA 1, time.retroactive_days); vazio ou fora da faixa, a mensagem. */
export function retroactiveDaysError(value: string): string | undefined {
  if (value === '') return 'Informe de 0 a 31 dias.'
  const days = Number(value)
  return Number.isInteger(days) && days >= 0 && days <= 31 ? undefined : 'Informe de 0 a 31 dias.'
}
