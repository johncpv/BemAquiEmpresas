/** Dias de 0 a 30 do "Em risco" da etapa (EXE-03c CA 6); vazio ou fora da faixa, a mensagem. */
export function riskDaysError(value: string): string | undefined {
  if (value === '') return 'Informe de 0 a 30 dias.'
  const days = Number(value)
  return Number.isInteger(days) && days >= 0 && days <= 30 ? undefined : 'Informe de 0 a 30 dias.'
}
