import { ApiError } from '@/api/http'

/**
 * "Conectar conta" (MKT-00b1, telas §5): textos e a tabela de erros da volta. A pessoa vê "Conectar conta" e "Ir para o {canal}"; nenhuma mensagem mostra
 * token, código de autorização nem resposta do canal (o servidor já devolve o texto da tela; aqui só se escolhe a ação).
 */
export const goTo = (channel: string) => `Ir para o ${channel}`

/** Linha do cartão do canal no passo 1 (MKT-01a CA 13): para onde a pessoa vai e que nada muda nos anúncios. */
export const cardHint = (channel: string) => `Você será levado ao ${channel} para autorizar. Nada é alterado nos seus anúncios.`

export const beforeYouGo = (channel: string) =>
  `Você será levado ao ${channel} para autorizar. Nada é alterado nos seus anúncios. Use o usuário principal da conta de vendedor e o mesmo navegador; depois você volta para cá.`

export const WHAT_IT_DOES = [
  'Ler os anúncios e os pedidos da conta.',
  'Enviar estoque e preço só depois que você ligar cada chave.',
] as const

export const OTHER_SYSTEM_WARNING = 'Desligue lá antes de ligar aqui.'

export const SMALL_SCREEN_HINT = 'A conexão funciona no celular, mas é mais confortável no computador.'

/** Ação oferecida depois de um erro da volta. */
export type ReturnAction = 'restart' | 'retry' | 'open-account' | 'other-account' | 'back'

export interface ReturnProblem {
  message: string
  actions: ReturnAction[]
  accountId?: string
}

export const ACTION_LABEL: Record<ReturnAction, string> = {
  restart: 'Começar de novo',
  retry: 'Tentar de novo',
  'open-account': 'Abrir a conta',
  'other-account': 'Usar outra conta',
  back: 'Voltar às contas',
}

export const DENIED = 'A autorização não foi concluída. Nada foi conectado.'
/** O canal voltou com erro que não é a recusa da pessoa (MKT-01a CA 10): o caso mais comum é entrar com usuário colaborador. */
export const CHANNEL_ERROR = 'A autorização não foi concluída. Nada foi conectado. Entre no canal com o usuário principal da conta de vendedor e tente de novo.'

/** A mensagem da volta com erro: a recusa da pessoa ou o erro genérico do canal (o código do canal nunca chega aqui, só o neutro). */
export const deniedMessage = (error?: string) => (error === 'access_denied' ? DENIED : CHANNEL_ERROR)
export const MISSING = 'O link de volta veio incompleto. Nada foi conectado.'
const RATE_LIMITED = 'Muitas tentativas seguidas. Espere um minuto e tente de novo.'
const GENERIC = 'Não foi possível concluir a conexão. Nada foi conectado. Tente de novo.'

/** O que a tela de retorno mostra para cada erro da tabela (telas §5). O texto vem do servidor quando é um dos códigos conhecidos. */
export function returnProblem(error: unknown): ReturnProblem {
  if (!(error instanceof ApiError)) return { message: GENERIC, actions: ['retry'] }
  if (error.status === 429) return { message: RATE_LIMITED, actions: ['retry'] }
  const message = error.message
  switch (error.code) {
    case 'invalid_state':
      return { message, actions: ['restart'] }
    case 'account_already_connected': {
      const id = typeof error.data.accountId === 'string' ? error.data.accountId : undefined
      return { message, actions: id ? ['open-account'] : ['back'], accountId: id }
    }
    case 'seller_in_other_company':
    case 'seller_not_supported':
      // MKT-01a CA 11: conta de outro país; nada foi conectado e a pessoa pode usar outra conta.
      return { message, actions: ['other-account'] }
    case 'other_seller_account':
      // Reautorizar com outra conta do canal (MKT-00b2 CA 16): nada mudou; a pessoa volta e reautoriza com a conta certa.
      return { message, actions: ['back'] }
    case 'channel_app_unavailable':
    case 'channel_app_refused':
    case 'use_platform_host':
    case 'platform_host_missing':
      return { message, actions: ['back'] }
    case 'not_account_owner':
    case 'authorization_failed':
    case 'channel_unavailable':
    case 'connection_failed':
    case 'connector_url_invalid':
      return { message, actions: ['retry'] }
    default:
      return { message: GENERIC, actions: ['retry'] }
  }
}

/** Lê a volta do canal: o código, o state e o canal, ou o erro que o canal mandou (a pessoa recusou ou fechou). */
export function readReturn(search: string): { channel?: string; code?: string; state?: string; denied: boolean; error?: string } {
  const params = new URLSearchParams(search)
  const value = (key: string) => {
    const v = params.get(key)
    return v && v.length <= 2048 ? v : undefined
  }
  return { channel: value('channel'), code: value('code'), state: value('state'), denied: params.has('error'), error: value('error') }
}

export const APP_NOT_READY = (channel: string) =>
  `O ${channel} ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu.`

/** Leva o navegador à tela de autorização do canal. Separado para o teste trocar. */
export const navigation = { assign: (url: string) => window.location.assign(url) }
