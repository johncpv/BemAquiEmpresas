import type { QuoteConfigResult, QuoteItemConfiguration } from '@/api/generated/model'

/** Textos de ajuda do "Configurar" no orçamento (CFG-03b). */
export const QUOTE_CONFIG_DICAS = {
  sugestao: 'O cálculo é uma sugestão do sistema para quem orça. Ele não substitui o projeto, a conferência da Engenharia nem a ART. Passa a "Validado" quando a Engenharia valida o memorial.',
  depende: 'As medidas ficaram fora das regras do configurador. A Engenharia define o produto no memorial; depois é só atualizar o item.',
  especificacao: 'Estas linhas saem no PDF do orçamento e no contrato, no bloco "Especificação técnica", como o memorial aplicado ao item. Sem validação da Engenharia, o PDF avisa "Preço sujeito à validação técnica"; medida estimada leva "(estimado)". Nunca saem custo, lista de materiais nem fórmulas.',
  estimado: 'A resposta ficou no valor inicial, porque quem sabe a medida é a Engenharia. Ela confirma antes de validar o memorial.',
  reconfigurar: "O item veio de uma cópia em que o memorial não pôde ser copiado. Reconfigure o item (ou desvincule o memorial) antes de enviar.",
  desvincular: "O item deixa de seguir o memorial. Se o memorial aplicado não estiver validado, as linhas de material que vieram dele saem da composição.",
  configurar: 'Responde as perguntas, confere o resultado e aplica ao item. Nada muda no orçamento até o passo 3.',
} as const

/** Resposta como o servidor espera: número nos campos numéricos, verdadeiro/falso nos de sim ou não, texto nos demais. */
export function answerValue(kind: string, raw: string): string | number | boolean {
  if (kind === 'Boolean') return raw === 'true'
  if (kind === 'Decimal' || kind === 'Integer' || kind === 'Number') {
    const n = Number(raw.replace(',', '.'))
    return Number.isFinite(n) ? n : raw
  }
  return raw
}

/** Problemas do resultado: "blocked" (o servidor manda assim) impede seguir; "alert" e "pending" só avisam (CA 9). */
export function configurationProblems(result: Pick<QuoteConfigResult, 'problems'>): { message: string; blocking: boolean }[] {
  return result.problems.map((p) => ({ message: p.message, blocking: ['block', 'blocked'].includes(p.kind.toLowerCase()) }))
}

/** O chip do item: o que o vendedor lê (CA 20). Estado desconhecido cai em "Memorial indisponível". */
export function configurationChip(c: Pick<QuoteItemConfiguration, 'state'> & { validatedByName?: string | null }): { label: string; tone: 'ok' | 'warn' | 'neutral' } {
  switch (c.state) {
    case 'Validated': return { label: c.validatedByName ? `Validado por ${c.validatedByName}` : 'Validado', tone: 'ok' }
    case 'NeedsEngineering': return { label: 'Depende da Engenharia', tone: 'warn' }
    case 'Reconfigure': return { label: 'Reconfigurar', tone: 'warn' }
    case 'Suggested': return { label: 'Sugestão a validar', tone: 'warn' }
    default: return { label: 'Memorial indisponível', tone: 'neutral' }
  }
}

