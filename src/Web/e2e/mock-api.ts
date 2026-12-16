import type { Page, Route } from '@playwright/test'

type Handler = (route: Route) => Promise<void> | void
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

/**
 * API simulada para o E2E do front: sessão válida, usuário, tenant e listas vazias. Cada teste pode sobrescrever
 * rotas (ex.: login com 2FA). O backend real é coberto pelos testes de integração (.NET).
 */
export async function mockApi(page: Page, overrides: Record<string, Handler> = {}, options: { session?: boolean } = {}) {
  const session = options.session ?? true
  const defaults: Record<string, Handler> = {
    'POST /api/v1/auth/refresh': (r) => (session ? json(r, { accessToken: 'tok-e2e', expiresAt: '2030-01-01T00:00:00Z' }) : json(r, { code: 'auth.session_expired' }, 422)),
    'GET /api/v1/public/tenant-context': (r) => json(r, { name: 'Konebras', logoUrl: null, status: 'Active' }),
    'GET /api/v1/me': (r) => json(r, { userId: 'u1', tenantId: 't1', name: 'Ana Souza', email: 'ana@konebras.com.br' }),
    'GET /api/v1/me/permissions': (r) => json(r, { permissions: [], isOwner: true, version: '1', modules: allModules() }),
    'GET /api/v1/me/preferences': (r) => json(r, { theme: 'system' }),
    'PUT /api/v1/me/preferences': (r) => json(r, { theme: 'system' }),
    'GET /api/v1/notifications/': (r) => json(r, { page: { items: [], page: 1, pageSize: 10, total: 0 }, unread: 0 }),
    'GET /api/v1/me/agenda': (r) => json(r, { items: [], failures: [], total: 0 }),
    'POST /api/v1/auth/logout': (r) => r.fulfill({ status: 204 }),
    'GET /api/v1/identity/groups': (r) => json(r, []),
    'GET /api/v1/ajuda': (r) => json(r, []),
    'GET /api/v1/ajuda/vistas': (r) => json(r, []),
    'GET /api/v1/identity/users': (r) => json(r, []),
    'GET /api/v1/settings/security': (r) => json(r, { requireTwoFactor: false }),
    'GET /api/v1/settings/security/shopfloor-devices': (r) => json(r, { devices: [], activeCount: 0, maxActive: 10 }),
    'GET /api/v1/settings/ia': (r) => json(r, aiSettings()),
    'GET /api/v1/audit/*/*': (r) => json(r, { items: [], page: 1, pageSize: 20, total: 0 }),
    // "Última compra" na página do item (CMP-04 CA 15): por padrão o item ainda não foi comprado.
    // Seções que entraram depois em telas já cobertas: a resposta vazia válida de cada uma. Sem isto o "{}" genérico derruba a tela inteira
    // (lista que não é lista), e o spec da tela falha por causa de uma seção que ele nem testa.
    // Liberação em produção (LIB-01/02): estado inicial "não liberada", para as telas que ganharam o bloco depois do spec.
    'GET /api/v1/settings/integrations/releases/*': (r) => json(r, { kind: 'bank', state: 'NotReleased', reason: null, notice: null, number: null, requestedAt: null, requestedByName: null, decidedAt: null, pendingSubjectName: null, checks: [], ready: false, isOwner: false, canRequest: false, acknowledgement: '' }),
    'GET /api/v1/platform/tenants/*/releases': (r) => json(r, { tenantKey: 'konebras', isSandbox: false, kinds: [], history: [] }),
    'GET /api/v1/platform/releases': (r) => json(r, []),
    'GET /api/v1/hr/employees/invitable': (r) => json(r, []),
    'GET /api/v1/hr/employees/*/payslips': (r) => json(r, []),
    'GET /api/v1/finance/parties/*/collection': (r) => json(r, { ruleActive: false, sentThisMonth: 0, notices: [], activePause: null, pauses: [], canEdit: false }),
    'GET /api/v1/settings/billing/collection-rule': (r) => json(r, { id: null, isActive: false, sendTime: '09:00', steps: [], replyTo: null, companyEmail: null, placeholders: [], maxSteps: 5, nextRunCount: 0, nextRunDate: '2026-01-01', canEdit: true, version: 0 }),
    'GET /api/v1/assets/parameters': (r) => json(r, { labelWidthMm: 50, labelHeightMm: 25, labelSizeId: null, maintenance: [], accounts: [], costCenters: [], pendingCount: 0 }),
    // OS dos conjuntos (CFG-05b): a OS sem conjunto, para os specs de OS escritos antes do bloco.
    'GET /api/v1/production/production-orders/*/component-orders': (r) => json(r, { orderId: 'of', parentOrderId: null, parentOrderNumber: null, bomReleased: false, fabricatedLines: 0, orders: [], openOrders: 0, depth: 0 }),
    // Roteiro pelo memorial (CFG-06): a OS sem memorial aplicado.
    'GET /api/v1/production/production-orders/*/memorial-routing': (r) => json(r, { applied: false, label: null, removed: [], changed: [], warnings: [], canApply: false, preview: null }),
    'GET /api/v1/purchasing/items/*/last-purchase': (r) => json(r, { status: 404, code: 'last_purchase_not_found', title: 'Este item ainda não foi comprado.' }, 404),
    // Centro de custo no DRE e no fluxo de caixa (FIN-11): por padrão o tenant não usa centro (CA 5), e o filtro não aparece.
    'GET /api/v1/finance/cost-centers': (r) => json(r, []),
    // BNK-05a: fila de lançamentos do extrato a revisar (a conciliação abre com ela; o fallback {} quebraria o items.map).
    'GET /api/v1/finance/reconciliations/to-review': (r) => json(r, []),
    // Especificação no Projeto 360 (CFG-04b): sem memorial validado, o bloco não aparece.
    'GET /api/v1/projects/*/specification': (r) => json(r, { items: [], amendmentPending: false, canRevise: false, canCreateAmendment: false, contractId: '' }),
    // Termos do documento (COM-10a/10b): seção sem modelo e só leitura, para as telas que ganharam a seção depois do spec.
    'GET /api/v1/quotes/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/contracts/*/amendments/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/sales/orders/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/purchasing/purchase-orders/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/purchasing/rfqs/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/production/installations/*/terms': (r) => json(r, documentTerms()),
    'GET /api/v1/assets/maintenance-orders/*/terms': (r) => json(r, documentTerms()),
  }
  const handlers = { ...defaults, ...overrides }

  await page.route('**/api/v1/**', async (route) => {
    const url = new URL(route.request().url())
    const key = `${route.request().method()} ${url.pathname}`
    const bare = key.endsWith('/') ? key.slice(0, -1) : key
    // "*" casa um segmento da rota (ex.: "GET /api/v1/parties/*" para o detalhe por id).
    const matches = (pattern: string) => { const p = pattern.split('/'); const k = bare.split('/'); return p.length === k.length && p.every((seg, i) => seg === '*' || seg === k[i]) }
    const wildcard = Object.keys(handlers).find((k) => k.includes('*') && matches(k))
    const handler = handlers[key] ?? handlers[bare] ?? handlers[bare + '/'] ?? (wildcard ? handlers[wildcard] : undefined)
    if (handler) return handler(route)
    return json(route, {})
  })
}

/** Termos de um documento sem modelo, só leitura (formato de DocumentTermsView). */
export const documentTerms = () => ({
  documentType: 'Document', section: 'Termos e condições', templateId: null, templateName: null, templateRevision: null, text: null, blocks: [], missingFields: [],
  frozen: false, editable: false, options: [], fields: [], version: 0,
})

/** Configuração de IA sem provedor (FND-15), com a lista de provedores e modelos sugeridos. */
export const aiSettings = (configured = false) => ({
  configured,
  provider: configured ? 'anthropic' : null,
  model: configured ? 'claude-haiku-5-5' : null,
  keySetAt: configured ? '2026-10-18T12:00:00Z' : null,
  updatedAt: configured ? '2026-10-18T12:00:00Z' : null,
  providers: [
    { code: 'anthropic', name: 'Anthropic Claude', models: ['claude-haiku-5-5', 'claude-sonnet-5-5'] },
    { code: 'gemini', name: 'Google Gemini', models: ['gemini-2.5-flash'] },
    { code: 'openai', name: 'OpenAI', models: ['gpt-5-mini'] },
  ],
})

export { json }

const CATALOG: [string, string, string][] = [
  ['dashboard', 'Painel do proprietário', 'Visão geral'], ['quotes', 'Orçamentos', 'Comercial'], ['projects', 'Projetos', 'Comercial'], ['parties', 'Cadastros', 'Comercial'],
  ['engineering', 'Engenharia', 'Fábrica'], ['production', 'Produção', 'Fábrica'], ['inventory', 'Estoque', 'Fábrica'], ['purchasing', 'Compras', 'Fábrica'], ['assets', 'Patrimônio', 'Fábrica'],
  ['finance', 'Caixa e pagamentos', 'Financeiro'], ['fiscal', 'Fiscal', 'Financeiro'], ['hr', 'RH', 'Pessoas'], ['kiosk', 'Painel da TV', 'Telas dedicadas'], ['shopfloor', 'App do operador', 'Telas dedicadas'],
  ['identity', 'Usuários e acessos', 'Sistema'], ['settings', 'Configurações', 'Sistema'],
]

/** Formato de /me/permissions; por padrão tudo liberado e com acesso. */
export function allModules(change: Record<string, { released?: boolean; enabled?: boolean }> = {}) {
  return CATALOG.map(([code, name, area], i) => ({ code, name, area, order: i * 10, description: 'O que ' + name + ' faz.', released: true, enabled: true, actions: ['view', 'create', 'edit', 'approve', 'delete'], ...change[code] }))
}
