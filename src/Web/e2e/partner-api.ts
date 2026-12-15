import { createHash, createHmac, randomBytes, randomUUID, timingSafeEqual } from 'node:crypto'
import { createServer, type IncomingMessage, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import type { Page, Route } from '@playwright/test'
import type {
  AppScopeView, AuthorizeInspection, ContractDetail, ContractResultClosing, ContractResultView, DreReport, DreRow, ModuleRelease, MyModule, MyPermissionsResponse,
  OAuthTokenResponse, OutboundDeliveryDetail, OutboundDeliveryList, OutboundDeliveryRow, OutboundWebhookSummary, PagedListOfSettlementBatchRow, PagedListOfTenantRow,
  PartnerAppDetail, PartnerAppInput, PartnerAppOptions, PartnerAppPage, PartnerAppReleaseRow, PartnerAppReleasesView, PartnerAppSecretIssued, PartnerAppSecretRow,
  PartnerAppTransitionResult, PartnerClosingContractDetail, PartnerClosingDetail, PartnerClosingRefusalView, PartnerClosingsPage, ReconcileGroupResult, ReconciliationView,
  ReconDone, ReconGroup, ReconLine, ReconPair, ReconTransaction, ReconUnpairedLine, ReconUnpairedTransaction, SettlementBatchDetail, SettlementBatchLineRow,
  SettlementBatchRow, TenantRow,
} from '../src/api/generated/model'
import { allModules, json } from './mock-api'

/**
 * INT-99: backend em memória da API financeira para aplicativos parceiros (ADR 0058), para os E2E de fechamento da feature.
 *
 * O E2E do front roda contra o Vite, sem Host nem banco (ADR 0009; job "Frontend" do CI): as telas falam com rotas simuladas por `page.route`, e as regras
 * reais (OAuth com PKCE, idempotência, assinatura HMAC, trava da competência, conciliação) estão nos testes de integração .NET. Aqui o mesmo estado atende:
 * - as telas (plataforma, Configurações → Integrações, Financeiro, DRE e contrato), pelo `mockApi`;
 * - o aplicativo falso, por HTTP de verdade (servidor local do Node), com o token do aplicativo, `Idempotency-Key` e `client_secret_basic`;
 * - o receptor de avisos do aplicativo falso, que recebe cada aviso por POST e confere a assinatura como o guia do integrador manda.
 *
 * Dados fictícios: nada de parceiro, cliente ou CNPJ real; o segredo é gerado na hora e nunca sai do processo do teste.
 */

type Handler = (route: Route) => Promise<void> | void

/** O aplicativo parceiro do teste (fictício). O endereço dele não existe: o navegador é atendido por {@link routePartnerSite}. */
export const PARTNER = {
  clientId: 'app-exemplo',
  name: 'Aplicativo Exemplo',
  origin: 'https://app-parceiro.example',
  contactName: 'Equipe Técnica Exemplo',
  contactEmail: 'tecnico@app-parceiro.example',
} as const

/** A empresa de teste (sandbox) da INT-12a, liberada para o aplicativo ainda em teste. */
export const SANDBOX_TENANT = { id: 'tn-sbx', key: 'sbx-exemplo', name: 'Empresa de Teste Exemplo' } as const

/** Código do autenticador aceito pelo backend simulado (2FA de teste; não é segredo). */
export const TOTP = '123456'

/** Conta financeira da `accountKey` `bank_main` (banco simulado da empresa de teste). */
export const BANK = { id: 'b1', key: 'bank_main', name: 'Banco simulado' } as const

/** Contrato que o aplicativo registra (INT-07b): o id e o número que o ERP dá. */
export const CONTRACT = { id: 'k1', number: 'CTR-2026-0007' } as const

const SCOPES: { code: string; text: string; module: string; moduleName: string }[] = [
  { code: 'parties.view', text: 'Ver clientes', module: 'parties', moduleName: 'Cadastros' },
  { code: 'parties.create', text: 'Cadastrar clientes', module: 'parties', moduleName: 'Cadastros' },
  { code: 'projects.view', text: 'Ver contratos do aplicativo', module: 'projects', moduleName: 'Projetos' },
  { code: 'projects.register_external', text: 'Registrar contratos do aplicativo', module: 'projects', moduleName: 'Projetos' },
  { code: 'finance.view', text: 'Ver títulos, lotes e fechamentos', module: 'finance', moduleName: 'Caixa e pagamentos' },
  { code: 'finance.create', text: 'Lançar títulos, lotes e fechamentos', module: 'finance', moduleName: 'Caixa e pagamentos' },
  { code: 'finance.edit', text: 'Alterar e cancelar títulos do aplicativo', module: 'finance', moduleName: 'Caixa e pagamentos' },
]

const EVENT_LABELS: Record<string, string> = {
  'receivable.issued': 'Título emitido',
  'receivable.settled': 'Título pago',
  'period_closing.accepted': 'Fechamento aceito',
  'period_closing.rejected': 'Fechamento recusado',
}

const BATCH_TYPES: Record<string, { label: string; sign: 1 | -1 }> = {
  recebimento: { label: 'Recebimento', sign: 1 },
  adiantamento_cliente: { label: 'Adiantamento de cliente', sign: 1 },
  repasse_terceiros: { label: 'Repasse a terceiros', sign: -1 },
  taxa_gateway: { label: 'Taxa do gateway', sign: -1 },
  transferencia: { label: 'Transferência', sign: -1 },
  ajuste: { label: 'Ajuste', sign: 1 },
}

/** Conta do plano e centro de custo de cada tipo de linha do fechamento (o mapa de contas da INT-13, já completo). */
const CLOSING_MAP: Record<string, { code: string; name: string; group: 'GrossRevenue' | 'Deductions' | 'Costs' | 'OperatingExpenses' }> = {
  receita: { code: '1.4', name: 'Receita de intermediação', group: 'GrossRevenue' },
  deducao_imposto: { code: '2.1', name: 'Impostos sobre a receita', group: 'Deductions' },
  custo_repasse: { code: '3.2', name: 'Repasses a terceiros', group: 'Costs' },
  taxa: { code: '3.7', name: 'Taxas de meios de pagamento', group: 'OperatingExpenses' },
  ajuste: { code: '1.4', name: 'Receita de intermediação', group: 'GrossRevenue' },
}

export interface Req {
  method: string
  path: string
  query: URLSearchParams
  headers: Record<string, string>
  raw: string
  body: unknown
}

export interface Reply {
  status: number
  body?: unknown
}

interface Connection {
  id: string
  accessToken: string
  refreshToken: string
  webhookSecret: string
  scopes: string[]
  connectedAt: string
}

interface PendingCode {
  code: string
  challenge: string
  redirectUri: string
  scope: string
}

interface ReceivableState {
  externalId: string
  number: string
  partyExternalId: string
  contractExternalId: string
  competence: string
  amount: number
  dueDate: string
  status: 'open' | 'paid'
  paidOn: string | null
}

interface BatchState {
  row: SettlementBatchRow
  lines: SettlementBatchLineRow[]
  transactions: ReconTransaction[]
}

interface Delivery {
  row: OutboundDeliveryRow
  body: string
  resource: string
  statusCode: number | null
}

const today = () => new Date().toISOString().slice(0, 10)
const now = () => new Date().toISOString()
const round2 = (v: number) => Math.round(v * 100) / 100
const sum = (values: number[]) => round2(values.reduce((s, v) => s + v, 0))
const b64url = (buf: Buffer) => buf.toString('base64').replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '')
const problem = (status: number, code: string, title: string, extra: Record<string, unknown> = {}): Reply => ({ status, body: { status, code, title, detail: title, ...extra } })

/** Corpo do pedido simulado, sem quebrar quando vem vazio. */
function postData(route: Route): Record<string, unknown> {
  try {
    return (route.request().postDataJSON() as Record<string, unknown> | null) ?? {}
  } catch {
    return {}
  }
}

function moduleOf(code: string, name: string, area: string, order: number): MyModule {
  return { code, name, area, order, description: 'O que ' + name + ' faz.', released: true, enabled: true, actions: ['view', 'create', 'edit', 'approve', 'delete'], hidden: false }
}

/**
 * O estado de uma empresa de teste com o aplicativo parceiro: cadastro na plataforma, conexão, cadastros que o aplicativo mandou, avisos enviados, lotes,
 * extrato, conciliação, fechamentos e o que eles lançaram no DRE e no resultado do contrato.
 */
export class PartnerSandbox {
  app: PartnerAppDetail | null = null
  secrets: PartnerAppSecretRow[] = []
  /** O segredo de teste em claro: só para conferir o `client_secret_basic` do aplicativo falso. */
  private testSecret: string | null = null
  releases: PartnerAppReleaseRow[] = []
  connection: Connection | null = null
  private intent: string | null = null
  private pendingCode: PendingCode | null = null
  private idempotency = new Map<string, { hash: string; reply: Reply }>()
  parties = new Map<string, { externalId: string; legalName: string; document: string }>()
  contracts = new Map<string, { externalId: string; partyExternalId: string; title: string }>()
  receivables = new Map<string, ReceivableState>()
  deliveries: Delivery[] = []
  /** Para onde os avisos vão de verdade: o receptor do aplicativo falso (o endereço cadastrado é https e fictício). */
  webhookTarget: string | null = null
  batches: BatchState[] = []
  statement: ReconLine[] = []
  done: ReconDone[] = []
  closings: PartnerClosingDetail[] = []
  private closingBodies = new Map<string, string>()
  refusals: PartnerClosingRefusalView[] = []
  locked = new Set<string>()
  private server: Server | null = null
  private sequence = 0

  private next(prefix: string) {
    this.sequence += 1
    return `${prefix}${this.sequence}`
  }

  // ───────────────────────────── Atalhos de preparo (fluxos que não testam a conexão) ─────────────────────────────

  /** Aplicativo já cadastrado, em teste, com credencial de teste e liberado para a empresa de teste (o fluxo "Conectar e cobrar" faz isso pela tela). */
  seedReleasedApp() {
    this.app = this.newApp({
      clientId: PARTNER.clientId, name: PARTNER.name, description: 'Aplicativo fictício do teste.', technicalContactName: PARTNER.contactName, technicalContactEmail: PARTNER.contactEmail,
      technicalContactPhone: null, startUrl: `${PARTNER.origin}/conectar`, redirectUris: [`${PARTNER.origin}/retorno`], webhookUrl: `${PARTNER.origin}/avisos`, requiresPairing: false,
      allowedScopes: SCOPES.map((s) => s.code), eventTypes: Object.keys(EVENT_LABELS),
    })
    this.app.status = 'Testing'
    this.issueSecret()
    this.release()
  }

  /** Conexão ativa, como depois do consentimento com 2FA e da troca do código (o fluxo "Conectar e cobrar" faz isso pelas telas). */
  seedConnection(): OAuthTokenResponse {
    if (!this.app) this.seedReleasedApp()
    return this.openConnection(this.app!.allowedScopes)
  }

  // ───────────────────────────── Servidor HTTP do ERP para o aplicativo falso ─────────────────────────────

  /** Sobe o servidor local que atende `/api/v1/oauth/token` e `/api/v1/integration/*` por HTTP. Devolve o endereço base. */
  async listen(): Promise<string> {
    this.server = createServer((request, response) => {
      void readBody(request).then(async (raw) => {
        const url = new URL(request.url ?? '/', 'http://localhost')
        const headers = Object.fromEntries(Object.entries(request.headers).map(([k, v]) => [k.toLowerCase(), Array.isArray(v) ? v.join(',') : v ?? '']))
        const type = headers['content-type'] ?? ''
        const body = raw.length === 0 ? null : type.includes('application/x-www-form-urlencoded') ? Object.fromEntries(new URLSearchParams(raw)) : JSON.parse(raw)
        const reply = await this.integration({ method: request.method ?? 'GET', path: url.pathname, query: url.searchParams, headers, raw, body })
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

  /** A API do aplicativo (ADR 0058): token OAuth e rotas de integração, com as regras que os E2E exercitam. */
  async integration(req: Req): Promise<Reply> {
    if (req.method === 'POST' && req.path === '/api/v1/oauth/token') return this.token(req)
    if (!req.path.startsWith('/api/v1/integration/')) return problem(404, 'not_found', 'Rota inexistente.')
    const c = this.connection
    if (!c || req.headers.authorization !== `Bearer ${c.accessToken}`) return problem(401, 'invalid_token', 'Token inválido ou vencido.')
    if (req.method === 'GET') return this.read(req.path)

    // Toda escrita leva Idempotency-Key: a mesma chave com o mesmo corpo devolve a mesma resposta; com outro corpo, idempotency_key_reused.
    const key = req.headers['idempotency-key']
    if (!key) return problem(400, 'idempotency_key_required', 'Mande o cabeçalho Idempotency-Key.')
    const hash = createHash('sha256').update(`${req.method} ${req.path}\n${req.raw}`).digest('hex')
    const seen = this.idempotency.get(key)
    if (seen) return seen.hash === hash ? seen.reply : problem(422, 'idempotency_key_reused', 'A chave já foi usada com outro corpo.')
    const reply = await this.write(req)
    this.idempotency.set(key, { hash, reply })
    return reply
  }

  private token(req: Req): Reply {
    const form = (req.body ?? {}) as Record<string, string>
    const basic = Buffer.from((req.headers.authorization ?? '').replace(/^Basic /, ''), 'base64').toString('utf8')
    const [clientId, secret] = basic.split(':')
    if (!this.app || clientId !== this.app.clientId || !this.testSecret || secret !== this.testSecret) return { status: 401, body: { error: 'invalid_client' } }
    const pending = this.pendingCode
    const verifier = form.code_verifier ?? ''
    const challenge = b64url(createHash('sha256').update(verifier).digest())
    if (form.grant_type !== 'authorization_code' || !pending || form.code !== pending.code || form.redirect_uri !== pending.redirectUri || challenge !== pending.challenge) {
      return { status: 400, body: { error: 'invalid_grant' } }
    }
    this.pendingCode = null
    return { status: 200, body: this.openConnection(pending.scope.split(' ')) }
  }

  private openConnection(scopes: string[]): OAuthTokenResponse {
    this.connection = {
      id: randomUUID(), accessToken: 'bqa_' + randomBytes(16).toString('hex'), refreshToken: 'bqr_' + randomBytes(16).toString('hex'),
      webhookSecret: randomBytes(32).toString('hex'), scopes, connectedAt: now(),
    }
    const release = this.releases[0]
    if (release) release.connection = 'Connected'
    const c = this.connection
    return { access_token: c.accessToken, token_type: 'Bearer', expires_in: 900, refresh_token: c.refreshToken, scope: scopes.join(' '), connection_id: c.id, webhook_secret: c.webhookSecret }
  }

  private read(path: string): Reply {
    const receivable = /^\/api\/v1\/integration\/receivables\/([^/]+)$/.exec(path)
    if (receivable) {
      const r = this.receivables.get(decodeURIComponent(receivable[1]))
      return r ? { status: 200, body: this.receivableView(r) } : problem(404, 'not_found', 'Título não encontrado.')
    }
    return problem(404, 'not_found', 'Rota inexistente.')
  }

  private async write(req: Req): Promise<Reply> {
    const body = (req.body ?? {}) as Record<string, unknown>
    let m: RegExpExecArray | null
    if (req.method === 'PUT' && (m = /^\/api\/v1\/integration\/parties\/([^/]+)$/.exec(req.path))) {
      const externalId = decodeURIComponent(m[1])
      const existed = this.parties.has(externalId)
      this.parties.set(externalId, { externalId, legalName: String(body.legalName), document: String(body.document) })
      return { status: existed ? 200 : 201, body: { externalId, kind: 'PJ', name: body.legalName, document: body.document, canBill: true, canInvoice: true, status: existed ? 'unchanged' : 'created' } }
    }
    if (req.method === 'PUT' && (m = /^\/api\/v1\/integration\/contracts\/([^/]+)$/.exec(req.path))) {
      const externalId = decodeURIComponent(m[1])
      const partyExternalId = String(body.partyExternalId)
      if (!this.parties.has(partyExternalId)) return problem(422, 'party_unavailable', 'Cliente pagador não enviado.')
      const existed = this.contracts.has(externalId)
      this.contracts.set(externalId, { externalId, partyExternalId, title: String(body.title) })
      return { status: existed ? 200 : 201, body: { externalId, partyExternalId, number: CONTRACT.number, title: body.title, status: 'active', startsOn: body.startsOn, outcome: existed ? 'unchanged' : 'created' } }
    }
    if (req.method === 'PUT' && (m = /^\/api\/v1\/integration\/receivables\/([^/]+)$/.exec(req.path))) {
      const externalId = decodeURIComponent(m[1])
      const competence = String(body.competence)
      if (this.locked.has(competence)) return problem(409, 'period_closed', 'A competência já foi fechada e travada: corrija com ajuste no próximo fechamento.', { competence })
      if (!this.contracts.has(String(body.contractExternalId))) return problem(422, 'contract_not_found', 'Contrato não enviado.')
      const r: ReceivableState = {
        externalId, number: `CR-2026-${String(this.receivables.size + 42).padStart(5, '0')}`, partyExternalId: String(body.partyExternalId), contractExternalId: String(body.contractExternalId),
        competence, amount: Number(body.amount), dueDate: String(body.dueDate), status: 'open', paidOn: null,
      }
      this.receivables.set(externalId, r)
      await this.notify('receivable.issued', this.receivableEvent(r), `/api/v1/integration/receivables/${externalId}`)
      return { status: 201, body: { ...this.receivableView(r), result: 'created' } }
    }
    if (req.method === 'POST' && (m = /^\/api\/v1\/integration\/sandbox\/receivables\/([^/]+)\/pay$/.exec(req.path))) {
      const r = this.receivables.get(decodeURIComponent(m[1]))
      if (!r) return problem(404, 'not_found', 'Título não encontrado.')
      r.status = 'paid'
      r.paidOn = typeof body.paidOn === 'string' ? body.paidOn : today()
      await this.notify('receivable.settled', this.receivableEvent(r), `/api/v1/integration/receivables/${r.externalId}`)
      return { status: 200, body: this.receivableView(r) }
    }
    if (req.method === 'POST' && req.path === '/api/v1/integration/settlement-batches') return this.receiveBatch(body)
    if (req.method === 'POST' && req.path === '/api/v1/integration/sandbox/statement-lines') return this.receiveStatement(body)
    if (req.method === 'POST' && req.path === '/api/v1/integration/period-closings') return this.receiveClosing(req.raw, body)
    return problem(404, 'not_found', 'Rota inexistente.')
  }

  private receivableView(r: ReceivableState) {
    return {
      externalId: r.externalId, number: r.number, partyExternalId: r.partyExternalId, contractExternalId: r.contractExternalId, competence: r.competence, amount: r.amount,
      dueDate: r.dueDate, status: r.status, paidAmount: r.status === 'paid' ? r.amount : 0, paidOn: r.paidOn, collection: 'erp',
    }
  }

  private receivableEvent(r: ReceivableState) {
    return { external_id: r.externalId, number: r.number, status: r.status, amount: r.amount, due_date: r.dueDate, ...(r.paidOn ? { paid_on: r.paidOn } : {}) }
  }

  /**
   * Aviso de saída (INT-02/INT-10): envelope com `"environment": "test"` (empresa de teste), assinado com HMAC-SHA256 de `"{timestamp}.{corpo}"` pelo segredo da
   * conexão, enviado por POST ao receptor do aplicativo. A entrega fica no registro "Eventos enviados" com o código HTTP da resposta.
   */
  async notify(type: string, data: Record<string, unknown>, resource: string) {
    const c = this.connection
    if (!c) return
    const id = randomUUID()
    const raw = JSON.stringify({ id, type, contract: 1, occurred_at: now(), tenant: SANDBOX_TENANT.key, connection_id: c.id, environment: 'test', data, resource })
    const timestamp = String(Math.floor(Date.now() / 1000))
    const signature = 'v1=' + createHmac('sha256', c.webhookSecret).update(`${timestamp}.${raw}`).digest('hex')
    let statusCode: number | null = null
    if (this.webhookTarget) {
      const response = await fetch(this.webhookTarget, {
        method: 'POST', body: raw,
        headers: {
          'content-type': 'application/json', 'user-agent': 'BemAqui-Webhooks/1', 'BemAqui-Event-Id': id, 'BemAqui-Event-Type': type, 'BemAqui-Timestamp': timestamp,
          'BemAqui-Signature': signature, 'BemAqui-Connection': c.id, 'BemAqui-Environment': 'test',
        },
      }).catch(() => null)
      statusCode = response?.status ?? null
    }
    const delivered = statusCode !== null && statusCode >= 200 && statusCode < 300
    this.deliveries.unshift({
      row: {
        id: this.next('d'), eventId: id, type, typeLabel: EVENT_LABELS[type] ?? type, createdAt: now(), status: delivered ? 'Delivered' : 'Retrying', attempts: 1, lastStatusCode: statusCode,
        lastError: delivered ? null : 'O aplicativo não respondeu 2xx.', nextAttemptAt: null, canResend: delivered, contentPurged: false,
      },
      body: raw, resource, statusCode,
    })
  }

  private receiveBatch(body: Record<string, unknown>): Reply {
    const lines = (body.lines ?? []) as { type: string; amount: number; count: number; contractExternalId?: string; category?: string; memo?: string }[]
    const totals = (body.totals ?? {}) as { in?: number; out?: number; net?: number; lines?: number }
    const effects = lines.map((l) => round2(l.amount * (BATCH_TYPES[l.type]?.sign ?? 1)))
    const totalIn = sum(effects.filter((v) => v > 0))
    const totalOut = sum(effects.filter((v) => v < 0).map((v) => -v))
    if (totals.in !== totalIn || totals.out !== totalOut || totals.lines !== lines.length) {
      return problem(422, 'totals_mismatch', 'A soma das linhas difere dos totais informados.', { expected: { in: totalIn, out: totalOut, lines: lines.length } })
    }
    if (String(body.accountKey) !== BANK.key) return problem(422, 'unknown_account_key', 'A accountKey não está ligada a uma conta.')
    const id = this.next('lote')
    const date = String(body.date)
    const externalId = String(body.externalId)
    const batch: BatchState = {
      row: {
        id, appName: PARTNER.name, externalId, bankAccountId: BANK.id, bankAccountName: BANK.name, date, totalIn, totalOut, net: round2(totalIn - totalOut), lineCount: lines.length,
        status: 'Received', revision: 1, receivedAt: now(), replacedAt: null, checkedWithoutStatementAt: null, checkedWithoutStatementReason: null, gatewayWithoutStatement: false, version: 1,
      },
      lines: lines.map((l, i) => ({
        id: `${id}-l${i + 1}`, sequence: i + 1, type: l.type, typeLabel: BATCH_TYPES[l.type]?.label ?? l.type, amount: l.amount, effect: effects[i], count: l.count,
        contractExternalId: l.contractExternalId ?? null, category: l.category ?? null, memo: l.memo ?? null, accountName: BANK.name, costCenterName: 'Marketplace',
        counterAccountName: null, reconciled: false, changed: false, partial: false,
      })),
      transactions: lines.map((l, i) => ({
        id: `${id}-t${i + 1}`, date, amount: effects[i], description: `${BATCH_TYPES[l.type]?.label ?? l.type} (${l.count} ${l.count === 1 ? 'movimento' : 'movimentos'})`,
        type: effects[i] < 0 ? 'Payment' : 'Receipt', origin: `Lote ${externalId}`, link: '/app/financeiro/liquidacoes', pendingReview: false, reconciled: false, version: 1,
      })),
    }
    this.batches.push(batch)
    return { status: 201, body: { externalId, accountKey: BANK.key, date, status: 'received', revision: 1, totals: { in: totalIn, out: totalOut, net: batch.row.net, lines: lines.length }, result: 'created' } }
  }

  private receiveStatement(body: Record<string, unknown>): Reply {
    if (String(body.accountKey) !== BANK.key) return problem(422, 'unknown_account_key', 'A accountKey não está ligada a uma conta.')
    const lines = (body.lines ?? []) as { date: string; amount: number; description: string }[]
    for (const l of lines) {
      this.statement.push({
        id: this.next('x'), date: l.date, amount: l.amount, description: l.description, kind: 'Pix', counterpartyName: null, counterpartyDocument: null, source: 'Api', bankVerified: true,
        status: 'Pending', importedByName: null, blocked: false, blockedReason: null, version: 1,
      })
    }
    return { status: 200, body: { added: lines.length, batchId: randomUUID(), newCount: lines.length, duplicateCount: 0, rejectedCount: 0 } }
  }

  private receiveClosing(raw: string, body: Record<string, unknown>): Reply {
    const externalId = String(body.externalId)
    const competence = String(body.competence)
    if (this.locked.has(competence)) return problem(409, 'period_closed', 'A competência já foi fechada e travada: corrija com ajuste no próximo fechamento.', { competence })
    const previous = this.closingBodies.get(externalId)
    if (previous !== undefined) return previous === raw ? { status: 200, body: { externalId, competence, outcome: 'unchanged' } } : problem(409, 'external_id_conflict', 'O externalId já existe com outro conteúdo.')
    const lines = (body.lines ?? []) as { contractExternalId: string; type: string; amount: number; category?: string; memo?: string }[]
    const totals = (body.totals ?? {}) as { byType?: Record<string, number>; contracts?: number; lines?: number; result?: number }
    const byType: Record<string, number> = {}
    for (const l of lines) byType[l.type] = round2((byType[l.type] ?? 0) + l.amount)
    const result = round2((byType.receita ?? 0) - (byType.deducao_imposto ?? 0) - (byType.custo_repasse ?? 0) - (byType.taxa ?? 0) + (byType.ajuste ?? 0))
    const mismatch = Object.keys({ ...byType, ...(totals.byType ?? {}) }).some((t) => round2(totals.byType?.[t] ?? 0) !== round2(byType[t] ?? 0)) || totals.result !== result
    const unknown = lines.filter((l) => !this.contracts.has(l.contractExternalId)).map((l) => l.contractExternalId)

    // Validado inteiro (INT-09a): qualquer erro recusa tudo, com os motivos por contrato, e nada é gravado (fica em "Recusados na chegada").
    if (mismatch || unknown.length > 0) {
      const reasons = [
        ...(mismatch ? [{ contractExternalId: null, reasons: [{ code: 'totals_mismatch', message: 'A soma das linhas difere dos totais informados.', informed: totals.result ?? null, computed: result }] }] : []),
        ...[...new Set(unknown)].map((c) => ({ contractExternalId: c, reasons: [{ code: 'contract_not_found', message: 'Contrato não enviado.' }] })),
      ]
      this.refusals.unshift({ id: this.next('rec'), clientId: PARTNER.clientId, appName: PARTNER.name, externalId, competence, receivedAt: now(), lineCount: lines.length, reasons })
      return problem(422, 'closing_rejected', 'Fechamento recusado: veja os motivos por contrato.', { reasons })
    }
    if (this.closings.some((c) => c.summary.competence === competence && c.summary.status === 'AwaitingAcceptance')) return problem(409, 'closing_pending', 'Já há fechamento dessa competência aguardando aceite.')

    this.closingBodies.set(externalId, raw)
    const contracts: PartnerClosingContractDetail[] = [...new Set(lines.map((l) => l.contractExternalId))].map((ext) => {
      const own = lines.filter((l) => l.contractExternalId === ext)
      const t = (type: string) => sum(own.filter((l) => l.type === type).map((l) => l.amount))
      return {
        contractExternalId: ext, contractId: CONTRACT.id, projectId: null, contractNumber: CONTRACT.number, lineCount: own.length, revenue: t('receita'), taxDeductions: t('deducao_imposto'),
        passThroughCosts: t('custo_repasse'), fees: t('taxa'), adjustments: t('ajuste'), result: round2(t('receita') - t('deducao_imposto') - t('custo_repasse') - t('taxa') + t('ajuste')),
        advancesOpening: null, advancesTopups: null, advancesConsumed: null, advancesClosing: null, advancesLedger: null,
        lines: own.map((l, i) => ({
          position: i + 1, type: l.type, category: l.category ?? null, amount: l.amount, adjustsCompetence: null, accountCode: CLOSING_MAP[l.type]?.code ?? '9.9',
          accountName: CLOSING_MAP[l.type]?.name ?? 'A classificar', costCenterName: 'Marketplace', memo: l.memo ?? null,
        })),
      }
    })
    const id = this.next('fech')
    this.closings.unshift({
      summary: {
        id, clientId: PARTNER.clientId, appName: PARTNER.name, externalId, competence, status: 'AwaitingAcceptance', receivedAt: now(), lineCount: lines.length, contractCount: contracts.length,
        revenue: byType.receita ?? 0, taxDeductions: byType.deducao_imposto ?? 0, passThroughCosts: byType.custo_repasse ?? 0, fees: byType.taxa ?? 0, adjustments: byType.ajuste ?? 0, result,
        warningCount: 0, autoAccepted: false,
      },
      checks: [
        { code: 'totals', label: 'Soma das linhas', state: 'Ok', message: 'As linhas somam os totais informados.' },
        { code: 'contracts', label: 'Contratos', state: 'Ok', message: 'Todos os contratos são do aplicativo e estão ativos na competência.' },
        { code: 'map', label: 'Mapa de contas', state: 'Ok', message: 'Todos os tipos têm conta e centro de custo.' },
        { code: 'cash', label: 'Caixa × lotes', state: 'NotSent', message: 'O aplicativo não mandou a conferência de caixa.' },
      ],
      customerAdvances: null, cashCheck: null, warnings: [], contracts, decision: null, inactiveContracts: [],
    })
    return { status: 201, body: { externalId, competence, status: 'awaiting_acceptance', totals: { byType, contracts: contracts.length, lines: lines.length, result }, outcome: 'created' } }
  }

  // ───────────────────────────── Telas (page.route) ─────────────────────────────

  /** As rotas das telas que os três fluxos usam, para o `mockApi`. */
  routes(): Record<string, Handler> {
    return { ...this.platformRoutes(), ...this.tenantRoutes(), ...this.financeRoutes() }
  }

  private newApp(input: PartnerAppInput): PartnerAppDetail {
    return {
      id: randomUUID(), clientId: input.clientId ?? '', name: input.name ?? '', description: input.description ?? '', hasLogo: false, technicalContactName: input.technicalContactName ?? '',
      technicalContactEmail: input.technicalContactEmail ?? '', technicalContactPhone: input.technicalContactPhone, startUrl: input.startUrl ?? '', redirectUris: input.redirectUris ?? [],
      webhookUrl: input.webhookUrl ?? '', requiresPairing: input.requiresPairing, allowedScopes: input.allowedScopes ?? [], eventTypes: input.eventTypes ?? [], status: 'Draft', statusReason: null,
      statusChangedAt: null, statusChangedBy: null, everPromoted: false, version: 1, nextStep: null, problems: {}, hasLiveTestSecret: false, hasLiveProductionSecret: false, releasedTenants: 0,
      createdAt: now(),
    }
  }

  private issueSecret(): PartnerAppSecretIssued {
    const app = this.app!
    this.testSecret = 'bqa_test_' + randomBytes(24).toString('hex')
    this.secrets.push({ id: this.next('s'), label: this.testSecret.slice(-4), environment: 'Test', createdAt: now(), createdBy: 'Plataforma', expiresAt: null, revokedAt: null, state: 'Active' })
    app.hasLiveTestSecret = true
    app.version += 1
    return { clientId: app.clientId, environment: 'Test', secret: this.testSecret, previousValidUntil: null, applied: true }
  }

  private release(): PartnerAppReleaseRow {
    const row: PartnerAppReleaseRow = {
      tenantId: SANDBOX_TENANT.id, tenantKey: SANDBOX_TENANT.key, tenantName: SANDBOX_TENANT.name, releasedAt: now(), releasedBy: 'Plataforma', moduleReleased: true,
      connection: this.connection ? 'Connected' : 'NotConnected', lastUsedAt: null, unavailable: false,
    }
    this.releases = [row]
    this.app!.releasedTenants = 1
    return row
  }

  private platformRoutes(): Record<string, Handler> {
    const totpOk = (route: Route) => postData(route).totpCode === TOTP
    const wrongCode = (route: Route) => json(route, { status: 422, code: 'auth.2fa_invalid_code', title: 'Código incorreto.' }, 422)
    const sandboxTenant: TenantRow = {
      id: SANDBOX_TENANT.id, key: SANDBOX_TENANT.key, legalName: SANDBOX_TENANT.name, tradeName: SANDBOX_TENANT.name, document: null, primaryHost: `${SANDBOX_TENANT.key}.bemaqui.example`,
      plan: 'Teste', status: 'Active', schemaVersion: null, createdAt: '2026-12-01T12:00:00Z', isSandbox: true,
    }
    const options: PartnerAppOptions = {
      scopes: SCOPES,
      eventTypes: Object.entries(EVENT_LABELS).map(([type, label]) => ({ type, label, scope: 'finance.view' })),
    }
    const modules: ModuleRelease[] = [{ code: 'partner_apps', name: 'Aplicativos parceiros', area: 'Sistema', description: 'Aplicativos parceiros.', released: true, inPlan: false, isException: true, inProfile: false }]
    return {
      'GET /api/v1/platform/me': (r) => json(r, { adminId: 'a1' }),
      'GET /api/v1/platform/partner-apps': (r) => json(r, {
        items: this.app ? [{ clientId: this.app.clientId, name: this.app.name, hasLogo: false, status: this.app.status, releasedTenants: this.app.releasedTenants }] : [],
        page: 1, pageSize: 20, total: this.app ? 1 : 0,
      }),
      'GET /api/v1/platform/partner-apps/options': (r) => json(r, options),
      'POST /api/v1/platform/partner-apps': (r) => {
        this.app = this.newApp(postData(r) as unknown as PartnerAppInput)
        return json(r, this.app, 201)
      },
      'GET /api/v1/platform/partner-apps/*': (r) => (this.app ? json(r, this.app) : json(r, { status: 404, code: 'not_found', title: 'Aplicativo não encontrado.' }, 404)),
      'GET /api/v1/platform/partner-apps/*/history': (r) => json(r, { items: [], page: 1, pageSize: 20, total: 0 }),
      'POST /api/v1/platform/partner-apps/*/transitions': (r) => {
        const input = postData(r)
        const app = this.app!
        app.status = String(input.to)
        app.statusChangedAt = now()
        app.statusChangedBy = 'Plataforma'
        app.everPromoted = true
        app.version += 1
        const result: PartnerAppTransitionResult = { app, applied: true }
        return json(r, result)
      },
      'GET /api/v1/platform/partner-apps/*/credentials': (r) => json(r, this.secrets),
      'POST /api/v1/platform/partner-apps/*/credentials/*/generate': (r) => (totpOk(r) ? json(r, this.issueSecret()) : wrongCode(r)),
      'GET /api/v1/platform/partner-apps/*/releases': (r) => {
        const view: PartnerAppReleasesView = { releases: this.releases, pendingWithdrawals: [], lastCallAt: null }
        return json(r, view)
      },
      'POST /api/v1/platform/partner-apps/*/releases': (r) => (totpOk(r) ? json(r, this.release(), 201) : wrongCode(r)),
      'GET /api/v1/platform/tenants': (r) => {
        const q = new URL(r.request().url()).searchParams.get('q')?.toLowerCase() ?? ''
        const items = [sandboxTenant].filter((t) => t.key.includes(q) || t.legalName.toLowerCase().includes(q))
        const page: PagedListOfTenantRow = { items, page: 1, pageSize: 8, total: items.length }
        return json(r, page)
      },
      'GET /api/v1/platform/tenants/*/modules': (r) => json(r, modules),
    }
  }

  private partnerPage(): PartnerAppPage {
    const app = this.app!
    const scopes: AppScopeView[] = app.allowedScopes.map((s) => ({ scope: s, text: SCOPES.find((x) => x.code === s)?.text ?? s }))
    const c = this.connection
    return {
      clientId: app.clientId, name: app.name, description: app.description, hasLogo: false, appStatus: app.status, configured: true, requiresPairing: false, receivesEvents: true,
      allowedScopes: scopes, notHeld: [],
      connection: c ? {
        id: c.id, status: 'Active', reason: 'None', statusText: 'Conectado', reasonText: '', accountLabel: null, grantorUserId: 'u1', grantorName: 'Ana Souza', connectedAt: c.connectedAt,
        reconsentDueAt: '2027-12-01T12:00:00Z', lastUsedAt: null, revokedAt: null, scopes: scopes.filter((s) => c.scopes.includes(s.scope)), canGain: [],
      } : null,
    }
  }

  private tenantRoutes(): Record<string, Handler> {
    const permissions: MyPermissionsResponse = {
      permissions: [], isOwner: true, version: '1', profiles: [], areaLabels: {}, vocabulary: {}, sandbox: true,
      modules: [...allModules().map((m) => ({ ...m, hidden: false })), moduleOf('partner_apps', 'Aplicativos parceiros', 'Sistema', 200), moduleOf('dashboard', 'Painel do proprietário', 'Visão geral', 0)]
        .filter((m, i, all) => all.findIndex((x) => x.code === m.code) === i),
    }
    const scopeViews = (scope: string): AppScopeView[] => scope.split(' ').filter(Boolean).map((s) => ({ scope: s, text: SCOPES.find((x) => x.code === s)?.text ?? s }))
    return {
      'GET /api/v1/me/permissions': (r) => json(r, permissions),
      'GET /api/v1/connected-apps/partners/*': (r) => (this.app && this.releases.length > 0 ? json(r, this.partnerPage()) : json(r, { status: 404, code: 'not_found', title: 'Aplicativo não encontrado.' }, 404)),
      // A conexão começa no ERP (INT-01/INT-06b): o ERP leva a pessoa ao início da conexão do aplicativo, com o endereço da empresa e o intent.
      'POST /api/v1/oauth/connect': (r) => {
        this.intent = randomUUID()
        const erp = new URL(r.request().url()).origin
        return json(r, { redirectUrl: `${this.app!.startUrl}?erp=${encodeURIComponent(erp)}&intent=${this.intent}` })
      },
      'POST /api/v1/oauth/authorize/inspect': (r) => {
        const req = postData(r)
        const valid = req.clientId === this.app?.clientId && req.intent === this.intent && this.app?.redirectUris.includes(String(req.redirectUri)) && req.codeChallengeMethod === 'S256'
        const inspection: AuthorizeInspection = valid
          ? { outcome: 'consent', errorCode: null, message: null, redirectTo: null, appName: this.app!.name, accountLabel: null, tenantName: SANDBOX_TENANT.name, granted: scopeViews(String(req.scope)), notHeld: [] }
          : { outcome: 'invalid', errorCode: 'connect_intent_invalid', message: null, redirectTo: null, appName: this.app?.name ?? null, accountLabel: null, tenantName: null, granted: [], notHeld: [] }
        return json(r, inspection)
      },
      // Consentimento com o código do autenticador (INT-01 CA 7): código errado fica na tela; certo, o ERP volta ao aplicativo com code, state e iss.
      'POST /api/v1/oauth/authorize/consent': (r) => {
        const { request, code } = postData(r) as { request: Record<string, string>; code: string }
        if (code !== TOTP) return json(r, { status: 422, code: 'auth.2fa_invalid_code', title: 'Código incorreto.' }, 422)
        const issued = 'cod_' + randomBytes(12).toString('hex')
        this.pendingCode = { code: issued, challenge: request.codeChallenge, redirectUri: request.redirectUri, scope: request.scope }
        this.intent = null
        const iss = new URL(r.request().url()).origin
        return json(r, { redirectTo: `${request.redirectUri}?code=${issued}&state=${encodeURIComponent(request.state)}&iss=${encodeURIComponent(iss)}` })
      },
      'GET /api/v1/connected-apps/partners/*/webhooks/summary': (r) => {
        const last = this.deliveries.find((d) => d.row.status === 'Delivered')
        const summary: OutboundWebhookSummary = {
          connected: !!this.connection, subscriptionId: this.connection ? 'sub1' : null, url: this.app?.webhookUrl ?? null, status: 'Active', healthy: true, failingSince: null, deadLettered: 0,
          lastSuccessAt: last?.row.createdAt ?? null, secretRotatedAt: null, previousValidUntil: null,
          events: Object.entries(EVENT_LABELS).map(([type, label]) => ({ type, label, subscribed: true })), canEdit: true,
        }
        return json(r, summary)
      },
      'GET /api/v1/connected-apps/partners/*/webhooks/deliveries': (r) => {
        const list: OutboundDeliveryList = {
          page: { items: this.deliveries.map((d) => d.row), page: 1, pageSize: 20, total: this.deliveries.length },
          types: Object.entries(EVENT_LABELS).map(([type, label]) => ({ type, label, subscribed: true })), deadLettered: 0,
        }
        return json(r, list)
      },
      'GET /api/v1/connected-apps/partners/*/webhooks/deliveries/*': (r) => {
        const id = new URL(r.request().url()).pathname.split('/').pop()
        const d = this.deliveries.find((x) => x.row.id === id)
        if (!d) return json(r, { status: 404, code: 'not_found', title: 'Aviso não encontrado.' }, 404)
        const detail: OutboundDeliveryDetail = { delivery: d.row, body: d.body, resource: d.resource, attempts: [{ number: 1, at: d.row.createdAt, statusCode: d.statusCode, durationMs: 42, error: d.row.lastError }] }
        return json(r, detail)
      },
    }
  }

  // ───────────────────────────── Financeiro: liquidações, conciliação, fechamentos, DRE e contrato ─────────────────────────────

  private batchStatus(b: BatchState) {
    const reconciled = b.lines.filter((l) => l.reconciled).length
    b.row.status = reconciled === 0 ? 'Received' : reconciled === b.lines.length ? 'Reconciled' : 'PartiallyReconciled'
  }

  private markReconciled(lineIds: string[], txIds: string[], kind: ReconDone['kind'], reason: string): ReconDone {
    const lines = this.statement.filter((l) => lineIds.includes(l.id))
    for (const l of lines) { l.status = 'Reconciled'; l.version += 1 }
    const txs: ReconTransaction[] = []
    for (const b of this.batches) {
      b.transactions.forEach((t, i) => {
        if (!txIds.includes(t.id)) return
        t.reconciled = true
        t.version += 1
        b.lines[i].reconciled = true
        txs.push(t)
      })
      this.batchStatus(b)
    }
    const done: ReconDone = { id: this.next('c'), kind, confidence: kind === 'Suggested' ? 'High' : null, reason, lines, transactions: txs, createdByName: 'Ana Souza', createdAt: now(), inClosedPeriod: false, version: 1 }
    this.done.unshift(done)
    return done
  }

  /** A conciliação da conta (BNK-03b + INT-14b): par 1 ↔ 1 por valor e data; linha resumida de vários movimentos vira grupo N ↔ 1 com as linhas do mesmo dia. */
  reconciliation(from: string, to: string): ReconciliationView {
    const inPeriod = (d: string) => d >= from && d <= to
    const pending = this.statement.filter((l) => l.status === 'Pending' && inPeriod(l.date))
    const open = this.batches.flatMap((b) => b.transactions.map((t, i) => ({ t, b, line: b.lines[i] }))).filter((x) => !x.t.reconciled && inPeriod(x.t.date))
    const used = new Set<string>()
    const pairs: ReconPair[] = []
    for (const x of open.filter((o) => o.line.count === 1)) {
      const match = pending.find((l) => !used.has(l.id) && l.amount === x.t.amount && l.date === x.t.date)
      if (!match) continue
      used.add(match.id)
      pairs.push({ line: match, transaction: x.t, confidence: 'High', reason: 'Mesmo valor e mesma data' })
    }
    const groups: ReconGroup[] = []
    for (const x of open.filter((o) => o.line.count > 1)) {
      const candidates = pending.filter((l) => !used.has(l.id) && l.date === x.t.date && Math.sign(l.amount) === Math.sign(x.t.amount))
      if (candidates.length === 0) continue
      candidates.forEach((c) => used.add(c.id))
      const selectedSum = sum(candidates.map((c) => c.amount))
      groups.push({
        transaction: x.t, count: x.line.count, batchId: x.b.row.id, batchExternalId: x.b.row.externalId, appName: PARTNER.name, typeLabel: x.line.typeLabel, amount: x.t.amount, alreadyLinked: 0,
        remaining: x.t.amount, candidates, selected: candidates.map((c) => c.id), selectedSum, selectedCount: candidates.length, difference: round2(x.t.amount - selectedSum),
        exact: selectedSum === x.t.amount, blocked: false, blockedReason: null,
      })
    }
    const paired = new Set([...pairs.map((p) => p.transaction.id), ...groups.map((g) => g.transaction.id)])
    const bankOnly: ReconUnpairedLine[] = pending.filter((l) => !used.has(l.id)).map((line) => ({ line, action: null, canBankEntry: false, suggestRule: false }))
    const systemOnly: ReconUnpairedTransaction[] = open.filter((x) => !paired.has(x.t.id)).map((x) => ({ transaction: x.t, daysWithoutBank: 0, stale: false }))
    const hasStatement = this.statement.length > 0
    const bank = sum(this.statement.map((l) => l.amount))
    const system = sum(this.batches.flatMap((b) => b.transactions.map((t) => t.amount)))
    return {
      accountId: BANK.id, accountName: BANK.name, from, to, hasStatement, pairs, bankOnly, systemOnly, done: this.done.filter((d) => d.lines.some((l) => inPeriod(l.date))),
      totals: {
        pending: pending.length, reconciled: this.statement.filter((l) => l.status === 'Reconciled').length, ignored: 0, balanceDate: hasStatement ? to : null,
        bankBalance: hasStatement ? bank : null, systemBalance: hasStatement ? system : null, difference: hasStatement ? round2(bank - system) : null,
      },
      reconciledUntil: null, closedUntil: null, ofxBankEntryCap: 500, counterpartyMasked: false, groups,
    }
  }

  private contractResultClosings(): ContractResultClosing[] {
    return this.closings.filter((c) => c.summary.status === 'Accepted').map((c) => {
      const k = c.contracts.find((x) => x.contractId === CONTRACT.id)!
      return {
        closingId: c.summary.id, competence: c.summary.competence, appName: c.summary.appName, revenue: k.revenue, taxDeductions: k.taxDeductions, passThroughCosts: k.passThroughCosts,
        fees: k.fees, adjustments: k.adjustments, result: k.result, adjustsCompetences: [],
      }
    })
  }

  /** O DRE na competência dos fechamentos aceitos (INT-09b): receita, deduções, custo de repasse e taxa nas contas do mapa. */
  dre(): DreReport {
    const accepted = this.closings.filter((c) => c.summary.status === 'Accepted')
    const competences = [...new Set(accepted.map((c) => c.summary.competence))].sort()
    const months = competences.map((c) => `${c}-01`)
    const per = (pick: (s: PartnerClosingDetail['summary']) => number) => competences.map((m) => sum(accepted.filter((c) => c.summary.competence === m).map((c) => pick(c.summary))))
    const revenue = per((s) => s.revenue + s.adjustments)
    const deductions = per((s) => s.taxDeductions)
    const costs = per((s) => s.passThroughCosts)
    const opex = per((s) => s.fees)
    const net = revenue.map((v, i) => round2(v - deductions[i]))
    const gross = net.map((v, i) => round2(v - costs[i]))
    const operating = gross.map((v, i) => round2(v - opex[i]))
    const row = (key: string, kind: DreRow['kind'], label: string, values: number[], group: DreRow['group'] = null): DreRow => ({
      key, kind, label, group, accountId: null, code: null, parentKey: null, level: 1, values, total: sum(values), percentOfNetRevenue: null, delta: null, deltaPercent: null,
      criticalWhenNegative: kind === 'Subtotal', hasChildren: false,
    })
    const zero = competences.map(() => 0)
    return {
      from: months[0] ?? '2026-11-01', to: months[months.length - 1] ?? '2026-11-01', months: months.map((month) => ({ month, isProvisional: true, changed: false })),
      rows: [
        row('group:GrossRevenue', 'Group', 'Receita bruta', revenue, 'GrossRevenue'),
        row('group:Deductions', 'Group', '(−) Deduções', deductions, 'Deductions'),
        row('subtotal:NetRevenue', 'Subtotal', '= Receita líquida', net),
        row('group:Costs', 'Group', '(−) Custos', costs, 'Costs'),
        row('subtotal:GrossProfit', 'Subtotal', '= Lucro bruto', gross),
        row('group:OperatingExpenses', 'Group', '(−) Despesas operacionais', opex, 'OperatingExpenses'),
        row('subtotal:OperatingResult', 'Subtotal', '= Resultado operacional', operating),
        row('group:FinancialResult', 'Group', '(±) Resultado financeiro', zero, 'FinancialResult'),
        row('group:OtherResults', 'Group', '(±) Outros resultados', zero, 'OtherResults'),
        row('subtotal:PeriodResult', 'Subtotal', '= Resultado do período', operating),
      ],
      isProvisional: true, hasEntries: accepted.length > 0, toClassify: [], changes: null, lastViewedAt: null, pendingParameters: 0,
    }
  }

  private financeRoutes(): Record<string, Handler> {
    const contract: ContractDetail = {
      id: CONTRACT.id, number: CONTRACT.number, status: 'Active', partyId: 'c1', partyName: 'Loja Exemplo Comércio Ltda', partyDocument: '11.222.333/0001-81', totalValue: 0,
      signedAt: '2026-11-01', revenueAccountId: null, revenueAccount: null, quoteId: null, quoteNumber: null, quoteRevision: null, projectId: null, projectNumber: null, projectName: null,
      createdAt: '2026-11-01T12:00:00Z', milestones: [], receivables: 1, version: 1, executionKind: 'Service', subscriptions: 0, externalOrigin: PARTNER.name,
      snapshot: { schema: 'v1', quoteNumber: '', quoteRevision: 0, party: { id: 'c1', name: 'Loja Exemplo Comércio Ltda' }, deliveryDays: null, notes: null, pricingMode: 'Markup', items: [], milestones: [], totalPrice: 0, totalCost: null, marginPct: null },
    }
    const empty = { contracted: 0, billed: 0, received: 0, receivable: 0, overdue: 0 }
    return {
      'GET /api/v1/finance/bank-accounts': (r) => json(r, { items: [{ id: BANK.id, name: BANK.name, kind: 'Bank', isActive: true, isDefault: true }], page: 1, pageSize: 100, total: 1 }),
      'GET /api/v1/finance/chart-of-accounts': (r) => json(r, []),
      'GET /api/v1/finance/settlement-batches': (r) => {
        const page: PagedListOfSettlementBatchRow = { items: this.batches.map((b) => b.row), page: 1, pageSize: 20, total: this.batches.length }
        return json(r, page)
      },
      'GET /api/v1/finance/settlement-batches/*': (r) => {
        const id = new URL(r.request().url()).pathname.split('/').pop()
        const b = this.batches.find((x) => x.row.id === id)
        if (!b) return json(r, { status: 404, code: 'not_found', title: 'Lote não encontrado.' }, 404)
        const detail: SettlementBatchDetail = { batch: b.row, lines: b.lines }
        return json(r, detail)
      },
      'GET /api/v1/finance/bank-accounts/*/reconciliation': (r) => {
        const q = new URL(r.request().url()).searchParams
        return json(r, this.reconciliation(q.get('from') ?? '2000-01-01', q.get('to') ?? '2999-12-31'))
      },
      'POST /api/v1/finance/bank-accounts/*/reconciliations/settlement-group': (r) => {
        const input = postData(r) as { transactionId: string; lines: { id: string }[] }
        const done = this.markReconciled(input.lines.map((l) => l.id), [input.transactionId], 'SettlementGroup', 'Grupo do lote do aplicativo')
        const result: ReconcileGroupResult = { reconciliationId: done.id, lines: done.lines.length, amount: sum(done.lines.map((l) => l.amount)), remaining: 0, complete: true }
        return json(r, result)
      },
      'POST /api/v1/finance/bank-accounts/*/reconciliations': (r) => {
        const input = postData(r) as { lines: { id: string }[]; transactions: { id: string }[] }
        const done = this.markReconciled(input.lines.map((l) => l.id), input.transactions.map((t) => t.id), 'Suggested', 'Mesmo valor e mesma data')
        return json(r, { reconciliationId: done.id, kind: 'Suggested', lines: done.lines.length, transactions: done.transactions.length, amount: sum(done.lines.map((l) => l.amount)) })
      },
      'GET /api/v1/finance/partner-closings': (r) => {
        const page: PartnerClosingsPage = { closings: this.closings.map((c) => c.summary), refusals: this.refusals, apps: [{ clientId: PARTNER.clientId, name: PARTNER.name }], autoAccept: false }
        return json(r, page)
      },
      'GET /api/v1/finance/partner-closings/*': (r) => {
        const id = new URL(r.request().url()).pathname.split('/').pop()
        const c = this.closings.find((x) => x.summary.id === id)
        return c ? json(r, c) : json(r, { status: 404, code: 'not_found', title: 'Fechamento não encontrado.' }, 404)
      },
      // Aceite (INT-09b): lança no DRE e no resultado do contrato, trava a competência para o aplicativo e avisa o aplicativo.
      'POST /api/v1/finance/partner-closings/*/accept': async (r) => {
        const id = new URL(r.request().url()).pathname.split('/').at(-2)
        const c = this.closings.find((x) => x.summary.id === id)!
        c.summary.status = 'Accepted'
        c.decision = { decidedAt: now(), decidedByName: 'Ana Souza', autoAccepted: false, rejectionReason: null, inactiveContractsConfirmed: false, entries: c.summary.lineCount }
        this.locked.add(c.summary.competence)
        await this.notify('period_closing.accepted', { external_id: c.summary.externalId, competence: c.summary.competence, result: c.summary.result }, `/api/v1/integration/period-closings/${c.summary.externalId}`)
        return json(r, { id: c.summary.id, status: 'Accepted', entries: c.summary.lineCount, autoAccepted: false })
      },
      'POST /api/v1/finance/partner-closings/*/reject': async (r) => {
        const id = new URL(r.request().url()).pathname.split('/').at(-2)
        const c = this.closings.find((x) => x.summary.id === id)!
        c.summary.status = 'Rejected'
        c.decision = { decidedAt: now(), decidedByName: 'Ana Souza', autoAccepted: false, rejectionReason: String(postData(r).reason), inactiveContractsConfirmed: false, entries: 0 }
        await this.notify('period_closing.rejected', { external_id: c.summary.externalId, competence: c.summary.competence }, `/api/v1/integration/period-closings/${c.summary.externalId}`)
        return json(r, { id: c.summary.id, status: 'Rejected', entries: 0, autoAccepted: false })
      },
      'GET /api/v1/finance/dre': (r) => json(r, this.dre()),
      'POST /api/v1/finance/dre/view-mark': (r) => r.fulfill({ status: 204 }),
      'GET /api/v1/contracts/*': (r) => json(r, contract),
      'GET /api/v1/contracts/*/result': (r) => {
        const items = this.contractResultClosings()
        const total = (pick: (c: ContractResultClosing) => number) => sum(items.map(pick))
        const view: ContractResultView = {
          contractId: CONTRACT.id, number: CONTRACT.number, projectId: null, projectNumber: null, executionKind: 'Service', subscriptions: 0, titles: this.receivables.size,
          milestones: empty, subscriptionRevenue: null, total: empty, cost: null, mrr: null, updatedAt: now(),
          closings: items.length === 0 ? null : {
            revenue: total((c) => c.revenue), taxDeductions: total((c) => c.taxDeductions), passThroughCosts: total((c) => c.passThroughCosts ?? 0), fees: total((c) => c.fees ?? 0),
            adjustments: total((c) => c.adjustments), result: total((c) => c.result ?? 0), items,
          },
        }
        return json(r, view)
      },
      'GET /api/v1/attachments/Contract/*': (r) => json(r, []),
    }
  }
}

function readBody(request: IncomingMessage): Promise<string> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = []
    request.on('data', (c: Buffer) => chunks.push(c))
    request.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')))
    request.on('error', reject)
  })
}

/** Aviso recebido pelo aplicativo falso, com a conferência da assinatura. */
export interface ReceivedNotice {
  type: string
  headers: Record<string, string>
  body: Record<string, unknown>
  signatureValid: boolean
}

/**
 * O aplicativo do parceiro, falso: fala com o ERP por HTTP (token Bearer do aplicativo, Idempotency-Key em toda escrita, client_secret_basic na troca do código)
 * e tem um receptor de avisos que confere a assinatura como o guia do integrador manda (HMAC-SHA256, tempo constante, janela de 5 minutos).
 */
export class FakePartnerApp {
  received: ReceivedNotice[] = []
  accessToken: string | null = null
  webhookSecret: string | null = null
  clientSecret: string | null = null
  private verifier: string | null = null
  private state: string | null = null
  private receiver: Server | null = null
  private readonly erp: string

  constructor(erp: string) {
    this.erp = erp
  }

  /** Sobe o receptor de avisos e devolve o endereço que o backend simulado usa no lugar do endereço https cadastrado. */
  async listen(): Promise<string> {
    this.receiver = createServer((request, response) => {
      void readBody(request).then((raw) => {
        const headers = Object.fromEntries(Object.entries(request.headers).map(([k, v]) => [k.toLowerCase(), Array.isArray(v) ? v.join(',') : v ?? '']))
        const signatureValid = this.webhookSecret !== null && validSignature(this.webhookSecret, headers['bemaqui-timestamp'] ?? '', raw, headers['bemaqui-signature'] ?? '')
        const body = JSON.parse(raw) as Record<string, unknown>
        this.received.push({ type: String(body.type), headers, body, signatureValid })
        response.writeHead(signatureValid ? 200 : 401)
        response.end()
      })
    })
    await new Promise<void>((resolve) => this.receiver!.listen(0, '127.0.0.1', resolve))
    return `http://127.0.0.1:${(this.receiver.address() as AddressInfo).port}/avisos`
  }

  async close() {
    await new Promise<void>((resolve) => (this.receiver ? this.receiver.close(() => resolve()) : resolve()))
  }

  /** Usa uma conexão já aberta (fluxos que não testam a conexão). */
  use(token: OAuthTokenResponse) {
    this.accessToken = token.access_token
    this.webhookSecret = token.webhook_secret
  }

  /** O endereço de /oauth/authorize com PKCE S256, state e o intent recebido do ERP (passo 3 do guia). */
  authorizeUrl(erp: string, intent: string): string {
    this.verifier = b64url(randomBytes(32))
    this.state = b64url(randomBytes(16))
    const challenge = b64url(createHash('sha256').update(this.verifier).digest())
    const q = new URLSearchParams({
      response_type: 'code', client_id: PARTNER.clientId, redirect_uri: `${PARTNER.origin}/retorno`, scope: SCOPES.map((s) => s.code).join(' '), state: this.state,
      code_challenge: challenge, code_challenge_method: 'S256', intent,
    })
    return `${erp}/oauth/authorize?${q}`
  }

  /** Troca do código (passo 4 do guia): confere o state e troca no /oauth/token, com o segredo de teste por client_secret_basic. */
  async exchange(code: string, state: string): Promise<OAuthTokenResponse> {
    if (state !== this.state) throw new Error('state diferente do enviado')
    const response = await fetch(`${this.erp}/api/v1/oauth/token`, {
      method: 'POST',
      headers: { 'content-type': 'application/x-www-form-urlencoded', authorization: 'Basic ' + Buffer.from(`${PARTNER.clientId}:${this.clientSecret}`).toString('base64') },
      body: new URLSearchParams({ grant_type: 'authorization_code', code, redirect_uri: `${PARTNER.origin}/retorno`, code_verifier: this.verifier ?? '' }).toString(),
    })
    const token = (await response.json()) as OAuthTokenResponse
    if (!response.ok) throw new Error(`troca do código recusada: ${JSON.stringify(token)}`)
    this.use(token)
    return token
  }

  /** Escrita com o token do aplicativo e Idempotency-Key (nova a cada operação lógica; a mesma para repetir a mesma operação). */
  async write(method: 'PUT' | 'POST', path: string, body: unknown, idempotencyKey: string | null = randomUUID()): Promise<{ status: number; body: Record<string, unknown> }> {
    const headers: Record<string, string> = { 'content-type': 'application/json', authorization: `Bearer ${this.accessToken}` }
    if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey
    const response = await fetch(`${this.erp}/api/v1/integration${path}`, { method, headers, body: JSON.stringify(body) })
    return { status: response.status, body: (await response.json()) as Record<string, unknown> }
  }

  async read(path: string): Promise<{ status: number; body: Record<string, unknown> }> {
    const response = await fetch(`${this.erp}/api/v1/integration${path}`, { headers: { authorization: `Bearer ${this.accessToken}` } })
    return { status: response.status, body: (await response.json()) as Record<string, unknown> }
  }
}

/** Conferência do guia do integrador ("Validar a assinatura dos avisos"): v1=<hex> de HMAC-SHA256("{timestamp}.{corpo}"), em tempo constante, até 5 minutos. */
export function validSignature(secret: string, timestamp: string, raw: string, header: string): boolean {
  if (!timestamp || Math.abs(Date.now() / 1000 - Number(timestamp)) > 300) return false
  const expected = Buffer.from('v1=' + createHmac('sha256', secret).update(timestamp + '.').update(raw).digest('hex'))
  return header.split(',').some((v) => {
    const b = Buffer.from(v.trim())
    return b.length === expected.length && timingSafeEqual(b, expected)
  })
}

/**
 * O site do aplicativo falso no navegador: o início da conexão leva a /oauth/authorize do ERP com PKCE; o retorno troca o código (servidor a servidor) e
 * devolve a pessoa à página do aplicativo no ERP com `?conectado=1`, como o guia do integrador descreve.
 */
export async function routePartnerSite(page: Page, app: FakePartnerApp) {
  // O site do parceiro redireciona pelo navegador (sem depender de 3xx simulado pelo Playwright).
  const redirect = (route: Route, url: string) => route.fulfill({
    status: 200, contentType: 'text/html',
    body: `<!doctype html><html lang="pt-BR"><head><title>${PARTNER.name}</title></head><body>Redirecionando…<script>location.replace(${JSON.stringify(url)})</script></body></html>`,
  })
  let erp = ''
  await page.route(`${PARTNER.origin}/**`, async (route) => {
    const url = new URL(route.request().url())
    if (url.pathname === '/conectar') {
      erp = url.searchParams.get('erp') ?? ''
      return redirect(route, app.authorizeUrl(erp, url.searchParams.get('intent') ?? ''))
    }
    if (url.pathname === '/retorno') {
      if (url.searchParams.get('iss') !== erp) return route.fulfill({ status: 400, body: 'iss diferente do ERP que iniciou a conexão' })
      try {
        await app.exchange(url.searchParams.get('code') ?? '', url.searchParams.get('state') ?? '')
      } catch (e) {
        return route.fulfill({ status: 500, body: String(e) })
      }
      return redirect(route, `${erp}/app/configuracoes/integracoes/aplicativos/${PARTNER.clientId}?conectado=1`)
    }
    return route.fulfill({ status: 404, body: 'não encontrado' })
  })
}
