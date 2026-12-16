/**
 * MKT-06f: textos e regras de tela de pausar, reativar e encerrar o anúncio e de editar o anúncio publicado. O servidor decide as ações de cada situação
 * (`actions` do anúncio); aqui ficam os rótulos, as dicas e o que a tela mostra enquanto o canal não confirma.
 */
export type StatusAction = 'Pause' | 'Activate' | 'Close'

export const STATUS_ACTIONS: Record<StatusAction, { verb: string; done: string }> = {
  Pause: { verb: 'Pausar', done: 'Pedido de pausa enviado' },
  Activate: { verb: 'Reativar', done: 'Pedido de reativação enviado' },
  Close: { verb: 'Encerrar', done: 'Pedido de encerramento enviado' },
}

export const PAUSED_BY_YOU = 'Pausado por você'
export const CHANGED_IN_CHANNEL = 'Alterado no canal'
export const PRODUCT_CHANGED = 'O produto mudou'
export const IMPORTED_EDIT = 'Feito no canal: edite o conteúdo lá.'
export const CLOSE_CONFIRM = 'Encerrar é definitivo: o anúncio não volta a ficar ativo, a ficha também fica Encerrada e o vínculo para de receber estoque e preço (fica como histórico). Os pedidos já importados seguem normalmente.'
export const RESEND_CONFIRM = 'Isto desfaz no canal as mudanças feitas lá.'

export const STATUS_DICAS = {
  pausadoPorVoce: 'Você pausou pelo sistema. O envio de estoque continua, mas não reativa o anúncio: só "Reativar" volta. O "Pausado" sem estoque é do canal e volta sozinho quando entra estoque.',
  encerrar: 'Encerrar é definitivo no canal e pede o código da verificação em duas etapas. Para vender de novo, crie outra ficha a partir desta.',
  alteradoNoCanal: 'Alguém mudou o anúncio direto no painel do canal. Nada é sobrescrito sozinho: escolha "Trazer para a ficha" ou "Reenviar a ficha".',
}

/** O que a linha mostra enquanto o canal não confirma o pedido ("Pausando no canal…"). */
export function requestedLabel(requested: string | null | undefined): string | null {
  switch (requested) {
    case 'Pause': return 'Pausando no canal…'
    case 'Activate': return 'Reativando no canal…'
    case 'Close': return 'Encerrando no canal…'
    default: return null
  }
}

/** As ações da linha, na ordem da tela; encerrado nunca tem "Reativar" (o servidor já não manda). */
export function statusActions(actions: readonly string[] | null | undefined): StatusAction[] {
  return (['Pause', 'Activate', 'Close'] as const).filter((a) => actions?.includes(a))
}

/** Frase do resultado do lote ("2 anúncios no pedido · 1 ficou fora"). */
export function batchPhrase(accepted: number, skipped: number): string {
  const main = `${accepted} ${accepted === 1 ? 'anúncio' : 'anúncios'} no pedido`
  return skipped > 0 ? `${main} · ${skipped} ${skipped === 1 ? 'ficou fora' : 'ficaram fora'}` : main
}
