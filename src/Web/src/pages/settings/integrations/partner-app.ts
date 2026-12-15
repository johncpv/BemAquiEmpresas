import { useNavigation } from '@/navigation/navigation-context'
import type { StatusTone } from '@/components/ui/status-chip'
import { formatDateTime, formatInstantDate } from '@/lib/format'

/** Descrição do módulo para a tela "não liberada" (INT-06b CA 21): o catálogo do servidor é de quem administra, esta é a frase da tela. */
/** Formato do client_id do parceiro (o mesmo do servidor, PartnerAppRules): id fora dele nem é consultado. */
export const PARTNER_CLIENT_ID_PATTERN = /^[a-z0-9][a-z0-9._-]{2,39}$/

export const PARTNER_APPS_MODULE = { name: 'Aplicativos parceiros', description: 'Liga o ERP a aplicativos parceiros homologados pelo BemAqui.' }

/** Código do módulo dos aplicativos parceiros (o mesmo do ModuleCatalog). */
export const PARTNER_APPS_CODE = 'partner_apps'

export const ONLY_OWNER_TEXT = 'Só o Proprietário pode conectar ou desconectar um aplicativo.'

/** Conexão como a lista e a página a recebem (um recorte do AppConnectionView gerado). */
export interface CardConnection {
  status: string
  reason: string
  grantorName?: string | null
  connectedAt: string
  reconsentDueAt: string
  lastUsedAt?: string | null
  canGain?: readonly { text: string }[] | null
}

export type CardBand = 'warn' | 'crit' | null

/** Ação que resolve a situação (CA 14): uma só por situação. */
export type CardAction = 'connect' | 'reconnect' | 'reauthorize' | 'disconnect' | 'none'

export interface CardState {
  chip: string
  tone: StatusTone
  support: string
  /** Faixa lateral do cartão: âmbar em risco, vermelha em crítico (por token). */
  band: CardBand
  action: CardAction
}

/**
 * Chip, tom, linha de apoio, faixa e a ação de cada situação do aplicativo (INT-06b CA 4 e 14): função única, usada na lista e na página do parceiro. O
 * aplicativo suspenso pela plataforma vence qualquer situação da conexão; o motivo escrito pela plataforma nunca chega aqui (texto fixo).
 */
export function appCardState(app: { appStatus: string; connection?: CardConnection | null }, name = 'aplicativo'): CardState {
  const c = app.connection ?? null
  const live = c !== null && (c.status === 'Active' || c.status === 'Suspended')
  if (app.appStatus === 'Suspended') {
    return { chip: 'Suspenso pelo BemAqui', tone: 'crit', support: 'O BemAqui pausou este aplicativo. Ele não lê nem envia dados.', band: 'crit', action: live ? 'disconnect' : 'none' }
  }
  if (!c) return { chip: 'Não conectado', tone: 'neutral', support: 'Pronto para conectar.', band: null, action: 'connect' }
  if (c.status === 'Active') {
    const gain = c.canGain && c.canGain.length > 0
    return {
      chip: 'Conectado',
      tone: 'ok',
      support: gain ? 'Há acessos novos para autorizar.' : `Conectado em ${formatInstantDate(c.connectedAt)} por ${c.grantorName ?? 'um Proprietário'}`,
      band: null,
      action: 'disconnect',
    }
  }
  if (c.status === 'Suspended') {
    return {
      chip: 'Precisa autorizar de novo',
      tone: 'warn',
      support: c.reason === 'GrantorInactive' ? 'Quem autorizou perdeu o acesso.' : `A autorização venceu em ${formatInstantDate(c.reconsentDueAt)}.`,
      band: 'warn',
      action: 'reauthorize',
    }
  }
  if (c.reason === 'CredentialReuse') {
    return { chip: 'Desconectado por segurança', tone: 'crit', support: `O ${name} usou uma credencial antiga.`, band: 'crit', action: 'reconnect' }
  }
  // INT-11 CA 18: o BemAqui retirou o aplicativo da empresa; liberado de novo, a conexão antiga não volta e começa do zero.
  if (c.reason === 'ReleaseWithdrawn') return { chip: 'Não conectado', tone: 'neutral', support: 'Pronto para conectar.', band: null, action: 'connect' }
  return { chip: 'Não conectado', tone: 'neutral', support: 'Pronto para conectar.', band: null, action: 'reconnect' }
}

/** O texto de situação da página (CA 14): o que houve, com uma ação. Sem situação fora do normal, null. */
export function situationText(app: { appStatus: string; connection?: CardConnection | null }, name: string): string | null {
  const c = app.connection ?? null
  if (app.appStatus === 'Suspended') {
    return 'O BemAqui pausou este aplicativo. Ele não lê nem envia dados, e os avisos ficam guardados até a volta. Fale com o suporte do BemAqui.'
  }
  if (c?.status === 'Suspended') {
    return c.reason === 'GrantorInactive'
      ? `${c.grantorName ?? 'Quem autorizou'}, que autorizou, perdeu o acesso ao ERP. O ${name} está parado até um Proprietário autorizar de novo. Nada foi apagado.`
      : `A autorização venceu em ${formatInstantDate(c.reconsentDueAt)}. O ${name} está parado até um Proprietário autorizar de novo.`
  }
  if (c?.status === 'Revoked' && c.reason === 'CredentialReuse') return `O ${name} usou uma credencial antiga e foi desconectado. Conecte de novo.`
  return null
}

/** "O {aplicativo} pode ganhar: A · B" (CA 15); sem nada, null. */
export function partnerGainText(name: string, items: readonly { text: string }[] | null | undefined): string | null {
  return items && items.length > 0 ? `O ${name} pode ganhar: ${items.map((i) => i.text).join(' · ')}` : null
}

/** Volta do aplicativo com `?conectado=1` (CA 12): a mesma convenção do Conecta. */
export function returnedFromApp(search: string): boolean {
  const value = new URLSearchParams(search).get('conectado')
  return value === '1' || value === '"1"'
}

/** Espera pela troca do código (CA 12): consulta de novo a cada 2 s, até 5 vezes. */
export const FINISHING_INTERVAL_MS = 2000
export const FINISHING_MAX_TRIES = 5

/** Iniciais do nome para o cartão sem logo (até duas letras). */
export function initialsOf(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean)
  const letters = words.length > 1 ? words[0][0] + words[words.length - 1][0] : (words[0] ?? '').slice(0, 2)
  return letters.toUpperCase()
}

/** "Último uso em dd/mm/aaaa hh:mm", quando houver. */
export function lastUseText(value: string | null | undefined): string | null {
  return value ? `Último uso em ${formatDateTime(value)}` : null
}

/** Pode conectar e desconectar um parceiro: os dois, `settings.edit` e `partner_apps.edit` (CA 8). */
export function useCanManagePartners(): boolean {
  const { all } = useNavigation()
  const has = (code: string, action: string) => {
    const m = all.find((x) => x.code === code)
    return !!m && !m.locked && m.actions.includes(action)
  }
  return has('settings', 'edit') && has(PARTNER_APPS_CODE, 'edit')
}

/** Link do aplicativo na lista: o do Conecta leva à página dele; o do parceiro, à dele (`path` vem do servidor). */
export function appHref(app: { kind: string; path: string; clientId: string }): string {
  return app.kind === 'first_party' ? '/app/configuracoes/integracoes/conecta' : `/app/configuracoes/integracoes/aplicativos/${encodeURIComponent(app.clientId)}`
}
