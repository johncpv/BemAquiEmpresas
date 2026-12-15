import { CircleCheck, CirclePause, Lock, TriangleAlert, Unplug, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'

/** Motivo mostrado quando o módulo do canal está desligado (MKT-00a CA 17): a mensagem padrão do sistema. */
export const NOT_RELEASED_REASON = 'Funcionalidade não liberada nessa versão do sistema.'

/** Conta como a tela a mostra: "{Canal} — {apelido}" (CA 19). */
export const accountTitle = (a: { channelName: string; name: string }) => `${a.channelName} — ${a.name}`

interface Look { tone: StatusTone; label: string; Icon: LucideIcon }

const LOOKS: Record<string, Look> = {
  Connected: { tone: 'ok', label: 'Conectada', Icon: CircleCheck },
  AccessExpired: { tone: 'warn', label: 'Acesso vencido', Icon: TriangleAlert },
  Paused: { tone: 'info', label: 'Pausada', Icon: CirclePause },
  Disconnected: { tone: 'neutral', label: 'Desconectada', Icon: Unplug },
}
const NOT_RELEASED: Look = { tone: 'neutral', label: 'Canal não liberado', Icon: Lock }

/** A situação que a tela mostra: "Canal não liberado" por cima da gravada (que não muda), "Pausada" só de pessoa. */
export function accountLook(a: { status: string; channelReleased: boolean }): Look {
  if (!a.channelReleased) return NOT_RELEASED
  return LOOKS[a.status] ?? { tone: 'neutral', label: a.status, Icon: CircleCheck }
}

export const CHANNEL_DICAS = {
  conta: 'A conta de vendedor que a empresa já tem no canal de venda. O sistema só a acompanha: quem vende e recebe continua sendo você.',
  acessoVencido: 'A permissão que o canal deu ao sistema acabou. Os pedidos e o estoque ficam parados até a conta ser reautorizada.',
} as const

export const EMPTY_ACCOUNTS = 'Nenhuma conta conectada. Conecte a conta que você já tem no marketplace para receber os pedidos e manter o estoque certo.'
export const ACCOUNTS_ERROR = 'Não foi possível carregar as contas. Tente de novo; se continuar, veja a Saúde da integração.'

/** Efeito de pausar e de retomar, dito na confirmação (CA 16). */
export const PAUSE_EFFECT = 'Enquanto a conta estiver pausada, o sistema não traz pedidos nem mexe no estoque e no preço do canal.'
export const RESUME_EFFECT = 'O que aconteceu no canal enquanto a conta esteve pausada será importado ao retomar.'

/** "Desconectar" (MKT-00b2 CA 18): o efeito dito na confirmação. */
export const DISCONNECT_EFFECT = 'Os pedidos novos não serão importados e os anúncios deixam de receber estoque e preço. Pedidos e vínculos ficam guardados.'

/** Aviso de validade perto do fim (CA 9). */
export const accessEnding = (days: number) => `O acesso à conta vence em ${days} ${days === 1 ? 'dia' : 'dias'}.`

/** O aplicativo do canal pausado pela plataforma (CA 10 e 11): não é problema da conta. */
export const channelUnavailable = (channel: string) =>
  `O ${channel} está temporariamente indisponível no BemAqui. Não é um problema da sua conta e você não precisa fazer nada.`

/** Conta copiada de outro ambiente (S-6). */
export const OTHER_ENVIRONMENT = 'Esta conta foi conectada em outro ambiente. Reautorize para usar aqui.'
