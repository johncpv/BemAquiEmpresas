import { createHash, createHmac, randomBytes, randomInt, randomUUID, timingSafeEqual } from 'node:crypto'
import { createServer, type IncomingMessage, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import type { Page, Route } from '@playwright/test'
import type {
  AppConnectionView, AppScopeView, AuthorizeInspection, ConnectedAppPage, ConnectStart, IntegrationCharge, IntegrationChargeSummary, IntegrationConnectionView,
  IntegrationCustomer, IntegrationIdentityChallenge, IntegrationIdentityVerification, IntegrationOrder, IntegrationProduct, IntegrationProductPage, IntegrationQuoteRequest,
  IntegrationWhatsAppMessage, IntegrationWhatsAppOptOutChange, IntegrationWhatsAppOptOutPage, IntegrationWhatsAppOptOutResult, IntegrationWhatsAppStatusResult,
  MyPermissionsResponse, OAuthTokenResponse, OutboundDeliveryDetail, OutboundDeliveryList, OutboundDeliveryRow, OutboundSecretRotation, OutboundTestResult,
  OutboundWebhookSummary, PagedListOfIntegrationWhatsAppMessageRef, QuotePage, QuoteSummary, SalesOrderListItem, SalesOrderListPage, WhatsAppOptOutView,
  WhatsAppSettingsView,
} from '../src/api/generated/model'
import { allModules, json } from './mock-api'

/**
 * ATD-99 CA 1: backend em memória do lado do ERP para os E2E de fechamento da F2 (Conecta ↔ BemAqui Empresas), no molde do partner-api.ts da INT-99.
 *
 * O E2E do front roda contra o Vite, sem Host nem banco (ADR 0009): as telas falam com rotas simuladas por `page.route`, e as regras reais (OAuth com PKCE,
 * idempotência, assinatura dos avisos, opt-out, pedido do aplicativo) estão nos testes .NET. Aqui o mesmo estado atende:
 * - as telas do ERP (Conecta, autorizar, Avisos enviados, WhatsApp, Pedidos e Orçamentos), pelo `mockApi`;
 * - o Conecta falso, por HTTP de verdade (servidor local do Node): pareamento, troca do código, renovação, revogação e a API `integration-v1`;
 * - o recebedor de avisos do Conecta falso, que confere a assinatura `v1=` como o `ErpEventSignatureVerifier` (inclusive os vetores compartilhados);
 * - o Inter falso, que emite o boleto com Pix e avisa o pagamento (o papel do banco na cobrança do pedido).
 *
 * Dados fictícios: empresa de teste, clientes, telefones e documentos de exemplo, domínio .example; os segredos nascem na hora e não saem do processo do teste.
 */

type Handler = (route: Route) => Promise<void> | void

/** O Conecta do teste. O endereço não existe: o navegador é atendido por {@link routeConectaSite}. */
export const CONECTA = {
  clientId: 'conecta',
  name: 'Conecta',
  origin: 'https://conecta-teste.example',
  redirectUri: 'https://conecta-teste.example/erp/retorno',
  accountLabel: 'Atendimento Exemplo',
} as const

/** A empresa de teste (fictícia) do lado do ERP. */
export const COMPANY = { key: 'empresa-teste-exemplo', name: 'Empresa de Teste Exemplo' } as const

/** Código do autenticador aceito pelo backend simulado (2FA de teste; não é segredo). */
export const TOTP = '123456'

/** Telefone de TESTE fictício que recebe o WhatsApp do ERP pelo Conecta (ATD-06a). */
export const TEST_PHONE = '+5511900000101'

/** Clientes fictícios: um identificado pelo telefone da conversa, outro só pelo documento e pelo código. */
export const CUSTOMERS = {
  byPhone: {
    id: '0197b000-0000-7000-8000-00000000c001', kind: 'PJ', name: 'Padaria Exemplo Ltda', document: '11222333000181', phone: TEST_PHONE, email: 'compras@padaria.example',
    city: 'São Paulo', state: 'SP', phoneSetByApp: false,
  },
  byCode: {
    id: '0197b000-0000-7000-8000-00000000c002', kind: 'PF', name: 'Maria Exemplo da Silva', document: '12345678909', phone: '+5511900000202', email: 'maria@cliente.example',
    city: 'Campinas', state: 'SP', phoneSetByApp: false,
  },
} as const

export const PRODUCT: IntegrationProduct = {
  id: '0197b000-0000-7000-8000-00000000f001', code: 'POL-100', gtin: null, description: 'Polia de exemplo 100 mm', unit: 'UN', price: 125.5, priceListId: 'tabela-1',
  priceListVersion: 3, available: 40,
}

const SCOPES: AppScopeView[] = [
  { scope: 'parties.view', text: 'Ver clientes' },
  { scope: 'parties.create', text: 'Cadastrar clientes' },
  { scope: 'catalog.view', text: 'Ver produtos e preços' },
  { scope: 'sales.view', text: 'Ver pedidos' },
  { scope: 'sales.create', text: 'Criar e confirmar pedidos' },
  { scope: 'sales.edit', text: 'Cobrar e cancelar pedidos' },
  { scope: 'finance.view', text: 'Ver cobranças e boletos' },
  { scope: 'quotes.create', text: 'Abrir pedidos de orçamento' },
  { scope: 'conecta.send_whatsapp', text: 'Mandar WhatsApp em nome do ERP' },
]

const EVENT_LABELS: Record<string, string> = {
  ping: 'Teste',
  'app.disconnected': 'Desconectado',
  'sales_order.created': 'Pedido criado',
  'sales_order.paid': 'Pedido pago',
  'billing_slip.issued': 'Boleto emitido',
  'billing_slip.paid': 'Boleto pago',
  'whatsapp_opt_out.changed': 'Saída do WhatsApp',
}

export interface Reply {
  status: number
  body?: unknown
  raw?: Buffer
  contentType?: string
}

interface Req {
  method: string
  path: string
  query: URLSearchParams
  headers: Record<string, string>
  raw: string
  body: unknown
}

interface Connection {
  id: string
  accessToken: string
  refreshToken: string
  webhookSecret: string
  previousSecret: string | null
  previousValidUntil: string | null
  scopes: string[]
  accountLabel: string | null
  connectedAt: string
  lastUsedAt: string | null
  status: 'Active' | 'Revoked'
  reason: string
  reasonText: string
  revokedAt: string | null
}

interface WaMessage {
  id: string
  to: string
  template: string
  variables: IntegrationWhatsAppMessage['variables']
  status: 'Pending' | 'Sent' | 'Delivered' | 'Read' | 'Failed' | 'Cancelled'
  error: string | null
  providerMessageId: string | null
  createdAt: string
  notAfter: string
}

interface OptOutChange {
  id: string
  to: string
  action: 'stop' | 'resume'
  category: string
  origin: 'erp' | 'conecta'
  occurredAt: string
}

interface Delivery {
  row: OutboundDeliveryRow
  body: string
  resource: string
}

const now = () => new Date().toISOString()
const today = () => now().slice(0, 10)
const round2 = (v: number) => Math.round(v * 100) / 100
const b64url = (buf: Buffer) => buf.toString('base64').replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '')
const digits = (s: string) => s.replace(/\D/g, '')
const problem = (status: number, code: string, title: string, extra: Record<string, unknown> = {}): Reply => ({ status, body: { status, code, title, detail: title, ...extra } })
const maskPhone = (phone: string) => `(**) *****-${digits(phone).slice(-4)}`
const maskEmail = (email: string) => `${email[0]}***@${email.split('@')[1][0]}***.example`
const maskDocument = (doc: string) => (doc.length === 14 ? `**.${doc.slice(2, 5)}.${doc.slice(5, 8)}/${doc.slice(8, 12)}-**` : `***.${doc.slice(3, 6)}.${doc.slice(6, 9)}-**`)

/** HMAC-SHA256 de "{timestamp}.{corpo}" em hex minúsculo, como o `OutboundWebhookSigner` do ERP. */
export function signature(secret: string, timestamp: string, raw: string) {
  return 'v1=' + createHmac('sha256', secret).update(`${timestamp}.${raw}`, 'utf8').digest('hex')
}

/**
 * O recebedor do Conecta (`ErpEventSignatureVerifier`, ATD-01 CA 15): aceita se algum `v1=` do cabeçalho casa, em tempo constante, com algum segredo aceito
 * (o atual e, na sobreposição da troca, o anterior) e se a hora está na janela de 5 minutos.
 */
export function verifyNotice(secrets: readonly string[], timestamp: string, raw: string, header: string, nowSeconds = Date.now() / 1000): boolean {
  if (!timestamp || !/^\d+$/.test(timestamp) || Math.abs(nowSeconds - Number(timestamp)) > 300) return false
  const offered = header.split(',').map((v) => Buffer.from(v.trim()))
  return secrets.some((secret) => {
    const expected = Buffer.from(signature(secret, timestamp, raw))
    return offered.some((b) => b.length === expected.length && timingSafeEqual(b, expected))
  })
}

function readBody(request: IncomingMessage): Promise<string> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = []
    request.on('data', (c: Buffer) => chunks.push(c))
    request.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')))
    request.on('error', reject)
  })
}

const headersOf = (request: IncomingMessage) =>
  Object.fromEntries(Object.entries(request.headers).map(([k, v]) => [k.toLowerCase(), Array.isArray(v) ? v.join(',') : v ?? '']))

/** Corpo do pedido simulado das telas, sem quebrar quando vem vazio. */
function postData(route: Route): Record<string, unknown> {
  try {
    return (route.request().postDataJSON() as Record<string, unknown> | null) ?? {}
  } catch {
    return {}
  }
}

/** O Inter falso: emite o boleto com Pix e, no pagamento, avisa o ERP (no real, o webhook do Inter ao ERP). */
export class FakeInter {
  slips = new Map<string, { id: string; amount: number; dueDate: string; digitableLine: string; pix: string; paid: boolean }>()
  onPaid: ((slipId: string) => Promise<void>) | null = null

  issue(amount: number, dueDate: string) {
    const id = randomUUID()
    const digitableLine = `07790.00116 ${String(randomInt(10000, 99999))}.${String(randomInt(100000, 999999))} 00000.000000 1 ${String(Math.round(amount * 100)).padStart(10, '0')}`
    const slip = { id, amount, dueDate, digitableLine, pix: `00020126580014br.gov.bcb.pix0136teste-${id.slice(0, 8)}5204000053039865802BR6009SAO PAULO`, paid: false }
    this.slips.set(id, slip)
    return slip
  }

  /** O pagamento do boleto (Pix ou código de barras), como a simulação de pagamento do Inter. */
  async pay(slipId: string) {
    const slip = this.slips.get(slipId)
    if (!slip) throw new Error('boleto inexistente no Inter falso')
    slip.paid = true
    await this.onPaid?.(slipId)
  }
}

/** O ERP da empresa de teste com o Conecta: conexão, clientes, pedidos, cobranças, orçamentos, WhatsApp, opt-out e os avisos enviados. */
export class ConectaErp {
  /** O segredo do cliente `conecta` (no real, configuração do ambiente). Gerado a cada teste. */
  readonly clientSecret = 'conecta_test_' + randomBytes(16).toString('hex')
  readonly inter = new FakeInter()
  connections: Connection[] = []
  /** O código de pareamento que o ERP recebeu na tela (o ERP só confere o formato). */
  lastPairing: string | null = null
  private intent: string | null = null
  private pendingCode: { code: string; challenge: string; redirectUri: string; scope: string; accountLabel: string | null } | null = null
  private idempotency = new Map<string, { hash: string; reply: Reply }>()
  orders = new Map<string, IntegrationOrder>()
  charges = new Map<string, IntegrationCharge>()
  private challenges = new Map<string, { customerId: string; code: string; attemptsLeft: number }>()
  quotes: QuoteSummary[] = []
  whatsappEnabled = false
  messages: WaMessage[] = []
  optOuts: OptOutChange[] = []
  /** Telefones fora dos avisos do ERP pelo WhatsApp e quem tirou (ERP ou Conecta). */
  optedOut = new Map<string, 'erp' | 'conecta'>()
  deliveries: Delivery[] = []
  /** Para onde os avisos vão de verdade: o recebedor do Conecta falso. */
  webhookTarget: string | null = null
  secretRotatedAt: string | null = null
  private server: Server | null = null
  private sequence = 0

  constructor() {
    this.inter.onPaid = (slipId) => this.slipPaid(slipId)
  }

  get active(): Connection | null {
    return this.connections.find((c) => c.status === 'Active') ?? null
  }

  private next() {
    this.sequence += 1
    return this.sequence
  }

  // ───────────────────────────── Atalhos de preparo (fluxos que não testam a conexão) ─────────────────────────────

  /** Conexão ativa, como depois do pareamento, do consentimento com 2FA e da troca do código (o fluxo (a) faz isso pelas telas). */
  seedConnection(): OAuthTokenResponse {
    return this.openConnection(SCOPES.map((s) => s.scope), CONECTA.accountLabel)
  }

  // ───────────────────────────── Servidor HTTP do ERP para o Conecta ─────────────────────────────

  /** Sobe o servidor local que atende `/api/v1/oauth/token|revoke` e `/api/v1/integration/*`. Devolve o endereço base. */
  async listen(): Promise<string> {
    this.server = createServer((request, response) => {
      void readBody(request).then(async (raw) => {
        const url = new URL(request.url ?? '/', 'http://localhost')
        const headers = headersOf(request)
        const type = headers['content-type'] ?? ''
        const body = raw.length === 0 ? null : type.includes('application/x-www-form-urlencoded') ? Object.fromEntries(new URLSearchParams(raw)) : JSON.parse(raw)
        const reply = await this.handle({ method: request.method ?? 'GET', path: url.pathname, query: url.searchParams, headers, raw, body })
        if (reply.raw) {
          response.writeHead(reply.status, { 'content-type': reply.contentType ?? 'application/octet-stream' })
          response.end(reply.raw)
          return
        }
        response.writeHead(reply.status, { 'content-type': reply.status >= 400 ? 'application/problem+json' : 'application/json' })
        response.end(reply.body === undefined ? '' : JSON.stringify(reply.body))
      }).catch((e: unknown) => {
        response.writeHead(500, { 'content-type': 'application/problem+json' })
        response.end(JSON.stringify({ status: 500, code: 'internal', title: String(e) }))
      })
    })
    await new Promise<void>((resolve) => this.server!.listen(0, '127.0.0.1', resolve))
    return `http://127.0.0.1:${(this.server.address() as AddressInfo).port}`
  }

  async close() {
    await new Promise<void>((resolve) => (this.server ? this.server.close(() => resolve()) : resolve()))
  }

  private clientAuthenticated(req: Req) {
    const basic = Buffer.from((req.headers.authorization ?? '').replace(/^Basic /, ''), 'base64').toString('utf8')
    const [clientId, secret] = basic.split(':')
    return clientId === CONECTA.clientId && secret === this.clientSecret
  }

  private async handle(req: Req): Promise<Reply> {
    if (req.method === 'POST' && req.path === '/api/v1/oauth/token') return this.token(req)
    if (req.method === 'POST' && req.path === '/api/v1/oauth/revoke') return this.revokeByApp(req)
    if (!req.path.startsWith('/api/v1/integration/')) return problem(404, 'not_found', 'Rota inexistente.')
    // Sem conexão ativa (nunca conectou, desconectou ou revogou), toda chamada é 401, como sem token: nada fica pendente para o Conecta.
    const c = this.active
    if (!c || req.headers.authorization !== `Bearer ${c.accessToken}`) return problem(401, 'invalid_token', 'Token inválido ou vencido.')
    c.lastUsedAt = now()
    const route = this.routeFor(req)
    if (!route) return problem(404, 'not_found', 'Rota inexistente.')
    if (route.scope && !c.scopes.includes(route.scope)) return problem(403, 'insufficient_scope', 'A conexão não tem esse escopo.')
    if (!route.idempotent) return route.run()

    // Escrita com Idempotency-Key, por aplicativo + empresa (INT-04 CA 6): vale de uma conexão para a seguinte.
    const key = req.headers['idempotency-key']
    if (!key) return problem(400, 'idempotency_key_required', 'Mande o cabeçalho Idempotency-Key.')
    const hash = createHash('sha256').update(`${req.method} ${req.path}\n${req.raw}`).digest('hex')
    const seen = this.idempotency.get(key)
    if (seen) return seen.hash === hash ? seen.reply : problem(422, 'idempotency_key_reused', 'A chave já foi usada com outro corpo.')
    const reply = await route.run()
    if (reply.status < 500) this.idempotency.set(key, { hash, reply })
    return reply
  }

  /** A tabela de rotas da `integration-v1` que os fluxos usam, com o escopo de cada uma (como `integration-v1-routes.ts`). */
  private routeFor(req: Req): { scope: string | null; idempotent: boolean; run: () => Reply | Promise<Reply> } | null {
    const p = req.path.replace('/api/v1/integration', '')
    const body = (req.body ?? {}) as Record<string, unknown>
    const is = (method: string, pattern: RegExp) => (req.method === method ? pattern.exec(p) : null)
    let m: RegExpExecArray | null
    if (is('GET', /^\/connection$/)) return { scope: null, idempotent: false, run: () => ({ status: 200, body: this.connectionView() }) }
    if (is('GET', /^\/customers$/)) return { scope: 'parties.view', idempotent: false, run: () => this.searchCustomers(req.query) }
    if ((m = is('GET', /^\/customers\/([^/]+)$/))) { const id = m[1]; return { scope: 'parties.view', idempotent: false, run: () => this.customer(id) } }
    if ((m = is('POST', /^\/customers\/([^/]+)\/identity-challenges$/))) { const id = m[1]; return { scope: 'parties.view', idempotent: false, run: () => this.challenge(id, String(body.channel ?? '')) } }
    if ((m = is('POST', /^\/customers\/([^/]+)\/identity-challenges\/([^/]+)\/verify$/))) { const [, id, cid] = m; return { scope: 'parties.view', idempotent: false, run: () => this.verify(id, cid, String(body.code ?? '')) } }
    if ((m = is('GET', /^\/customers\/([^/]+)\/orders$/))) { const id = m[1]; return { scope: 'sales.view', idempotent: false, run: () => ({ status: 200, body: [...this.orders.values()].filter((o) => o.customerId === id) }) } }
    if ((m = is('GET', /^\/customers\/([^/]+)\/charges$/))) { const id = m[1]; return { scope: 'finance.view', idempotent: false, run: () => ({ status: 200, body: this.chargeSummaries(id) }) } }
    if ((m = is('GET', /^\/charges\/([^/]+)$/))) { const id = m[1]; return { scope: 'finance.view', idempotent: false, run: () => this.charge(id, req.query.get('customerId')) } }
    if ((m = is('GET', /^\/charges\/([^/]+)\/pdf$/))) { const id = m[1]; return { scope: 'finance.view', idempotent: false, run: () => this.chargePdf(id, req.query.get('customerId')) } }
    if (is('GET', /^\/products$/)) return { scope: 'catalog.view', idempotent: false, run: () => this.products(req.query.get('q') ?? '') }
    if (is('POST', /^\/orders$/)) return { scope: 'sales.create', idempotent: true, run: () => this.createOrder(body, req.raw) }
    if ((m = is('GET', /^\/orders\/([^/]+)$/))) { const id = m[1]; return { scope: 'sales.view', idempotent: false, run: () => this.order(id) } }
    if ((m = is('POST', /^\/orders\/([^/]+)\/confirm$/))) { const id = m[1]; return { scope: 'sales.create', idempotent: true, run: () => this.confirmOrder(id, body) } }
    if ((m = is('POST', /^\/orders\/([^/]+)\/charge$/))) { const id = m[1]; return { scope: 'sales.edit', idempotent: true, run: () => this.chargeOrder(id, body) } }
    if (is('POST', /^\/quote-requests$/)) return { scope: 'quotes.create', idempotent: true, run: () => this.quoteRequest(body) }
    if (is('GET', /^\/whatsapp-messages$/)) return { scope: 'conecta.send_whatsapp', idempotent: false, run: () => this.pendingMessages(req.query) }
    if ((m = is('GET', /^\/whatsapp-messages\/([^/]+)$/))) { const id = m[1]; return { scope: 'conecta.send_whatsapp', idempotent: false, run: () => this.message(id) } }
    if ((m = is('POST', /^\/whatsapp-messages\/([^/]+)\/status$/))) { const id = m[1]; return { scope: 'conecta.send_whatsapp', idempotent: true, run: () => this.messageStatus(id, body) } }
    // A rota do opt-out só exige token válido (ATD-06a CA 9): o SAIR vale mesmo sem o escopo do WhatsApp.
    if (is('POST', /^\/whatsapp-opt-outs$/)) return { scope: null, idempotent: true, run: () => this.optOutFromConecta(body) }
    if (is('GET', /^\/whatsapp-opt-outs$/)) return { scope: null, idempotent: false, run: () => this.erpOptOuts() }
    if ((m = is('GET', /^\/whatsapp-opt-outs\/([^/]+)$/))) { const id = m[1]; return { scope: null, idempotent: false, run: () => this.erpOptOut(id) } }
    return null
  }

  // ───────────────────────────── OAuth: troca, renovação e revogação ─────────────────────────────

  private token(req: Req): Reply {
    if (!this.clientAuthenticated(req)) return { status: 401, body: { error: 'invalid_client' } }
    const form = (req.body ?? {}) as Record<string, string>
    if (form.grant_type === 'refresh_token') {
      const c = this.active
      if (!c || form.refresh_token !== c.refreshToken) return { status: 400, body: { error: 'invalid_grant' } }
      // Renovação: tokens novos e o segredo de assinatura atual (é assim que o Conecta recebe o segredo trocado, sem ninguém o ver).
      c.accessToken = 'bqa_' + randomBytes(16).toString('hex')
      c.refreshToken = 'bqr_' + randomBytes(16).toString('hex')
      return { status: 200, body: this.tokenResponse(c) }
    }
    const pending = this.pendingCode
    const challenge = b64url(createHash('sha256').update(form.code_verifier ?? '').digest())
    if (form.grant_type !== 'authorization_code' || !pending || form.code !== pending.code || form.redirect_uri !== pending.redirectUri || challenge !== pending.challenge) {
      return { status: 400, body: { error: 'invalid_grant' } }
    }
    this.pendingCode = null
    return { status: 200, body: this.openConnection(pending.scope.split(' '), pending.accountLabel) }
  }

  private openConnection(scopes: string[], accountLabel: string | null): OAuthTokenResponse {
    for (const old of this.connections.filter((c) => c.status === 'Active')) this.revoke(old, 'Replaced', 'Substituída por uma conexão nova')
    const c: Connection = {
      id: randomUUID(), accessToken: 'bqa_' + randomBytes(16).toString('hex'), refreshToken: 'bqr_' + randomBytes(16).toString('hex'), webhookSecret: randomBytes(32).toString('hex'),
      previousSecret: null, previousValidUntil: null, scopes, accountLabel, connectedAt: now(), lastUsedAt: null, status: 'Active', reason: 'None',
      reasonText: `Conectado hoje por Ana Souza · conta ${accountLabel ?? 'do Conecta'}`, revokedAt: null,
    }
    this.connections.push(c)
    return this.tokenResponse(c)
  }

  private tokenResponse(c: Connection): OAuthTokenResponse {
    return {
      access_token: c.accessToken, token_type: 'Bearer', expires_in: 900, refresh_token: c.refreshToken, scope: c.scopes.join(' '), connection_id: c.id, webhook_secret: c.webhookSecret,
    }
  }

  private revoke(c: Connection, reason: string, reasonText: string) {
    c.status = 'Revoked'
    c.reason = reason
    c.reasonText = reasonText
    c.revokedAt = now()
  }

  /** `POST /oauth/revoke` (RFC 7009) do Conecta com o refresh: "Desconectada pelo Conecta"; token desconhecido responde 200. */
  private revokeByApp(req: Req): Reply {
    if (!this.clientAuthenticated(req)) return { status: 401, body: { error: 'invalid_client' } }
    const token = String(((req.body ?? {}) as Record<string, unknown>).token ?? '')
    const c = this.active
    if (c && (token === c.refreshToken || token === c.accessToken)) this.revoke(c, 'DisconnectedByApp', 'Desconectado pelo Conecta')
    return { status: 200, body: {} }
  }

  private connectionView(): IntegrationConnectionView {
    const c = this.active!
    return { connection_id: c.id, app: CONECTA.clientId, status: 'active', scopes: c.scopes, account_label: c.accountLabel, connected_at: c.connectedAt, reconsent_due_at: '2027-12-01T12:00:00Z' }
  }

  // ───────────────────────────── Clientes, código de identidade, painel e 2ª via ─────────────────────────────

  private customerView(c: (typeof CUSTOMERS)[keyof typeof CUSTOMERS], partial = false): IntegrationCustomer {
    const [first, ...rest] = c.name.split(' ')
    return {
      id: c.id, kind: c.kind, name: partial ? `${first} ${rest.map((r) => r[0] + '.').join(' ')}` : c.name, document: maskDocument(c.document), city: c.city, state: c.state,
      canBill: true, canInvoice: true, phoneSetByApp: c.phoneSetByApp,
    }
  }

  private findCustomer(id: string) {
    return Object.values(CUSTOMERS).find((c) => c.id === id) ?? null
  }

  /** Por telefone: nome, documento mascarado, cidade e UF; por documento, só o primeiro nome e as iniciais (INT-03). */
  private searchCustomers(query: URLSearchParams): Reply {
    const phone = query.get('phone')
    const document = query.get('document')
    const all = Object.values(CUSTOMERS)
    if (phone) return { status: 200, body: all.filter((c) => c.phone === phone).map((c) => this.customerView(c)) }
    if (document) return { status: 200, body: all.filter((c) => c.document === digits(document)).map((c) => this.customerView(c, true)) }
    return problem(422, 'validation', 'Informe o telefone ou o documento.')
  }

  private customer(id: string): Reply {
    const c = this.findCustomer(id)
    return c ? { status: 200, body: this.customerView(c) } : problem(404, 'not_found', 'Não encontrado.')
  }

  /** Código de identidade (INT-04): pelo telefone conferido do cadastro, sai como WhatsApp do ERP pelo Conecta (modelo `identity_code`). */
  private challenge(id: string, channel: string): Reply {
    const c = this.findCustomer(id)
    if (!c) return problem(404, 'not_found', 'Não encontrado.')
    if (channel !== 'phone' && channel !== 'email') return problem(422, 'validation', 'Informe o canal: email ou phone.')
    const code = String(randomInt(100000, 999999))
    if (channel === 'phone') {
      if (!this.whatsappEnabled || this.optedOut.has(c.phone)) return problem(422, 'channel_unavailable', 'Não foi possível mandar o código por esse telefone agora.')
      this.enqueueWhatsApp(c.phone, 'identity_code', { first_name: c.name.split(' ')[0], company_name: COMPANY.name, link: null, code })
    }
    const challengeId = randomUUID()
    this.challenges.set(challengeId, { customerId: id, code, attemptsLeft: 5 })
    const view: IntegrationIdentityChallenge = { challengeId, channel, maskedDestination: channel === 'phone' ? maskPhone(c.phone) : maskEmail(c.email) }
    return { status: 201, body: view }
  }

  private verify(id: string, challengeId: string, code: string): Reply {
    const ch = this.challenges.get(challengeId)
    if (!ch || ch.customerId !== id || ch.attemptsLeft <= 0) return problem(404, 'not_found', 'Não encontrado.')
    ch.attemptsLeft -= 1
    const view: IntegrationIdentityVerification = code === ch.code ? { verified: true, attemptsLeft: null } : { verified: false, attemptsLeft: ch.attemptsLeft }
    if (view.verified) ch.attemptsLeft = 0
    return { status: 200, body: view }
  }

  private chargeSummaries(customerId: string): IntegrationChargeSummary[] {
    return [...this.charges.values()].filter((c) => c.customerId === customerId && c.status !== 'Cancelled').map((c) => ({
      id: c.id, number: c.number, dueDate: c.dueDate, amount: c.amount, balance: c.balance, overdue: c.overdue,
      slip: c.slipId ? { id: c.slipId, dueDate: c.dueDate ?? today(), amount: c.amount } : null,
    }))
  }

  /** A cobrança só sai para o cliente dela: outro `customerId` responde 404 igual ao inexistente (sem IDOR). */
  private charge(id: string, customerId: string | null): Reply {
    const c = this.charges.get(id)
    if (!c || (customerId && c.customerId !== customerId)) return problem(404, 'not_found', 'Não encontrado.')
    return { status: 200, body: c }
  }

  private chargePdf(id: string, customerId: string | null): Reply {
    const c = this.charges.get(id)
    if (!c || (customerId && c.customerId !== customerId)) return problem(404, 'not_found', 'Não encontrado.')
    return { status: 200, contentType: 'application/pdf', raw: Buffer.from(`%PDF-1.7\n% 2a via ${c.number} (boleto de teste)\n%%EOF\n`, 'utf8') }
  }

  // ───────────────────────────── Produtos, pedido do atendente e cobrança pelo Inter falso ─────────────────────────────

  private products(q: string): Reply {
    const items = PRODUCT.description.toLowerCase().includes(q.toLowerCase()) ? [PRODUCT] : []
    const page: IntegrationProductPage = { items, page: 1, pageSize: 20, total: items.length }
    return { status: 200, body: page }
  }

  private externalBodies = new Map<string, string>()

  /** Pedido do aplicativo nasce `Draft` ("confirme com o cliente"): sem reserva nem cobrança sozinho; o preço é o da tabela (o Conecta nunca manda preço). */
  private createOrder(body: Record<string, unknown>, raw: string): Reply {
    const customer = this.findCustomer(String(body.customerId))
    if (!customer) return problem(404, 'not_found', 'Não encontrado.')
    const externalId = typeof body.externalId === 'string' ? body.externalId : null
    if (externalId) {
      const previous = this.externalBodies.get(externalId)
      const existing = [...this.orders.values()].find((o) => o.externalId === externalId)
      if (previous !== undefined && existing) return previous === raw ? { status: 200, body: existing } : problem(409, 'external_id_conflict', 'O externalId já existe com outro conteúdo.')
      this.externalBodies.set(externalId, raw)
    }
    const lines = ((body.lines ?? []) as { productId: string; quantity: number }[]).map((l) => ({
      productId: l.productId, description: PRODUCT.description, unit: PRODUCT.unit, quantity: l.quantity, unitPrice: PRODUCT.price ?? 0, discount: 0,
      total: round2(l.quantity * (PRODUCT.price ?? 0)),
    }))
    const total = round2(lines.reduce((s, l) => s + l.total, 0))
    const order: IntegrationOrder = {
      id: randomUUID(), number: `PV-2026-${String(this.next() + 40).padStart(4, '0')}`, status: 'Draft', origin: 'Conecta', externalId, customerId: customer.id, lines, subtotal: total,
      discountTotal: 0, total, discountNeedsApproval: false, message: 'Pedido do Conecta: confirme com o cliente', charge: null, invoice: null, version: 1,
      dates: { createdAt: now(), confirmedAt: null, chargedAt: null, paidAt: null, cancelledAt: null, pickedAt: null, shippedAt: null, deliveredAt: null, invoicedAt: null },
    }
    this.orders.set(order.id, order)
    return { status: 201, body: order }
  }

  private order(id: string): Reply {
    const o = this.orders.get(id)
    return o ? { status: 200, body: o } : problem(404, 'not_found', 'Não encontrado.')
  }

  private confirmOrder(id: string, body: Record<string, unknown>): Reply {
    const o = this.orders.get(id)
    if (!o) return problem(404, 'not_found', 'Não encontrado.')
    if (body.version != null && body.version !== o.version) return problem(409, 'concurrency_conflict', 'O pedido mudou. Recarregue.')
    if (o.status !== 'Draft') return problem(409, 'invalid_status', 'O pedido não está em rascunho.')
    o.status = 'Open'
    o.message = 'Estoque reservado por 2 h: gere a cobrança'
    o.dates.confirmedAt = now()
    o.version += 1
    return { status: 200, body: o }
  }

  /** Cobrança do pedido aberto: o Inter falso emite o boleto com Pix; o pedido vai a "Aguardando pagamento" (202, como o contrato). */
  private async chargeOrder(id: string, body: Record<string, unknown>): Promise<Reply> {
    const o = this.orders.get(id)
    if (!o) return problem(404, 'not_found', 'Não encontrado.')
    if (o.status !== 'Open') return problem(409, 'invalid_status', 'Confirme o pedido antes de cobrar.')
    const dueDate = typeof body.dueDate === 'string' ? body.dueDate : today()
    const slip = this.inter.issue(o.total, dueDate)
    const charge: IntegrationCharge = {
      id: randomUUID(), customerId: o.customerId, number: `CR-2026-${String(this.next() + 100).padStart(5, '0')}`, status: 'Open', dueDate, amount: o.total, balance: o.total,
      overdue: false, slipId: slip.id, digitableLine: slip.digitableLine, pixCopyPaste: slip.pix, pdfUrl: null,
    }
    charge.pdfUrl = `/api/v1/integration/charges/${charge.id}/pdf`
    this.charges.set(charge.id, charge)
    o.status = 'AwaitingPayment'
    o.charge = { id: charge.id, status: 'Open', slipStatus: 'Registered' }
    o.dates.chargedAt = now()
    o.version += 1
    await this.notify('billing_slip.issued', { id: slip.id, charge_id: charge.id, order_id: o.id, status: 'registered', amount: o.total, due_date: dueDate }, `/api/v1/integration/charges/${charge.id}`)
    return { status: 202, body: o }
  }

  /** O pagamento avisado pelo Inter: baixa a cobrança, o pedido vai a "Pago" e o Conecta recebe `billing_slip.paid` e `sales_order.paid` assinados. */
  private async slipPaid(slipId: string) {
    const charge = [...this.charges.values()].find((c) => c.slipId === slipId)
    if (!charge) return
    charge.status = 'Paid'
    charge.balance = 0
    const o = [...this.orders.values()].find((x) => x.charge?.id === charge.id)
    await this.notify('billing_slip.paid', { id: slipId, charge_id: charge.id, status: 'paid', amount: charge.amount }, `/api/v1/integration/charges/${charge.id}`)
    if (!o) return
    o.status = 'Paid'
    o.charge = { id: charge.id, status: 'Paid', slipStatus: 'Paid' }
    o.dates.paidAt = now()
    o.version += 1
    await this.notify('sales_order.paid', { id: o.id, number: o.number, status: 'paid', total: o.total, party_id: o.customerId }, `/api/v1/integration/orders/${o.id}`)
  }

  // ───────────────────────────── Pedido de orçamento da fábrica (ATD-03b) ─────────────────────────────

  private quoteRequest(body: Record<string, unknown>): Reply {
    const customer = this.findCustomer(String(body.customerId))
    if (!customer) return problem(404, 'not_found', 'Não encontrado.')
    const text = String(body.request ?? '').trim()
    if (text.length === 0) return problem(422, 'validation', 'Descreva o que o cliente pediu.')
    const q: QuoteSummary = {
      id: randomUUID(), number: `ORC-2026-${String(this.next() + 40).padStart(4, '0')}`, revision: 0, status: 'Draft', partyId: customer.id, partyName: customer.name, mainItem: null,
      totalPrice: 0, sentAt: null, createdAt: now(), validUntil: null, lostReason: null, revisions: 1, origin: 'Conecta',
    }
    this.quotes.unshift(q)
    const view: IntegrationQuoteRequest = { id: q.id, number: q.number, status: 'Draft', createdAt: q.createdAt }
    return { status: 201, body: view }
  }

  // ───────────────────────────── WhatsApp do ERP pelo Conecta (ATD-06a) e opt-out (ATD-07 CA 17) ─────────────────────────────

  private enqueueWhatsApp(to: string, template: string, variables: IntegrationWhatsAppMessage['variables']) {
    const m: WaMessage = {
      id: randomUUID(), to, template, variables, status: 'Pending', error: null, providerMessageId: null, createdAt: now(), notAfter: new Date(Date.now() + 10 * 60_000).toISOString(),
    }
    this.messages.unshift(m)
    return m
  }

  private pendingMessages(query: URLSearchParams): Reply {
    const status = (query.get('status') ?? 'pending').toLowerCase()
    const items = this.messages.filter((m) => m.status.toLowerCase() === status).map((m) => ({ id: m.id, not_after: m.notAfter }))
    const page: PagedListOfIntegrationWhatsAppMessageRef = { items, page: 1, pageSize: 100, total: items.length }
    return { status: 200, body: page }
  }

  private message(id: string): Reply {
    const m = this.messages.find((x) => x.id === id)
    if (!m) return problem(404, 'not_found', 'Não encontrado.')
    if (m.status !== 'Pending') return problem(410, 'message_not_sendable', 'A mensagem não pode mais ser enviada.')
    const view: IntegrationWhatsAppMessage = { id: m.id, to: m.to, template: m.template, language: 'pt_BR', variables: m.variables, not_after: m.notAfter, opt_in: null }
    return { status: 200, body: view }
  }

  /** A situação só anda para a frente (sent → delivered → read); `failed` registra o motivo. */
  private messageStatus(id: string, body: Record<string, unknown>): Reply {
    const m = this.messages.find((x) => x.id === id)
    if (!m) return problem(404, 'not_found', 'Não encontrado.')
    const order = ['Pending', 'Sent', 'Delivered', 'Read']
    const next = ({ sent: 'Sent', delivered: 'Delivered', read: 'Read', failed: 'Failed' } as const)[String(body.status) as 'sent' | 'delivered' | 'read' | 'failed']
    if (!next) return problem(422, 'validation', 'Situação inválida.')
    if (m.status !== 'Cancelled' && m.status !== 'Failed') {
      if (next === 'Failed') { m.status = 'Failed'; m.error = String(body.reason ?? 'Falhou no Conecta.') }
      else if (order.indexOf(next) > order.indexOf(m.status)) m.status = next
    }
    if (typeof body.provider_message_id === 'string') m.providerMessageId = body.provider_message_id
    const result: IntegrationWhatsAppStatusResult = { id: m.id, status: m.status.toLowerCase() }
    return { status: 200, body: result }
  }

  /**
   * O SAIR que o Conecta informa (ATD-06a CA 9): `stop` de `transactional` ou `all` tira o telefone dos avisos e cancela o que não saiu; `marketing` só registra
   * (o ERP não manda marketing); `resume` (VOLTAR) limpa a marca sem recriar o aceite.
   */
  private optOutFromConecta(body: Record<string, unknown>): Reply {
    const to = String(body.to ?? '')
    const category = String(body.category ?? '')
    const action = String(body.action ?? '')
    if (!/^\+\d{10,15}$/.test(to) || !['transactional', 'marketing', 'all'].includes(category) || !['stop', 'resume'].includes(action)) {
      return problem(422, 'validation', 'Confira o telefone, a categoria e a ação.')
    }
    this.optOuts.push({ id: randomUUID(), to, action: action as 'stop' | 'resume', category, origin: 'conecta', occurredAt: String(body.occurred_at ?? now()) })
    let applied = false
    if (action === 'stop' && category !== 'marketing') {
      this.optedOut.set(to, 'conecta')
      for (const m of this.messages.filter((x) => x.to === to && x.status === 'Pending')) { m.status = 'Cancelled'; m.error = 'O telefone pediu para sair pelo WhatsApp.' }
      applied = true
    } else if (action === 'resume') {
      this.optedOut.delete(to)
      applied = true
    }
    const result: IntegrationWhatsAppOptOutResult = { applied }
    return { status: 200, body: result }
  }

  /** Reconciliação ERP → Conecta (ATD-07 CA 17): só os SAIR vigentes que nasceram no ERP (o que veio do Conecta não volta a ele). */
  private erpOptOuts(): Reply {
    const latest = new Map<string, OptOutChange>()
    for (const o of this.optOuts.filter((x) => x.origin === 'erp')) latest.set(o.to, o)
    const items = [...latest.values()].filter((o) => o.action === 'stop').map((o) => ({ id: o.id, to: o.to, occurred_at: o.occurredAt }))
    const page: IntegrationWhatsAppOptOutPage = { items, nextCursor: null, hasMore: false }
    return { status: 200, body: page }
  }

  private erpOptOut(id: string): Reply {
    const o = this.optOuts.find((x) => x.id === id && x.origin === 'erp')
    if (!o) return problem(404, 'not_found', 'Não encontrado.')
    const view: IntegrationWhatsAppOptOutChange = { id: o.id, to: o.to, action: o.action, occurred_at: o.occurredAt }
    return { status: 200, body: view }
  }

  /** "Pediu para sair" marcado na tela do ERP: com o Conecta conectado, sai o aviso `whatsapp_opt_out.changed`; sem conexão, vale só no ERP. */
  private async optOutFromErp(input: Record<string, unknown>): Promise<WhatsAppOptOutView> {
    const phone = String(input.phone)
    const action = input.action === 'resume' ? 'resume' : 'stop'
    const conecta = this.active ? 'linked' : 'none'
    // Telefone que já saiu pelo Conecta: nada muda nem avisa (decisão 16 da ATD-06a).
    if (action === 'stop' && this.optedOut.get(phone) === 'conecta') return { phone: maskPhone(phone), optedOut: true, conecta }
    const change: OptOutChange = { id: randomUUID(), to: phone, action, category: 'transactional', origin: 'erp', occurredAt: now() }
    this.optOuts.push(change)
    if (action === 'stop') {
      this.optedOut.set(phone, 'erp')
      for (const m of this.messages.filter((x) => x.to === phone && x.status === 'Pending')) { m.status = 'Cancelled'; m.error = 'O telefone pediu para sair.' }
    } else {
      this.optedOut.delete(phone)
    }
    await this.notify('whatsapp_opt_out.changed', { id: change.id, action }, `/api/v1/integration/whatsapp-opt-outs/${change.id}`)
    return { phone: maskPhone(phone), optedOut: action === 'stop', conecta }
  }

  // ───────────────────────────── Avisos de saída (INT-02), com troca de segredo ─────────────────────────────

  /**
   * Aviso de saída: envelope assinado com HMAC-SHA256 de "{timestamp}.{corpo}" pelo segredo da conexão; na sobreposição da troca, dois `v1` (novo e anterior).
   * Sem conexão ativa, não sai nada (nada fica pendente para o Conecta).
   */
  async notify(type: string, data: Record<string, unknown>, resource: string) {
    const c = this.active
    if (!c) return
    const id = randomUUID()
    const raw = JSON.stringify({ id, type, contract: 1, occurred_at: now(), tenant: COMPANY.key, connection_id: c.id, data, resource })
    const timestamp = String(Math.floor(Date.now() / 1000))
    const secrets = [c.webhookSecret, ...(c.previousSecret ? [c.previousSecret] : [])]
    let statusCode: number | null = null
    if (this.webhookTarget) {
      const response = await fetch(this.webhookTarget, {
        method: 'POST', body: raw,
        headers: {
          'content-type': 'application/json', 'user-agent': 'BemAqui-Webhooks/1', 'BemAqui-Event-Id': id, 'BemAqui-Event-Type': type, 'BemAqui-Timestamp': timestamp,
          'BemAqui-Signature': secrets.map((s) => signature(s, timestamp, raw)).join(','), 'BemAqui-Connection': c.id, 'BemAqui-Environment': 'live',
        },
      }).catch(() => null)
      statusCode = response?.status ?? null
    }
    const delivered = statusCode !== null && statusCode >= 200 && statusCode < 300
    this.deliveries.unshift({
      row: {
        id: `d${this.next()}`, eventId: id, type, typeLabel: EVENT_LABELS[type] ?? type, createdAt: now(), status: delivered ? 'Delivered' : 'Retrying', attempts: 1, lastStatusCode: statusCode,
        lastError: delivered ? null : 'O Conecta não respondeu 2xx.', nextAttemptAt: null, canResend: delivered, contentPurged: false,
      },
      body: raw, resource,
    })
  }

  /** "Trocar segredo": o anterior vale por 24 h (ou para agora, com "Invalidar o anterior agora"); o Conecta recebe o novo na próxima renovação. */
  private rotateSecret(immediate: boolean): OutboundSecretRotation {
    const c = this.active!
    c.previousSecret = immediate ? null : c.webhookSecret
    c.previousValidUntil = immediate ? null : new Date(Date.now() + 24 * 3600_000).toISOString()
    c.webhookSecret = randomBytes(32).toString('hex')
    this.secretRotatedAt = now()
    return { rotatedAt: this.secretRotatedAt, previousValidUntil: c.previousValidUntil }
  }

  // ───────────────────────────── Telas (page.route) ─────────────────────────────

  private connectionPage(): ConnectedAppPage {
    const c = this.connections.at(-1) ?? null
    const view: AppConnectionView | null = c ? {
      id: c.id, status: c.status, reason: c.reason, statusText: c.status === 'Active' ? 'Conectado' : 'Desconectado', reasonText: c.reasonText, accountLabel: c.accountLabel,
      grantorUserId: 'u1', grantorName: 'Ana Souza', connectedAt: c.connectedAt, reconsentDueAt: '2027-12-01T12:00:00Z', lastUsedAt: c.lastUsedAt, revokedAt: c.revokedAt,
      scopes: SCOPES.filter((s) => c.scopes.includes(s.scope)), canGain: [],
    } : null
    return { clientId: CONECTA.clientId, name: CONECTA.name, configured: true, allowedScopes: SCOPES, connection: view }
  }

  private whatsappView(): WhatsAppSettingsView {
    const c = this.active
    const scopeMissing = !!c && !c.scopes.includes('conecta.send_whatsapp')
    return {
      enabled: this.whatsappEnabled, connection: c ? 'active' : 'none', scopeMissing, ready: !!c && !scopeMissing, nextStep: c ? null : 'Conectar o Conecta',
      sentToday: this.messages.filter((m) => ['Sent', 'Delivered', 'Read'].includes(m.status)).length, dailyCap: 200, recipientCap: 5,
      recent: this.messages.map((m) => ({ id: m.id, to: maskPhone(m.to), template: m.template, status: m.status, error: m.error, createdAt: m.createdAt })),
    }
  }

  private orderRow(o: IntegrationOrder): SalesOrderListItem {
    const customer = this.findCustomer(o.customerId)
    const nextStep = o.status === 'Draft' ? 'Confirm' : o.status === 'Open' ? 'Charge' : o.status === 'AwaitingPayment' ? 'AwaitPayment' : o.status === 'Paid' ? 'Pick' : 'None'
    return {
      id: o.id, number: o.number, status: o.status, origin: o.origin, sourceAppName: null, customerId: o.customerId, customerName: customer?.name ?? '', total: o.total,
      createdAt: o.dates.createdAt, updatedAt: now(), holdUntil: null, nextStep, problems: [], late: false, stalledDays: null, externalSource: null, externalNumber: null,
    }
  }

  /** As rotas das telas que os fluxos usam, para o `mockApi`. */
  routes(): Record<string, Handler> {
    const permissions: MyPermissionsResponse = {
      permissions: [], isOwner: true, version: '1', profiles: [], areaLabels: {}, vocabulary: {}, sandbox: false,
      modules: [
        ...allModules().map((m) => ({ ...m, hidden: false })),
        { code: 'sales', name: 'Pedidos', area: 'Loja', order: 300, description: 'Pedidos de venda.', released: true, enabled: true, actions: ['view', 'create', 'edit', 'approve', 'delete'], hidden: false },
        { code: 'conecta', name: 'Conecta', area: 'Sistema', order: 310, description: 'Conecta.', released: true, enabled: true, actions: ['view', 'create', 'edit', 'approve', 'delete'], hidden: true },
      ],
    }
    const summary = (): OutboundWebhookSummary => {
      const c = this.active
      const last = this.deliveries.find((d) => d.row.status === 'Delivered')
      return {
        connected: !!c, subscriptionId: c ? 'sub-conecta' : null, url: c ? `${CONECTA.origin}/api/erp-events` : null, status: 'Active', healthy: true, failingSince: null, deadLettered: 0,
        lastSuccessAt: last?.row.createdAt ?? null, secretRotatedAt: this.secretRotatedAt, previousValidUntil: c?.previousValidUntil ?? null,
        events: Object.entries(EVENT_LABELS).map(([type, label]) => ({ type, label, subscribed: true })), canEdit: true,
      }
    }
    return {
      'GET /api/v1/public/tenant-context': (r) => json(r, { name: COMPANY.name, logoUrl: null, status: 'Active' }),
      'GET /api/v1/me': (r) => json(r, { userId: 'u1', tenantId: 't-teste', name: 'Ana Souza', email: 'ana@empresa-teste.example' }),
      'GET /api/v1/me/permissions': (r) => json(r, permissions),
      'GET /api/v1/connected-apps/conecta': (r) => json(r, this.connectionPage()),
      // A conexão começa no ERP (INT-04 CA 9): o ERP leva ao início do Conecta com o host, o intent e o código de pareamento (o ERP só confere o formato).
      'POST /api/v1/oauth/connect': (r) => {
        this.lastPairing = (postData(r).pairingCode as string | null) ?? null
        this.intent = randomUUID()
        const host = new URL(r.request().url()).host
        const start: ConnectStart = { redirectUrl: `${CONECTA.origin}/erp/conectar?erp=${encodeURIComponent(host)}&intent=${this.intent}&pairing=${encodeURIComponent(this.lastPairing ?? '')}` }
        return json(r, start)
      },
      'POST /api/v1/oauth/authorize/inspect': (r) => {
        const req = postData(r)
        const valid = req.clientId === CONECTA.clientId && !!this.intent && req.intent === this.intent && req.redirectUri === CONECTA.redirectUri && req.codeChallengeMethod === 'S256'
        const granted = String(req.scope ?? '').split(' ').filter(Boolean).map((s) => SCOPES.find((x) => x.scope === s) ?? { scope: s, text: s })
        const inspection: AuthorizeInspection = valid
          ? { outcome: 'consent', errorCode: null, message: null, redirectTo: null, appName: CONECTA.name, accountLabel: (req.accountLabel as string | null) ?? null, tenantName: COMPANY.name, granted, notHeld: [] }
          : { outcome: 'invalid', errorCode: 'connect_intent_invalid', message: null, redirectTo: null, appName: CONECTA.name, accountLabel: null, tenantName: null, granted: [], notHeld: [] }
        return json(r, inspection)
      },
      // Consentimento com o código do autenticador: errado fica na tela; certo, o ERP volta ao Conecta com code, state e iss.
      'POST /api/v1/oauth/authorize/consent': (r) => {
        const { request, code } = postData(r) as { request: Record<string, string | null>; code: string }
        if (code !== TOTP) return json(r, { status: 422, code: 'auth.2fa_invalid_code', title: 'Código incorreto.' }, 422)
        const issued = 'cod_' + randomBytes(12).toString('hex')
        this.pendingCode = { code: issued, challenge: String(request.codeChallenge), redirectUri: String(request.redirectUri), scope: String(request.scope), accountLabel: request.accountLabel ?? null }
        this.intent = null
        const iss = new URL(r.request().url()).origin
        return json(r, { redirectTo: `${request.redirectUri}?code=${issued}&state=${encodeURIComponent(String(request.state))}&iss=${encodeURIComponent(iss)}` })
      },
      // "Desconectar" no ERP: o Conecta recebe `app.disconnected` assinado e a conexão acaba (pedidos criados continuam no ERP).
      'POST /api/v1/connected-apps/*/revoke': async (r) => {
        const c = this.active
        if (c) {
          await this.notify('app.disconnected', { connection_id: c.id }, '/api/v1/integration/connection')
          this.revoke(c, 'DisconnectedByUser', 'Desconectado por Ana Souza')
        }
        return r.fulfill({ status: 204 })
      },
      'GET /api/v1/outbound-webhooks/summary': (r) => json(r, summary()),
      'GET /api/v1/outbound-webhooks/deliveries': (r) => {
        const list: OutboundDeliveryList = {
          page: { items: this.deliveries.map((d) => d.row), page: 1, pageSize: 20, total: this.deliveries.length },
          types: Object.entries(EVENT_LABELS).map(([type, label]) => ({ type, label, subscribed: true })), deadLettered: 0,
        }
        return json(r, list)
      },
      'GET /api/v1/outbound-webhooks/deliveries/*': (r) => {
        const id = new URL(r.request().url()).pathname.split('/').pop()
        const d = this.deliveries.find((x) => x.row.id === id)
        if (!d) return json(r, { status: 404, code: 'not_found', title: 'Aviso não encontrado.' }, 404)
        const detail: OutboundDeliveryDetail = { delivery: d.row, body: d.body, resource: d.resource, attempts: [{ number: 1, at: d.row.createdAt, statusCode: d.row.lastStatusCode, durationMs: 35, error: d.row.lastError }] }
        return json(r, detail)
      },
      'POST /api/v1/outbound-webhooks/subscriptions/*/test': async (r) => {
        await this.notify('ping', { connection_id: this.active?.id ?? null }, '/api/v1/integration/connection')
        const result: OutboundTestResult = { deliveryId: this.deliveries[0]?.row.id ?? '' }
        return json(r, result)
      },
      'POST /api/v1/outbound-webhooks/subscriptions/*/secret/rotate': (r) => json(r, this.rotateSecret(postData(r).immediate === true)),
      'GET /api/v1/settings/integrations/events': (r) => json(r, { page: { items: [], page: 1, pageSize: 20, total: 0 }, providers: [], deadLettered: 0 }),
      'GET /api/v1/whatsapp-settings': (r) => json(r, this.whatsappView()),
      'PUT /api/v1/whatsapp-settings': (r) => {
        this.whatsappEnabled = postData(r).enabled === true
        return json(r, this.whatsappView())
      },
      'POST /api/v1/whatsapp-opt-outs': async (r) => json(r, await this.optOutFromErp(postData(r))),
      'GET /api/v1/sales/orders': (r) => {
        const items = [...this.orders.values()].map((o) => this.orderRow(o))
        const page: SalesOrderListPage = { items, total: items.length, counts: [], externalSources: [] }
        return json(r, page)
      },
      'GET /api/v1/quotes': (r) => {
        const page: QuotePage = { items: this.quotes, page: 1, pageSize: 20, total: this.quotes.length }
        return json(r, page)
      },
    }
  }
}

/** Aviso recebido pelo Conecta falso, com a conferência da assinatura. */
export interface ReceivedNotice {
  type: string
  raw: string
  headers: Record<string, string>
  body: Record<string, unknown>
  signatureValid: boolean
}

/**
 * O Conecta, falso: gera o código de pareamento, faz o OAuth com PKCE S256 e `state` (troca servidor a servidor com `client_secret_basic`), confere o `iss`,
 * chama o `ping` (`GET /integration/connection`), usa a API `integration-v1` com `Idempotency-Key` em toda escrita, renova o acesso (recebe o segredo trocado),
 * revoga pelo `/oauth/revoke` e recebe os avisos conferindo a assinatura com o segredo atual e, na sobreposição, o anterior.
 */
export class FakeConecta {
  received: ReceivedNotice[] = []
  pings: IntegrationConnectionView[] = []
  accessToken: string | null = null
  refreshToken: string | null = null
  webhookSecret: string | null = null
  previousSecret: string | null = null
  connectionId: string | null = null
  pairingCode: string | null = null
  private pairingUsed = false
  private verifier: string | null = null
  private state: string | null = null
  private receiver: Server | null = null
  private readonly erp: string
  private readonly clientSecret: string

  constructor(erp: string, clientSecret: string) {
    this.erp = erp
    this.clientSecret = clientSecret
  }

  /** "Gerar código de pareamento" no Conecta (ATD-01 CA 1): XXXX-XXXX sem caracteres ambíguos, uso único. */
  newPairingCode(): string {
    const alphabet = 'ABCDEFGHJKMNPQRSTUVWXYZ23456789'
    const pick = () => Array.from({ length: 4 }, () => alphabet[randomInt(alphabet.length)]).join('')
    this.pairingCode = `${pick()}-${pick()}`
    this.pairingUsed = false
    return this.pairingCode
  }

  async listen(): Promise<string> {
    this.receiver = createServer((request, response) => {
      void readBody(request).then((raw) => {
        const headers = headersOf(request)
        const secrets = [this.webhookSecret, this.previousSecret].filter((s): s is string => !!s)
        const signatureValid = verifyNotice(secrets, headers['bemaqui-timestamp'] ?? '', raw, headers['bemaqui-signature'] ?? '')
        const body = JSON.parse(raw) as Record<string, unknown>
        // O recebedor acha a conexão pelo cabeçalho e confere que o corpo é da mesma conexão.
        const sameConnection = headers['bemaqui-connection'] === this.connectionId && body.connection_id === this.connectionId
        this.received.push({ type: String(body.type), raw, headers, body, signatureValid: signatureValid && sameConnection })
        response.writeHead(signatureValid && sameConnection ? 200 : 401)
        response.end()
      })
    })
    await new Promise<void>((resolve) => this.receiver!.listen(0, '127.0.0.1', resolve))
    return `http://127.0.0.1:${(this.receiver.address() as AddressInfo).port}/api/erp-events`
  }

  async close() {
    await new Promise<void>((resolve) => (this.receiver ? this.receiver.close(() => resolve()) : resolve()))
  }

  /** Usa uma conexão já aberta (fluxos que não testam a conexão). */
  use(token: OAuthTokenResponse) {
    this.accessToken = token.access_token
    this.refreshToken = token.refresh_token
    this.connectionId = token.connection_id
    if (token.webhook_secret && token.webhook_secret !== this.webhookSecret) {
      this.previousSecret = this.webhookSecret
      this.webhookSecret = token.webhook_secret
    }
  }

  /** O início vindo do ERP: confere o código de pareamento (da conta, não vencido, uso único) e monta o /oauth/authorize com PKCE S256 e `state`. */
  authorizeUrl(erpHost: string, intent: string, pairing: string): string {
    if (!this.pairingCode || pairing !== this.pairingCode || this.pairingUsed) throw new Error('Este pedido de conexão não veio do seu BemAqui Empresas.')
    this.pairingUsed = true
    this.verifier = b64url(randomBytes(48))
    this.state = b64url(randomBytes(32))
    const q = new URLSearchParams({
      response_type: 'code', client_id: CONECTA.clientId, redirect_uri: CONECTA.redirectUri, scope: SCOPES.map((s) => s.scope).join(' '), state: this.state,
      code_challenge: b64url(createHash('sha256').update(this.verifier).digest()), code_challenge_method: 'S256', intent, account_label: CONECTA.accountLabel,
    })
    // O ERP local do teste é http; no real, o Conecta só monta https://<host> depois de conferir o host no filtro de sufixos.
    return `http://${erpHost}/oauth/authorize?${q}`
  }

  private basic() {
    return 'Basic ' + Buffer.from(`${CONECTA.clientId}:${this.clientSecret}`).toString('base64')
  }

  async exchange(code: string, state: string): Promise<OAuthTokenResponse> {
    if (state !== this.state) throw new Error('state diferente do enviado')
    this.state = null
    const response = await fetch(`${this.erp}/api/v1/oauth/token`, {
      method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded', authorization: this.basic() },
      body: new URLSearchParams({ grant_type: 'authorization_code', code, redirect_uri: CONECTA.redirectUri, code_verifier: this.verifier ?? '' }).toString(),
    })
    const token = (await response.json()) as OAuthTokenResponse
    if (!response.ok) throw new Error(`troca do código recusada: ${JSON.stringify(token)}`)
    // Conexão nova: o segredo anterior era de outra conexão e não vale mais.
    this.previousSecret = null
    this.webhookSecret = null
    this.use(token)
    return token
  }

  /** Renovação do acesso (`bqr_` rotativo): é por aqui que chega o segredo novo depois de "Trocar segredo". */
  async refresh(): Promise<OAuthTokenResponse> {
    const response = await fetch(`${this.erp}/api/v1/oauth/token`, {
      method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded', authorization: this.basic() },
      body: new URLSearchParams({ grant_type: 'refresh_token', refresh_token: this.refreshToken ?? '' }).toString(),
    })
    const token = (await response.json()) as OAuthTokenResponse
    if (!response.ok) throw new Error(`renovação recusada: ${JSON.stringify(token)}`)
    this.use(token)
    return token
  }

  /** "Desconectar" no Conecta (ATD-01 CA 22): `POST /oauth/revoke` com o refresh e apaga tokens e segredos. */
  async revoke(): Promise<number> {
    const response = await fetch(`${this.erp}/api/v1/oauth/revoke`, {
      method: 'POST', headers: { 'content-type': 'application/x-www-form-urlencoded', authorization: this.basic() },
      body: new URLSearchParams({ token: this.refreshToken ?? '', token_type_hint: 'refresh_token' }).toString(),
    })
    return response.status
  }

  /** `ping` do Conecta: `GET /integration/connection` (ATD-01). */
  async ping() {
    const r = await this.get('/connection')
    if (r.status === 200) this.pings.push(r.body as unknown as IntegrationConnectionView)
    return r
  }

  async get(path: string, token = this.accessToken): Promise<{ status: number; body: Record<string, unknown>; raw: Buffer; type: string }> {
    const response = await fetch(`${this.erp}/api/v1/integration${path}`, { headers: { authorization: `Bearer ${token}` } })
    const raw = Buffer.from(await response.arrayBuffer())
    const type = response.headers.get('content-type') ?? ''
    return { status: response.status, body: type.includes('json') && raw.length > 0 ? JSON.parse(raw.toString('utf8')) : {}, raw, type }
  }

  /** Escrita com o token da conexão e `Idempotency-Key` (nova a cada operação lógica; a mesma para repetir a mesma operação). */
  async send(method: 'POST' | 'PATCH', path: string, body: unknown, idempotencyKey: string | null = randomUUID(), token = this.accessToken) {
    const headers: Record<string, string> = { 'content-type': 'application/json', authorization: `Bearer ${token}`, 'BemAqui-On-Behalf-Of': 'Bruno (atendente)' }
    if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey
    const response = await fetch(`${this.erp}/api/v1/integration${path}`, { method, headers, body: JSON.stringify(body) })
    const text = await response.text()
    return { status: response.status, body: (text ? JSON.parse(text) : {}) as Record<string, unknown> }
  }
}

/**
 * O site do Conecta no navegador: o início da conexão confere o pareamento e leva ao /oauth/authorize do ERP; o retorno confere o `iss`, troca o código
 * (servidor a servidor), faz o primeiro `ping` e devolve a pessoa à tela do Conecta no ERP com `?conectado=1`.
 */
export async function routeConectaSite(page: Page, conecta: FakeConecta) {
  const redirect = (route: Route, url: string) => route.fulfill({
    status: 200, contentType: 'text/html',
    body: `<!doctype html><html lang="pt-BR"><head><title>${CONECTA.name}</title></head><body>Redirecionando…<script>location.replace(${JSON.stringify(url)})</script></body></html>`,
  })
  let erpHost = ''
  await page.route(`${CONECTA.origin}/**`, async (route) => {
    const url = new URL(route.request().url())
    if (url.pathname === '/erp/conectar') {
      erpHost = url.searchParams.get('erp') ?? ''
      try {
        return await redirect(route, conecta.authorizeUrl(erpHost, url.searchParams.get('intent') ?? '', url.searchParams.get('pairing') ?? ''))
      } catch (e) {
        return route.fulfill({ status: 400, contentType: 'text/plain', body: String(e) })
      }
    }
    if (url.pathname === '/erp/retorno') {
      if (url.searchParams.get('iss') !== `http://${erpHost}`) return route.fulfill({ status: 400, body: 'iss diferente do ERP que iniciou a conexão' })
      try {
        await conecta.exchange(url.searchParams.get('code') ?? '', url.searchParams.get('state') ?? '')
        await conecta.ping()
      } catch (e) {
        return route.fulfill({ status: 500, body: String(e) })
      }
      return redirect(route, `http://${erpHost}/app/configuracoes/integracoes/conecta?conectado=1`)
    }
    return route.fulfill({ status: 404, body: 'não encontrado' })
  })
}
