/** EXE-06: limites, dicas e textos do termo de aceite e da recusa do cliente. */
export const NOTES_MAX = 2000
export const REFUSAL_MAX = 500

export const ACCEPTANCE_DICAS = {
  retorno: 'A etapa que precisa ser refeita. Ela volta a Em andamento, as seguintes voltam a aguardar e a entrega é desfeita. Sugerimos a última etapa de execução concluída.',
  envio: 'O termo vai só para um contato do cliente cadastrado com e-mail, com o PDF anexo. A resposta do cliente chega no seu e-mail.',
} as const

/** Situação do envio do termo por extenso (EmailStatus do servidor: 0 na fila, 1 enviado, 2 falhou, 3 não enviado). */
export function sendStatusText(status: number): string {
  return ['Na fila', 'Enviado', 'Falhou', 'Não enviado'][status] ?? 'Na fila'
}
