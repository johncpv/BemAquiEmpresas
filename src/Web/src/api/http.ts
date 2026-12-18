import { getAccessToken, setAccessToken, trackPermVersion } from './session'
import { requestStepUp, STEP_UP_URL, TWO_FACTOR_REQUIRED } from './step-up'

/** Erro da API no formato ProblemDetails (RFC 9457) com code e errors por campo (FND-07). */
export class ApiError extends Error {
  readonly status: number
  readonly code?: string
  readonly fields: Record<string, string[]>
  /** Extensões do ProblemDetails além de code e errors (ex.: existingId no 409 party_exists). */
  readonly data: Record<string, unknown>

  constructor(status: number, problem: { detail?: string; title?: string; code?: string; errors?: Record<string, string[]>; [key: string]: unknown }) {
    super(problem.detail ?? problem.title ?? 'Não foi possível concluir a operação.')
    this.status = status
    this.code = problem.code
    this.fields = problem.errors ?? {}
    this.data = problem
  }
}

const REFRESH = '/api/v1/auth/refresh'
let refreshing: Promise<boolean> | null = null

/** Falha passageira do refresh (rede, 408, 429 do limite de /api/v1/auth, 5xx): a sessão pode estar boa, vale tentar de novo. */
const transient = (status: number) => status === 408 || status === 429 || status >= 500

/** Espera antes da segunda tentativa: o Retry-After do 429, no máximo 3 s; sem ele, 1 s. */
function retryDelay(response: Response | null): number {
  const seconds = Number(response?.headers.get('Retry-After'))
  return Number.isFinite(seconds) && seconds > 0 ? Math.min(seconds, 3) * 1000 : 1000
}

async function postRefresh(): Promise<Response | null> {
  try {
    return await fetch(REFRESH, { method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF': '1' } })
  } catch {
    return null
  }
}

/**
 * Renova a sessão pelo cookie de refresh (HttpOnly). Uma única ida por vez para o app inteiro (FND-09c CA 3): o guarda de rota, a
 * retomada ao abrir a página e o 401 de qualquer chamada esperam a mesma promessa. Antes eram três chamadores com travas
 * separadas, e cada carga de página fazia dois POST /auth/refresh, gastando em dobro o limite de /api/v1/auth (20 por minuto por
 * IP e tenant); o 429 levava ao login com a sessão válida. Falha passageira tenta de novo uma vez; a recusa do servidor
 * (422 auth.session_expired) não.
 */
export function renewSession(): Promise<boolean> {
  refreshing ??= (async () => {
    let response = await postRefresh()
    if (!response || transient(response.status)) {
      await new Promise((resolve) => setTimeout(resolve, retryDelay(response)))
      response = await postRefresh()
    }

    if (!response?.ok) return false
    const body = (await response.json().catch(() => ({}))) as { accessToken?: string }
    setAccessToken(body.accessToken ?? null)
    return !!body.accessToken
  })().finally(() => {
    refreshing = null
  })
  return refreshing
}

/** Mensagem do kit quando a rede cai (PRD-03b CA 3): nada fica guardado para enviar depois (ADR 0026 §6). */
export const OFFLINE_MESSAGE = 'Sem conexão. Esta ação precisa de rede.'
export const OFFLINE_CODE = 'offline'

/** No app do operador, sem sessão volta à entrada do tablet (/fab/entrar: lista de nomes e PIN), não ao login do backoffice. */
export const FAB_ENTRY = '/fab/entrar'

/** Sem sessão: vai para o login (do tenant ou da plataforma) guardando a rota para voltar depois. */
export function redirectToLogin(login = '/entrar'): void {
  setAccessToken(null)
  // Caixa do PDV (PDV-01 CA 11): sem sessão, o /pdv volta à lista de operadores dele, nunca ao login da retaguarda.
  if (login === '/entrar' && window.location.pathname.startsWith('/pdv')) return
  if (login === '/entrar' && window.location.pathname.startsWith('/fab')) {
    if (!window.location.pathname.startsWith(FAB_ENTRY)) window.location.assign(FAB_ENTRY)
    return
  }

  const back = window.location.pathname + window.location.search
  if (!window.location.pathname.startsWith(login)) window.location.assign(login + '?volta=' + encodeURIComponent(back))
}

const PLATFORM = '/api/v1/platform/'

/** API do quiosque (TV): sem refresh nem login no 401; a TV mostra o estado da tela (ADR 0030). */
export const isKioskUrl = (url: string) => url.startsWith('/api/v1/kiosk/')

/** Sincronização do caixa (PDV-01, ADR 0048): a sessão é o aparelho (cookie __Host-bq_pos + assinatura), nunca o token de um usuário; 401 não leva ao login. */
export const isDeviceUrl = (url: string) => url.startsWith('/api/v1/pos/sync/')

async function send(url: string, options: RequestInit): Promise<Response> {
  const headers = new Headers(options.headers)
  const token = getAccessToken()
  // Painel da TV (PNL-01a): a sessão é o cookie __Host-bq_kiosk; o token de um usuário nunca vai para a API do quiosque.
  if (token && !isKioskUrl(url) && !isDeviceUrl(url)) headers.set('Authorization', 'Bearer ' + token)
  // As rotas do PIN (GET /auth/pin/users) também exigem o X-CSRF: o navegador não manda Origin num GET da mesma origem.
  if ((options.method && options.method !== 'GET') || url.startsWith('/api/v1/auth/')) headers.set('X-CSRF', '1')
  try {
    return await fetch(url, { ...options, headers, credentials: 'same-origin' })
  } catch (error) {
    if (error instanceof DOMException && error.name === 'AbortError') throw error
    throw new ApiError(0, { code: OFFLINE_CODE, detail: OFFLINE_MESSAGE })
  }
}

/** Uma ida à API com o refresh silencioso no 401; devolve a resposta e o corpo já lido. */
async function exchange(url: string, options: RequestInit): Promise<{ response: Response; body: unknown }> {
  let response = await send(url, options)
  // Plataforma (FND-13): a sessão é o cookie do super admin, sem refresh; 401 leva ao login da plataforma.
  if (response.status === 401 && url.startsWith(PLATFORM) && !url.startsWith(PLATFORM + 'auth/')) {
    redirectToLogin('/plataforma/entrar')
  } else if (response.status === 401 && !url.startsWith('/api/v1/auth/') && !url.startsWith(PLATFORM) && !isKioskUrl(url) && !isDeviceUrl(url)) {
    if (await renewSession()) {
      response = await send(url, options)
    }

    if (response.status === 401) {
      redirectToLogin()
    }
  }

  trackPermVersion(response.headers.get('X-Perm-Version'))
  const text = response.status === 204 ? '' : await response.text()
  // Corpo vazio vira null, não undefined: o TanStack Query trata undefined como erro ("Query data cannot be undefined"),
  // e a tela mostrava "Não foi possível carregar" quando o recurso existe mas ainda está vazio (ex.: título sem forma de pagamento).
  return { response, body: text ? JSON.parse(text) : null }
}

/**
 * Mutator único do Orval (CLAUDE.md: nenhum fetch à mão fora daqui). Mesma origem, token em memória, anti-CSRF, refresh
 * silencioso no 401 e ProblemDetails convertido em ApiError. No 403 two_factor_required (BNK-01a CA 1), abre o passo
 * "Confirme o código" e, confirmado, repete a mesma requisição uma vez (a recusa não gravou nada).
 */
export async function apiFetch<T>(url: string, options: RequestInit = {}): Promise<T> {
  let result = await exchange(url, options)
  const problem = (result.body ?? {}) as { code?: string; enrolled?: boolean }
  if (result.response.status === 403 && problem.code === TWO_FACTOR_REQUIRED && url !== STEP_UP_URL && (await requestStepUp(problem.enrolled === true))) {
    result = await exchange(url, options)
  }

  const { response, body } = result

  if (!response.ok) {
    throw new ApiError(response.status, (body ?? {}) as ConstructorParameters<typeof ApiError>[1])
  }

  return body as T
}

export default apiFetch

/** Nome do arquivo no Content-Disposition (`filename*=UTF-8''...` antes de `filename=`); nulo sem o cabeçalho ou sem o nome. */
export function dispositionFileName(header: string | null): string | null {
  if (!header) return null
  const parts = header.split(';').map((part) => part.trim())
  const unquote = (value: string) => (value.length > 1 && value.startsWith('"') && value.endsWith('"') ? value.slice(1, -1) : value)
  const extended = parts.find((part) => part.toLowerCase().startsWith('filename*='))
  if (extended) {
    const value = unquote(extended.slice('filename*='.length))
    const marker = value.indexOf("''")
    try {
      const decoded = decodeURIComponent(marker >= 0 ? value.slice(marker + 2) : value).trim()
      if (decoded) return decoded
    } catch {
      // codificação inválida: segue para o filename simples
    }
  }

  const plain = parts.find((part) => part.toLowerCase().startsWith('filename='))
  const name = plain ? unquote(plain.slice('filename='.length)).trim() : ''
  return name || null
}

/**
 * Baixa um arquivo autenticado (ex.: comprovante da OP) e oferece para salvar com o nome dado. No 403 two_factor_required (ex.: exportar o arquivo
 * do configurador, CFG-02e), abre o passo "Confirme o código" e, confirmado, repete o download uma vez. Com `serverFileName`, o nome vem do
 * Content-Disposition da resposta (ex.: o roteiro da ITG-06 com o apelido da conta) e o nome dado fica só para quando o cabeçalho não vier.
 */
export async function apiDownload(url: string, fileName: string, options: { serverFileName?: boolean } = {}): Promise<void> {
  let response = await send(url, {})
  if (response.status === 401 && (await renewSession())) response = await send(url, {})
  if (response.status === 403) {
    const problem = (await response.clone().json().catch(() => ({}))) as { code?: string; enrolled?: boolean }
    if (problem.code === TWO_FACTOR_REQUIRED && (await requestStepUp(problem.enrolled === true))) response = await send(url, {})
  }

  if (!response.ok) {
    const text = await response.text()
    throw new ApiError(response.status, (text ? JSON.parse(text) : {}) as ConstructorParameters<typeof ApiError>[1])
  }

  const href = URL.createObjectURL(await response.blob())
  const link = document.createElement('a')
  link.href = href
  link.download = (options.serverFileName ? dispositionFileName(response.headers.get('Content-Disposition')) : null) ?? fileName
  link.click()
  URL.revokeObjectURL(href)
}

/** Arquivo autenticado como endereço local (blob:) para abrir na tela, ex.: desenho da OS no app do operador (PRD-03a CA 6). */
export async function apiBlobUrl(url: string): Promise<string> {
  let response = await send(url, {})
  if (response.status === 401 && (await renewSession())) response = await send(url, {})
  if (!response.ok) {
    const text = await response.text()
    throw new ApiError(response.status, (text ? JSON.parse(text) : {}) as ConstructorParameters<typeof ApiError>[1])
  }

  return URL.createObjectURL(await response.blob())
}