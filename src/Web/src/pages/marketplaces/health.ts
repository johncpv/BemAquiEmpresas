import { CircleCheck, CircleX, Lock, TriangleAlert, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'

/**
 * Saúde da integração (MKT-00d2). A API manda só códigos, contagens e horários; o texto de cada causa e de cada motivo é fixo aqui (CA 4). Nunca "token",
 * "rate limit", "429", "dead letter" nem o corpo da resposta do canal (revisão §6).
 */
interface ChipLook { tone: StatusTone; label: string; Icon: LucideIcon }

const CHIPS: Record<string, ChipLook> = {
  Ok: { tone: 'ok', label: 'Tudo certo', Icon: CircleCheck },
  Attention: { tone: 'warn', label: 'Atenção', Icon: TriangleAlert },
  Stopped: { tone: 'crit', label: 'Parado', Icon: CircleX },
  NotReleased: { tone: 'neutral', label: 'Canal não liberado', Icon: Lock },
}

export function chipLook(chip: string): ChipLook {
  return CHIPS[chip] ?? CHIPS.Attention
}

const time = (iso?: string | null) => (iso ? new Date(iso).toLocaleTimeString('pt-BR', { hour: '2-digit', minute: '2-digit', timeZone: 'America/Sao_Paulo' }) : '')
const plural = (n: number, one: string, many: string) => (n === 1 ? `1 ${one}` : `${n} ${many}`)

export const APP_PAUSED_TEXT = (channelName: string) => `O ${channelName} está temporariamente indisponível no BemAqui. Não é um problema da sua conta.`

/** A frase do motivo do chip (CA 2). */
export function reasonText(item: { reason: string; reasonCount?: number | null; reasonAt?: string | null; channelName: string }): string {
  const n = item.reasonCount ?? 0
  switch (item.reason) {
    case 'ok': return 'Tudo funcionando.'
    case 'not_released': return `O ${item.channelName} ainda não foi liberado para a sua empresa.`
    case 'access_expired': return 'Acesso vencido. Reautorize a conta para voltar a receber pedidos e enviar estoque.'
    case 'account_paused': return 'A conta está pausada. Nada é trazido nem enviado até você retomar.'
    case 'queue_stopped': return `${plural(n, 'chamada espera', 'chamadas esperam')} há muito tempo: a fila não está andando.`
    case 'app_paused': return APP_PAUSED_TEXT(item.channelName)
    case 'throttled': return `O canal limitou as chamadas; voltaremos ao ritmo normal às ${time(item.reasonAt)}.`
    case 'calls_failed': return `${plural(n, 'chamada falhou', 'chamadas falharam')}. Veja as falhas abaixo.`
    case 'access_expiring': return n === 0 ? 'O acesso à conta vence hoje.' : `O acesso à conta vence em ${plural(n, 'dia', 'dias')}.`
    case 'queue_delayed': return `${plural(n, 'chamada na fila', 'chamadas na fila')}, com atraso.`
    default: return 'Veja os detalhes abaixo.'
  }
}

export type FailureAction = 'reauthorize' | 'retry-now' | 'resend' | 'view-recovered' | 'none'

interface FailureLook { text: string; action: FailureAction }

/** Texto fixo e ação de cada causa (telas §13). */
const FAILURES: Record<string, FailureLook> = {
  access_expired: { text: 'O canal não aceita mais o acesso desta conta.', action: 'reauthorize' },
  app_paused: { text: 'O canal não está aceitando o BemAqui agora. É do nosso lado: suas contas continuam conectadas e nada se perde.', action: 'none' },
  app_refused: { text: 'O canal não está aceitando o BemAqui agora. É do nosso lado: suas contas continuam conectadas e nada se perde.', action: 'none' },
  throttled: { text: 'O canal pediu para esperar. Nada se perde; a fila continua sozinha.', action: 'none' },
  too_many_notices: { text: 'Chegaram muitos avisos do canal. O sistema está conferindo tudo de uma vez; nada se perde.', action: 'none' },
  channel_down: { text: 'O canal não respondeu. Tentamos de novo a cada poucos minutos.', action: 'retry-now' },
  request_stopped: { text: 'Uma chamada ao canal parou depois de várias tentativas.', action: 'resend' },
  request_rejected: { text: 'O canal recusou uma chamada. Confira e reenvie.', action: 'resend' },
  webhook_gap: { text: 'A conferência com o canal recuperou avisos que não tinham chegado. Eles já foram pedidos de novo; nada se perde.', action: 'view-recovered' },
  notices_off: { text: 'Os avisos deste canal ainda não estão ligados no BemAqui. As novidades da sua conta chegam pela conferência automática, com um pouco mais de demora; nada se perde.', action: 'none' },
  other: { text: 'Houve um problema na ligação com o canal.', action: 'none' },
}

export function failureLook(cause: string): FailureLook {
  return FAILURES[cause] ?? FAILURES.other
}

export const ACTION_LABEL: Record<Exclude<FailureAction, 'none'>, string> = { reauthorize: 'Reautorizar', 'retry-now': 'Tentar agora', resend: 'Reenviar', 'view-recovered': 'Ver o que foi recuperado' }
export const ACTION_DONE: Record<Exclude<FailureAction, 'none'>, string> = { reauthorize: 'Reautorizada', 'retry-now': 'Tentativa feita', resend: 'Reenviado', 'view-recovered': 'Aberto' }

export const HEALTH_ERROR = 'Tente de novo; se continuar, fale com o suporte.'
export const HEALTH_EMPTY = 'Conecte uma conta para acompanhar a saúde.'
export const HEALTH_DICAS = {
  chip: 'Resume a ligação da conta com o canal: "Tudo certo", "Atenção" (algo pede um olhar) ou "Parado" (nada anda até você agir). "Canal não liberado" quer dizer que o canal ainda não está ativo para a sua empresa.',
  acesso: 'A permissão que o canal deu ao sistema para trabalhar na sua conta. Quando ela vence e não renova, os pedidos e o estoque ficam parados até a conta ser reautorizada.',
  avisos: 'Aviso do canal é o recado curto que o canal manda quando algo muda na sua conta lá. A conferência busca, de tempos em tempos, os avisos que o canal não conseguiu entregar. Nenhum dado vem do aviso: o sistema sempre confere com o canal.',
} as const

/** Bloco "Números do dia" (MKT-01b CA 13): avisos do canal recebidos hoje e, deles, os recuperados pela conferência. */
export const NOTICES_TODAY = {
  title: 'Números do dia',
  received: 'Avisos recebidos',
  recovered: 'Recuperados pela conferência',
  empty: 'Nenhum aviso recebido ainda.',
  emptyHint: 'Os avisos chegam quando algo muda na sua conta do canal.',
  error: 'Não foi possível ler os números do dia',
} as const

/** Texto dos avisos por e-mail (CA 11). */
export const EMAIL_NOTICES = {
  title: 'Avisos por e-mail',
  intro: 'Além do sino, o sistema manda e-mail para quem edita os canais quando algo não pode esperar. O e-mail não leva dados do comprador.',
  soldWithoutStock: 'Vendido sem saldo',
  soldWithoutStockHint: 'Um pedido entrou, mas o estoque não cobre a venda.',
  shippingDeadline: 'Prazo de despacho vencendo',
  shippingDeadlineHint: 'Um pedido está perto de perder o prazo para despachar.',
} as const

/** Frase do chip no formato do cartão: "{Canal} — {apelido}: Atenção, motivo". Usada só para o rótulo de acessibilidade. */
export const summaryLabel = (a: { channelName: string; name: string }) => `${a.channelName} — ${a.name}`
