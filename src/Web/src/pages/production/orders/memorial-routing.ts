import type { MemorialRoutingHours, MemorialRoutingRemoved } from '@/api/generated/model'

export const hoursText = (value: number) => new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 2 }).format(value)

export const MEMORIAL_ROUTING_DICA = 'As etapas e as horas desta OS foram ajustadas pelas regras de roteiro do configurador, com as respostas do memorial validado do item. Etapa de qualidade ou que exige aprovação nunca sai.'

/** O que mudou (CFG-06 CA 8): etapas que saíram e horas que mudaram, numa linha cada. */
export function changesText(removed: readonly MemorialRoutingRemoved[], changed: readonly MemorialRoutingHours[]): string[] {
  return [
    ...(removed.length > 0 ? [`Saíram: ${removed.map((r) => `${r.code} · ${r.name}`).join(', ')}.`] : []),
    ...changed.map((c) => `${c.code} · ${c.name}: ${hoursText(c.from)} h para ${hoursText(c.to)} h.`),
  ]
}
