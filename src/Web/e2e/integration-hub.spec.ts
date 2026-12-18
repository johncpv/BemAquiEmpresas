import { readFileSync } from 'node:fs'
import { expect, type Page, type Route, test } from '@playwright/test'
import { json, mockApi } from './mock-api'

/**
 * Fechamento do guia de integrações (ITG-99): os dois fluxos principais do épico, ponta a ponta na tela.
 * (a) LIB-01 + BNK-02: o Proprietário pede a liberação da cobrança real (ciência e 2FA de novo), o super admin aprova na fila da plataforma (2FA) e o
 *     Proprietário ativa o aviso de pagamento, que antes da liberação ficava bloqueado na pré-condição.
 * (b) ITG-02/03/06: o checklist do Inter na Central marca os passos de dentro pelo dado, o passo de fora é anotado e desfeito, e "Baixar roteiro" baixa o PDF.
 * O backend é simulado em memória, como nos outros E2E do front: nada vai à rede do Inter. As regras reais (pré-condições, impressão digital, anotação,
 * PDF sem segredo) estão nos testes de integração .NET com o fake do Inter (ProductionReleaseTests, InterChecklistTests, IntegrationRoadmapTests).
 */

const ACCOUNT = '0199f1a2-0000-7000-8000-0000000000aa'
const REQUEST = '0199f1a2-0000-7000-8000-0000000000bb'
const SCOPES = ['boleto-cobranca.read', 'boleto-cobranca.write', 'extrato.read', 'webhook.read', 'webhook.write']

type Call = { method: string; path: string; query: string; auth: string | null; body: unknown }

function recorder() {
  const calls: Call[] = []
  const log = (r: Route) => {
    const url = new URL(r.request().url())
    const type = r.request().headers()['content-type'] ?? ''
    // Só o corpo JSON é lido; o multipart da credencial fica de fora (o segredo do formulário não precisa ir ao registro do teste).
    const body: unknown = type.includes('application/json') ? r.request().postDataJSON() : null
    calls.push({ method: r.request().method(), path: url.pathname, query: url.search, auth: r.request().headers()['authorization'] ?? null, body })
  }
  return { calls, log }
}

const twoFactor = (r: Route) => json(r, { title: 'Acesso negado', detail: 'Para continuar, confirme o código da verificação em duas etapas.', code: 'two_factor_required', enrolled: true }, 403)

/** O passo único do 2FA de novo (o servidor pede; o diálogo abre sozinho e a mesma ação é repetida). */
async function confirmStepUp(page: Page) {
  const stepUp = page.getByRole('dialog', { name: 'Confirme o código' })
  await expect(stepUp.getByText('Para continuar, confirme o código da verificação em duas etapas.')).toBeVisible()
  await stepUp.getByLabel('Código do aplicativo').fill('123456')
  await stepUp.getByRole('button', { name: 'Confirmar' }).click()
}

const interDetail = (over: Record<string, unknown> = {}) => ({
  bankAccountId: ACCOUNT, accountName: 'Inter PJ', agency: '0001', account: '1234567-8', configured: true, situation: 'Production', environment: 'Production',
  clientIdMasked: '•••• 9f3a', certificate: { notAfter: '2027-10-26T12:00:00Z', subject: 'CN=Konebras:47225005000186', thumbprint: 'ab'.repeat(32), format: 'Pem', daysToExpire: 300 },
  accountNumber: '12345678', grantedScopes: SCOPES, missingScopes: [], requiredScopes: SCOPES, configuredAt: '2026-12-01T12:00:00Z', configuredByName: 'Ana Souza',
  rotatedAt: null, rotatedByName: null, lastTest: { at: '2026-12-17T12:00:00Z', outcome: 'Ok', message: 'Conexão com o Inter funcionando' }, productionAllowed: false,
  integrationId: 'i1', version: 7, ...over,
})

const interList = (detail: Record<string, unknown>) => ({
  items: [{ bankAccountId: ACCOUNT, name: 'Inter PJ', bankCode: '077', agency: '0001', account: '1234567-8', isInter: true, situation: detail.situation, environment: detail.configured ? detail.environment : null, certificateNotAfter: null }],
  productionAllowed: detail.productionAllowed,
})

const CHECKS = [
  { code: 'production', label: 'Credencial salva em Produção', ok: true, detail: null },
  { code: 'tested', label: 'Conexão testada e funcionando', ok: true, detail: null },
  { code: 'billing_reviewed', label: 'Multa e juros conferidos em Configurações → Cobrança', ok: true, detail: null },
]

/** Backend em memória da liberação (LIB-01), da conta do Inter e do aviso de pagamento (BNK-02), com a fila da plataforma. */
function releaseApi() {
  const { calls, log } = recorder()
  const s = { release: 'NotReleased' as 'NotReleased' | 'Pending' | 'Released', noticeActive: false }
  const view = () => ({
    kind: 'bank', state: s.release, reason: null, notice: null, number: s.release === 'NotReleased' ? null : 7, requestedAt: s.release === 'NotReleased' ? null : '2026-12-18T12:00:00Z',
    requestedByName: s.release === 'NotReleased' ? null : 'Ana Souza', decidedAt: s.release === 'Released' ? '2026-12-18T13:00:00Z' : null, pendingSubjectName: s.release === 'Pending' ? 'Inter PJ' : null,
    checks: CHECKS, ready: true, isOwner: true, canRequest: true, acknowledgement: 'A partir da liberação, os boletos desta empresa são cobrança de verdade.',
  })
  const row = () => ({
    id: REQUEST, number: 7, tenantKey: 'konebras', tenantName: 'Konebras', kind: 'bank', status: s.release === 'Released' ? 'Approved' : 'Pending', manual: false,
    requestedAt: '2026-12-18T12:00:00Z', requestedByName: 'Ana Souza', subjectName: 'Inter PJ', decidedAt: s.release === 'Released' ? '2026-12-18T13:00:00Z' : null,
    decidedByEmail: s.release === 'Released' ? 'admin@bemaquiapp.com.br' : null, decisionReason: null, suspendedAt: null, suspendedByEmail: null, suspensionReason: null,
    checks: CHECKS, facts: [{ label: 'Conta', value: 'Inter PJ' }, { label: 'Ambiente', value: 'Produção' }], hasDocument: false,
  })
  const notice = () => ({
    bankAccountId: ACCOUNT, active: s.noticeActive, mode: 'Automatic', since: s.noticeActive ? '2026-12-18T13:10:00Z' : null, sinceByName: s.noticeActive ? 'Ana Souza' : null,
    rotatedAt: null, previousValidUntil: null, maskedUrl: s.noticeActive ? 'https://app.konebras.com.br/api/v1/webhooks/inter/••••' : null, lastDeliveryAt: null,
    lastReconcileAt: null, lastReconcile: null, reconcileFailures: 0, lastReconcileError: null, pendingReview: 0,
  })
  const detail = () => interDetail({ productionAllowed: s.release === 'Released' })
  const proved = (r: Route) => r.request().headers()['authorization'] === 'Bearer tok-prova'
  const api: Record<string, (r: Route) => Promise<void> | void> = {
    'GET /api/v1/settings/integrations/inter': (r) => json(r, interList(detail())),
    'GET /api/v1/settings/integrations/inter/*': (r) => json(r, detail()),
    'GET /api/v1/settings/integrations/releases/bank': (r) => json(r, view()),
    'POST /api/v1/settings/integrations/releases/bank': (r) => {
      log(r)
      if (!proved(r)) return twoFactor(r)
      s.release = 'Pending'
      return json(r, view())
    },
    'GET /api/v1/settings/integrations/inter/*/payment-notice': (r) => json(r, notice()),
    'POST /api/v1/settings/integrations/inter/*/payment-notice': (r) => {
      log(r)
      if (!proved(r)) return twoFactor(r)
      if (s.release !== 'Released') return json(r, { title: 'Cobrança real não liberada', code: 'bank_production_not_allowed' }, 409)
      s.noticeActive = true
      return json(r, { url: 'https://app.konebras.com.br/api/v1/webhooks/inter/endereco-de-uso-unico', maskedUrl: 'https://app.konebras.com.br/api/v1/webhooks/inter/••••', mode: 'Automatic', registeredAt: '2026-12-18T13:10:00Z', previousValidUntil: null, message: 'Aviso de pagamento ativado' })
    },
    'POST /api/v1/me/2fa/step-up': (r) => { log(r); return json(r, { accessToken: 'tok-prova', expiresAt: '2030-01-01T00:00:00Z' }) },
    'GET /api/v1/platform/me': (r) => json(r, { adminId: 'a1' }),
    'GET /api/v1/platform/releases': (r) => json(r, s.release === 'NotReleased' ? [] : [row()]),
    'POST /api/v1/platform/releases/*/approve': (r) => {
      log(r)
      s.release = 'Released'
      return json(r, row())
    },
  }
  return { api, calls, s }
}

/** Seções de uma ajuda real (`Ajuda/*.md`): o checklist da Central lê os textos dos passos, o Marque e o Não marque de lá (ITG-02 CA 4). */
function helpDoc(key: string, route: string) {
  const text = readFileSync(new URL(`../../../Ajuda/${key}.md`, import.meta.url), 'utf8').replace(/\r\n/g, '\n')
  const sections = text.split(/^## /m).slice(1).map((chunk) => {
    const [title, ...body] = chunk.split('\n')
    return { title: title.trim(), body: body.join('\n').trim() }
  })
  return { key, title: 'Banco Inter', route, tab: null, isDefault: true, module: 'settings', feature: null, sections }
}

type StepState = { code: string; origin: 'Outside' | 'Data'; done: boolean | null; doneOn?: string | null; wait?: unknown }

/** Backend em memória da Central (ITG-02/03/06): o cartão do Inter com uma conta, os passos calculados do estado e o PDF do roteiro. */
function centralApi() {
  const { calls, log } = recorder()
  const s = { configured: false, tested: false, requestOn: null as string | null }
  const steps = (): StepState[] => {
    // A credencial salva prova os três passos de fora (feitos, sem data); antes dela, o pedido anotado traz a espera do banco no passo da aprovação.
    const proved = s.configured
    return [
      { code: 'bank_request', origin: 'Outside', done: proved || !!s.requestOn, doneOn: proved ? null : s.requestOn },
      { code: 'bank_approval', origin: 'Outside', done: proved, wait: !proved && s.requestOn ? { businessDays: 3, limit: 30, chase: false, overdue: false } : null },
      { code: 'bank_files', origin: 'Outside', done: proved },
      { code: 'account', origin: 'Data', done: true },
      { code: 'credentials', origin: 'Data', done: s.configured },
      { code: 'test', origin: 'Data', done: s.tested },
      { code: 'release', origin: 'Data', done: false },
      { code: 'payment_notice', origin: 'Data', done: false },
      { code: 'billing_reviewed', origin: 'Data', done: false },
      { code: 'first_slip', origin: 'Data', done: false },
    ]
  }
  const card = () => ({
    key: 'inter', module: 'finance', name: 'Banco Inter', detailsLink: '/app/configuracoes/integracoes/inter', helpKey: 'configuracoes-integracoes-inter', state: 'Ready',
    tone: s.requestOn && !s.configured ? 'Info' : 'NotStarted', label: s.configured ? 'Em configuração' : s.requestOn ? 'Aguardando o Inter' : 'Não começou',
    nextStep: s.configured ? 'Peça a liberação da cobrança real na conta do Inter.' : 'Peça a integração no Internet Banking do Inter.', summary: null, action: null,
    steps: steps(), items: [{ name: 'Inter PJ', tone: 'NotStarted', label: s.configured ? 'Em configuração' : 'Não ligada', detail: null, link: `/app/configuracoes/integracoes/inter/${ACCOUNT}`, steps: [], subjectId: ACCOUNT, facts: [] }],
    stalls: [],
  })
  const detail = () => (s.configured
    ? interDetail({ lastTest: s.tested ? { at: '2026-12-18T12:01:00Z', outcome: 'Ok', message: 'Conexão com o Inter funcionando' } : null })
    : interDetail({ configured: false, situation: 'NotConnected', clientIdMasked: null, certificate: null, grantedScopes: [], configuredAt: null, configuredByName: null, lastTest: null, integrationId: null, version: null }))
  const api: Record<string, (r: Route) => Promise<void> | void> = {
    'GET /api/v1/ajuda': (r) => json(r, [helpDoc('configuracoes-integracoes-inter', '/app/configuracoes/integracoes/inter')]),
    'GET /api/v1/ajuda/vistas': (r) => json(r, ['configuracoes-integracoes-inter']),
    'GET /api/v1/settings/integrations/overview': (r) => json(r, { simulated: false, canAct: true, cards: [card()] }),
    'PUT /api/v1/settings/integrations/inter/outside-steps/*': (r) => {
      log(r)
      const body = r.request().postDataJSON() as { bankAccountId: string | null; doneOn: string }
      s.requestOn = body.doneOn
      return json(r, { integrationKey: 'inter', stepKey: 'bank_request', bankAccountId: body.bankAccountId, doneOn: body.doneOn })
    },
    'DELETE /api/v1/settings/integrations/inter/outside-steps/*': (r) => {
      log(r)
      s.requestOn = null
      return r.fulfill({ status: 204 })
    },
    'GET /api/v1/settings/integrations/inter': (r) => json(r, interList(detail())),
    'GET /api/v1/settings/integrations/inter/*': (r) => json(r, detail()),
    'PUT /api/v1/settings/integrations/inter/*': (r) => {
      log(r)
      s.configured = true
      return json(r, detail())
    },
    'POST /api/v1/settings/integrations/inter/*/test': (r) => {
      log(r)
      s.tested = true
      return json(r, { ok: true, outcome: 'Ok', message: 'Conexão com o Inter funcionando', action: null, grantedScopes: SCOPES, missingScopes: [], testedAt: '2026-12-18T12:01:00Z' })
    },
    'GET /api/v1/settings/integrations/inter/*/payment-notice': (r) => json(r, { bankAccountId: ACCOUNT, active: false, mode: 'Automatic', since: null, sinceByName: null, rotatedAt: null, previousValidUntil: null, maskedUrl: null, lastDeliveryAt: null, lastReconcileAt: null, lastReconcile: null, reconcileFailures: 0, lastReconcileError: null, pendingReview: 0 }),
    'GET /api/v1/settings/integrations/inter/roadmap-pdf': (r) => {
      log(r)
      return r.fulfill({ status: 200, contentType: 'application/pdf', headers: { 'Content-Disposition': 'attachment; filename="roteiro-inter-inter-pj-2026-12-18.pdf"', 'Cache-Control': 'private, no-store' }, body: Buffer.from('%PDF-1.7\n% roteiro\n%%EOF\n') })
    },
  }
  return { api, calls, s }
}

const interCard = (page: Page) => page.getByRole('article', { name: 'Banco Inter' })

/** Um passo do checklist do cartão do Inter, pelo texto da ajuda. */
const step = (page: Page, text: string) => interCard(page).getByRole('listitem').filter({ hasText: text })

async function openSteps(page: Page) {
  await page.goto('/app/configuracoes/integracoes')
  const card = interCard(page)
  await expect(card).toBeVisible()
  await card.getByText('Passos', { exact: true }).click()
  return card
}

test.describe('Guia de integrações: fechamento (ITG-99)', () => {
  test('(a) pedir a liberação da cobrança real, a plataforma aprova e o Proprietário ativa o aviso de pagamento', async ({ page }) => {
    const { api, calls } = releaseApi()
    await mockApi(page, api)

    // Antes da liberação, o aviso de pagamento mostra a liberação como pré-condição e não confirma (ITG-01 CA 3).
    await page.goto(`/app/configuracoes/integracoes/inter/${ACCOUNT}`)
    const release = page.getByRole('region', { name: 'Cobrança real' })
    await expect(release.getByText('Não liberada')).toBeVisible()
    const checks = release.getByRole('list', { name: 'Pré-condições' })
    await expect(checks.getByText('Credencial salva em Produção')).toBeVisible()
    await expect(checks.getByText('Falta:')).toHaveCount(0)
    const notice = page.getByRole('region', { name: 'Aviso de pagamento' })
    await notice.getByRole('button', { name: 'Ativar aviso de pagamento' }).click()
    const blocked = page.getByRole('dialog', { name: 'Ativar o aviso de pagamento do Inter?' }).or(page.getByRole('alertdialog', { name: 'Ativar o aviso de pagamento do Inter?' }))
    await expect(blocked.getByText('A cobrança real desta empresa ainda não foi liberada pelo BemAqui.', { exact: false })).toBeVisible()
    await expect(blocked.getByRole('button', { name: 'Ativar aviso de pagamento' })).toBeDisabled()
    await page.keyboard.press('Escape')
    await expect(blocked).toHaveCount(0)

    // O Proprietário pede com a ciência marcada; o servidor pede o 2FA de novo e o pedido fica "Aguardando o BemAqui" (LIB-01 CA 1 a 3).
    await release.getByRole('button', { name: 'Pedir liberação da cobrança real' }).click()
    const ask = page.getByRole('dialog', { name: 'Pedir liberação da cobrança real?' }).or(page.getByRole('alertdialog', { name: 'Pedir liberação da cobrança real?' }))
    await expect(ask.getByRole('button', { name: 'Pedir liberação da cobrança real' })).toBeDisabled()
    await ask.getByRole('checkbox', { name: /cobrança de verdade/ }).check()
    await ask.getByRole('button', { name: 'Pedir liberação da cobrança real' }).click()
    await confirmStepUp(page)
    await expect(page.getByRole('status').filter({ hasText: 'Pedido enviado ao BemAqui' }).first()).toBeVisible()
    await expect(release.getByText('Aguardando o BemAqui')).toBeVisible()
    await expect(release.getByText('Pedido nº 7', { exact: false })).toBeVisible()
    const asks = calls.filter((c) => c.path === '/api/v1/settings/integrations/releases/bank')
    expect(asks).toHaveLength(2)
    expect(asks[1]).toMatchObject({ auth: 'Bearer tok-prova', body: { bankAccountId: ACCOUNT, acknowledged: true } })

    // O super admin aprova na fila "Liberações" da plataforma, com o código do autenticador (LIB-01 CA 4 e 5).
    await page.goto('/plataforma/liberacoes')
    await expect(page.getByRole('heading', { level: 1, name: 'Liberações' })).toBeVisible()
    const queued = page.getByRole('listitem').filter({ hasText: 'nº 7' })
    await expect(queued.getByText('Pendente')).toBeVisible()
    await expect(queued.getByRole('list', { name: 'Pré-condições no pedido' })).toContainText('Credencial salva em Produção')
    await queued.getByRole('button', { name: 'Aprovar' }).click()
    const approve = page.getByRole('dialog', { name: 'Aprovar a cobrança real de Konebras?' }).or(page.getByRole('alertdialog', { name: 'Aprovar a cobrança real de Konebras?' }))
    await expect(approve.getByRole('button', { name: 'Aprovar' })).toBeDisabled()
    await approve.getByLabel('Código do autenticador').fill('654321')
    await approve.getByRole('button', { name: 'Aprovar' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Aprovada' }).first()).toBeVisible()
    await expect(page.getByRole('listitem').filter({ hasText: 'nº 7' }).getByText('Aprovado')).toBeVisible()
    expect(calls.find((c) => c.path === `/api/v1/platform/releases/${REQUEST}/approve`)?.body).toEqual({ totpCode: '654321' })

    // Liberada, a pré-condição fica atendida e o Proprietário ativa o aviso (com o 2FA de novo); o endereço completo aparece uma única vez.
    await page.goto(`/app/configuracoes/integracoes/inter/${ACCOUNT}`)
    await expect(release.getByText('Liberada', { exact: true })).toBeVisible()
    await expect(release.getByText('Os boletos desta empresa são cobrança de verdade.', { exact: false })).toBeVisible()
    await notice.getByRole('button', { name: 'Ativar aviso de pagamento' }).click()
    const activate = page.getByRole('dialog', { name: 'Ativar o aviso de pagamento do Inter?' }).or(page.getByRole('alertdialog', { name: 'Ativar o aviso de pagamento do Inter?' }))
    await activate.getByRole('button', { name: 'Ativar aviso de pagamento' }).click()
    await confirmStepUp(page)
    await expect(page.getByRole('status').filter({ hasText: 'Aviso de pagamento ativo' }).first()).toBeVisible()
    await expect(notice.getByText('Aviso de pagamento ativo desde', { exact: false })).toBeVisible()
    await expect(notice.getByText('https://app.konebras.com.br/api/v1/webhooks/inter/endereco-de-uso-unico')).toBeVisible()
    const activations = calls.filter((c) => c.method === 'POST' && c.path.endsWith('/payment-notice'))
    expect(activations.at(-1)?.auth).toBe('Bearer tok-prova')
  })

  test('(b) checklist do Inter na Central: os passos de dentro seguem o dado, o de fora é anotado e desfeito, e "Baixar roteiro" baixa o PDF', async ({ page }) => {
    const { api, calls } = centralApi()
    await mockApi(page, api)
    await openSteps(page)

    // Sem credencial: a conta 077 conta como feita (dado), credencial e teste a fazer; o pedido ao Inter é de fora e ainda não foi anotado.
    await expect(step(page, 'Conta do Banco Inter (banco 077) cadastrada')).toContainText('Feito')
    await expect(step(page, 'Credencial e certificado salvos na conta')).toContainText('A fazer')
    await expect(step(page, 'Conexão testada')).toContainText('A fazer')
    const request = step(page, 'Integração pedida no Internet Banking do Inter')
    await expect(request).toContainText('Fora do sistema')
    await request.getByText('Como pedir no Inter').click()
    await expect(request.getByRole('link', { name: /Internet Banking do Inter/ })).toHaveAttribute('href', /^https:\/\//)
    await expect(request.getByText('Não marque', { exact: true })).toBeVisible()

    // Passo de fora: anotar com a data (hoje, por padrão) e desfazer (ITG-03 CA 2 e 3).
    await request.getByRole('button', { name: 'Marcar como feito' }).click()
    await request.getByRole('button', { name: 'Salvar anotação' }).click()
    await expect(request.getByRole('status')).toHaveText('Anotado')
    const put = calls.find((c) => c.method === 'PUT' && c.path.endsWith('/outside-steps/bank_request'))
    expect(put).toBeDefined()
    const doneOn = (put!.body as { doneOn: string }).doneOn
    expect(put!.body).toEqual({ bankAccountId: ACCOUNT, doneOn })
    await expect(request.getByText(`Pedi ao Inter em ${doneOn.split('-').reverse().join('/')}`)).toBeVisible()
    await expect(request).toContainText('Feito')
    await expect(step(page, 'Aprovação do Inter')).toContainText('Pedido ao Inter há 3 dias úteis; o Inter informa até 30.')
    await request.getByRole('button', { name: 'Desfazer' }).click()
    await expect(request.getByRole('status')).toHaveText('Desfeito')
    await expect(request.getByRole('button', { name: 'Marcar como feito' })).toBeVisible()
    await expect(request).toContainText('Fora do sistema')
    const undo = calls.find((c) => c.method === 'DELETE')
    expect(undo).toMatchObject({ path: '/api/v1/settings/integrations/inter/outside-steps/bank_request', query: `?bankAccountId=${ACCOUNT}` })

    // O dado muda na tela da conta (credencial salva e conexão testada) e o checklist marca sozinho, sem anotação.
    await page.goto(`/app/configuracoes/integracoes/inter/${ACCOUNT}`)
    await page.getByRole('button', { name: 'Configurar integração' }).click()
    await page.getByRole('textbox', { name: /^Client id/ }).fill('cliente-123')
    await page.getByRole('textbox', { name: /^Client secret/ }).fill('segredo-do-inter')
    await page.getByLabel('Certificado (.crt)').setInputFiles({ name: 'Inter_API_Certificado.crt', mimeType: 'application/x-x509-ca-cert', buffer: Buffer.from('-----BEGIN CERTIFICATE-----\nAAAA\n-----END CERTIFICATE-----\n') })
    await page.getByLabel('Chave privada (.key)').setInputFiles({ name: 'Inter_API_Chave.key', mimeType: 'application/octet-stream', buffer: Buffer.from('-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----\n') })
    await page.getByRole('button', { name: 'Salvar integração bancária' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Integração bancária salva' }).first()).toBeVisible()
    await page.getByRole('region', { name: 'Próximos passos' }).getByRole('button', { name: 'Testar conexão' }).click()
    await expect(page.getByText('Conexão com o Inter funcionando').first()).toBeVisible()

    await openSteps(page)
    await expect(step(page, 'Credencial e certificado salvos na conta')).toContainText('Feito')
    await expect(step(page, 'Conexão testada')).toContainText('Feito')
    await expect(step(page, 'Cobrança real liberada pelo BemAqui')).toContainText('A fazer')
    // A credencial salva prova os passos de fora: aparecem feitos, sem data e sem "Marcar como feito".
    await expect(step(page, 'Integração pedida no Internet Banking do Inter')).toContainText('Feito')
    await expect(step(page, 'Integração pedida no Internet Banking do Inter').getByRole('button', { name: 'Marcar como feito' })).toHaveCount(0)
    expect(calls.filter((c) => c.path.includes('/outside-steps/'))).toHaveLength(2)

    // "Baixar roteiro" (ITG-06): o PDF da conta, com o nome do servidor; o segredo digitado nunca vai na URL.
    const download = page.waitForEvent('download')
    await page.getByRole('button', { name: 'Baixar roteiro' }).click()
    const file = await download
    expect(file.suggestedFilename()).toBe('roteiro-inter-inter-pj-2026-12-18.pdf')
    expect(readFileSync((await file.path())!).subarray(0, 5).toString()).toBe('%PDF-')
    const pdf = calls.find((c) => c.path.endsWith('/roadmap-pdf'))
    expect(pdf?.query).toBe(`?subjectId=${ACCOUNT}`)
    expect(pdf?.query).not.toContain('segredo')
    await expect(page.getByRole('button', { name: 'Baixar roteiro' })).toBeEnabled()
  })
})
