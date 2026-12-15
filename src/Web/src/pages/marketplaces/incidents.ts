import type { StatusTone } from '@/components/ui/status-chip'

/** Textos das Ocorrências dos pedidos do canal (MKT-00k1, telas §9). Os nomes são os do plano; nunca o código do canal nem o texto do comprador. */
export const INCIDENTS_TITLE = 'Ocorrências'
export const INCIDENTS_DESCRIPTION = 'Reclamações, devoluções, mediações e estornos do canal, e as tarefas dos pedidos cancelados lá, com o prazo e a saída ao lado.'
export const EMPTY_INCIDENTS = 'Nenhuma ocorrência aberta.'
export const EMPTY_WAITING = 'Nada aguardando você.'
export const EMPTY_RESOLVED = 'Nenhuma ocorrência resolvida ainda.'
export const EMPTY_INCIDENTS_ACTION = 'Ver pedidos do canal'
export const INCIDENTS_ERROR = 'Não foi possível carregar as ocorrências'
export const INCIDENTS_ERROR_HINT = 'Confira a conexão; se continuar, veja a Saúde da integração.'
export const TASK_DONE = 'Tarefa concluída'
export const AWAITING_CHANNEL = 'Aguardando o canal confirmar'
export const SYSTEM_DID = 'O que o sistema fez sozinho'
export const ORDER_INCIDENTS_EMPTY = 'Nenhuma ocorrência neste pedido.'

/** Revisão A1 e A2: o estorno da venda do pedido que já tinha saído é sempre da pessoa, com o mesmo verbo na confirmação. */
export const CONFIRM_CANCEL_VERB = 'Confirmar cancelamento'
export const CONFIRM_CANCEL_DONE = 'Cancelamento confirmado'
export const CONFIRM_CANCEL_TITLE = 'Confirmar o cancelamento do pedido?'
export const CONFIRM_CANCEL_EFFECT =
  'O pedido de venda será cancelado e a venda estornada em seu nome: a mercadoria volta ao estoque pelo estorno e o título contra o canal é cancelado, sem baixa. Confirme só com a devolução em mãos (ou depois de conferir que ela não volta).'

export const INCIDENT_VIEWS: { value: 'open' | 'waiting' | 'resolved'; label: string }[] = [
  { value: 'open', label: 'Abertas' },
  { value: 'waiting', label: 'Aguardando você' },
  { value: 'resolved', label: 'Resolvidas' },
]

export const INCIDENT_DICAS = {
  ocorrencia: 'O que aconteceu no canal depois da venda: reclamação, devolução, mediação, estorno ou cancelamento de parte do pedido. O sistema registra e mostra o prazo; quem responde e decide é você.',
  nota: 'O canal cancelou o pedido depois da nota autorizada. O sistema não cancela a nota sozinho: dentro do prazo, cancele a nota no Fiscal; passado o prazo, emita a nota de devolução.',
} as const

/** Vazio de cada filtro. */
export function emptyText(view: string | undefined): string {
  if (view === 'waiting') return EMPTY_WAITING
  if (view === 'resolved') return EMPTY_RESOLVED
  return EMPTY_INCIDENTS
}

/** As saídas por código (o servidor diz quais valem para cada linha). "… no {canal} (abre em outra aba)" leva o nome do canal. */
export function incidentActionLabel(action: string, channelName: string): string {
  switch (action) {
    case 'cancel_invoice': return 'Cancelar a nota'
    case 'return_invoice': return 'Emitir nota de devolução'
    case 'respond_in_channel': return `Responder no ${channelName} (abre em outra aba)`
    case 'cancel_in_channel': return `Cancelar no ${channelName} (abre em outra aba)`
    case 'done': return 'Já fiz'
    case 'register_return': return 'Registrar a devolução'
    case 'mark_received': return 'Marcar como recebida'
    case 'mark_resolved': return 'Marcar como resolvida'
    case 'confirm_cancel': return 'Confirmar cancelamento'
    case 'view_order': return 'Ver o pedido'
    default: return action
  }
}

/** Próximo passo depois de concluir (CA 22): "Ver repasses" quando há valor; "Ver o pedido" depois de confirmar o cancelamento; senão "Voltar para a fila". */
export function nextStepLabel(step: string): string {
  if (step === 'view_payouts') return 'Ver repasses'
  if (step === 'view_order') return 'Ver o pedido'
  return 'Voltar para a fila'
}

/** Prazo em destaque, sempre com texto (CA 15): atrasada em vermelho, vence hoje em âmbar. */
export function deadlineLook(state: string | null | undefined): { tone: StatusTone; label: string } | null {
  if (state === 'late') return { tone: 'crit', label: 'Atrasada' }
  if (state === 'today') return { tone: 'warn', label: 'Vence hoje' }
  return null
}

/** Faixa lateral do cartão: vermelha na atrasada, âmbar no "vence hoje". */
export function deadlineStripe(state: string | null | undefined): string {
  if (state === 'late') return 'border-l-4 border-l-crit'
  if (state === 'today') return 'border-l-4 border-l-warn'
  return ''
}

/** Situação da linha, em texto. */
export function situationLabel(row: { open: boolean; awaitingYou: boolean; awaitingChannel: boolean; restricted: boolean }): string {
  if (!row.open) return 'Resolvida'
  if (row.restricted) return 'Com quem cuida do fiscal'
  if (row.awaitingChannel) return AWAITING_CHANNEL
  if (row.awaitingYou) return 'Aguardando você'
  return 'Aberta no canal'
}

const SP = 'America/Sao_Paulo'

/** "Responder até 14/12 às 10h32" no horário de Brasília (o minuto só quando não é hora cheia). */
export function respondByText(iso: string): string {
  const parts = new Intl.DateTimeFormat('pt-BR', { timeZone: SP, day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(new Date(iso))
  const get = (type: string) => parts.find((p) => p.type === type)?.value ?? ''
  const minute = get('minute')
  return `Responder até ${get('day')}/${get('month')} às ${String(Number(get('hour')))}h${minute === '00' ? '' : minute}`
}

export const INCIDENTS_PAGE_SIZE = 20
