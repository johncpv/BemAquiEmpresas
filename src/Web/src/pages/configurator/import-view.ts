import type { ImportPreview, ItemSituation } from '@/api/generated/model'

/** Tamanho máximo do arquivo (CFG-02e CA 9): o servidor confere de novo; aqui só poupa o envio. */
export const MAX_FILE_BYTES = 2 * 1024 * 1024

export const SITUATION_LABEL: Record<ItemSituation, { text: string; tone: 'ok' | 'warn' | 'crit' | 'info' }> = {
  Matched: { text: 'Encontrado', tone: 'ok' },
  Mapped: { text: 'Usando item seu', tone: 'info' },
  NotFound: { text: 'Não encontrado', tone: 'crit' },
  Inactive: { text: 'Inativo no Estoque', tone: 'warn' },
  Incompatible: { text: 'Tipo incompatível', tone: 'crit' },
}

/** Frase do resumo da prévia: o que vai ser criado e quantas regras ficam "Com erro" (CA 6 e 7). */
export function previewSummary(preview: ImportPreview): string {
  const c = preview.counts
  const parts = [
    `${c.questions} ${c.questions === 1 ? 'pergunta' : 'perguntas'}`,
    `${c.constants} ${c.constants === 1 ? 'constante' : 'constantes'}`,
    `${c.tables} ${c.tables === 1 ? 'tabela' : 'tabelas'}`,
    `${c.calculations} ${c.calculations === 1 ? 'cálculo' : 'cálculos'}`,
    `${c.rules} ${c.rules === 1 ? 'regra de material' : 'regras de material'}`,
    `${c.checks} ${c.checks === 1 ? 'verificação' : 'verificações'}`,
    `${c.scenarios} ${c.scenarios === 1 ? 'cenário' : 'cenários'}`,
  ]
  return parts.join(', ')
}
