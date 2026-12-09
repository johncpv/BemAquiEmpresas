import { readFileSync } from 'node:fs'
import { randomUUID } from 'node:crypto'
import { expect, type Page, test } from '@playwright/test'
import type { IntegrationCharge, IntegrationChargeSummary, IntegrationCustomer, IntegrationOrder, IntegrationWhatsAppMessage, IntegrationWhatsAppOptOutPage } from '../src/api/generated/model'
import { mockApi } from './mock-api'
import { COMPANY, CONECTA, ConectaErp, CUSTOMERS, FakeConecta, PRODUCT, routeConectaSite, signature, TEST_PHONE, TOTP, verifyNotice } from './conecta-api'

/**
 * ATD-99 CA 1 — Fechamento da F2 (Conecta ↔ BemAqui Empresas), do lado do ERP: um teste por fluxo, com o ERP simulado em conecta-api.ts (telas pelo mockApi e a
 * API `integration-v1` por HTTP de verdade), o Conecta falso (pareamento, OAuth com PKCE, `ping`, chamadas da API e o recebedor que confere a assinatura dos
 * avisos) e o Inter falso (boleto com Pix e pagamento). As regras reais estão nos testes .NET; as telas e os fluxos do Conecta (Vue, IA, "Sim, confirmo",
 * telas de opt-out) são do repositório do Conecta e não entram aqui.
 */
test.describe('Conecta ↔ ERP: fechamento da F2 (ATD-99)', () => {
  let erp: ConectaErp
  let conecta: FakeConecta

  test.beforeEach(async ({ page }, info) => {
    test.skip(info.project.name !== 'desktop', 'Fluxos completos só no desktop; as telas a 400 px têm specs próprios.')
    test.setTimeout(120_000)
    erp = new ConectaErp()
    conecta = new FakeConecta(await erp.listen(), erp.clientSecret)
    erp.webhookTarget = await conecta.listen()
    await mockApi(page, erp.routes())
    await routeConectaSite(page, conecta)
  })

  test.afterEach(async () => {
    await conecta?.close()
    await erp?.close()
  })

  /** Conexão já aberta (fluxos que não testam o pareamento): o Conecta falso fica com o token e o segredo dos avisos. */
  const seedConnection = () => conecta.use(erp.seedConnection())

  /** Pareamento pelas telas: o Proprietário cola o código gerado no Conecta, confirma com 2FA e volta conectado. */
  async function connectByScreens(page: Page) {
    const code = conecta.newPairingCode()
    await page.goto('/app/configuracoes/integracoes/conecta')
    await expect(page.getByRole('heading', { level: 1, name: 'Conecta' })).toBeVisible()
    await page.getByRole('button', { name: 'Conectar', exact: true }).first().click()
    const dialog = page.getByRole('alertdialog')
    // O código aceita minúsculas e sem o hífen; fora do formato, o "Conectar" fica bloqueado com o motivo.
    await dialog.getByRole('textbox', { name: 'Código de pareamento' }).fill('abc')
    await expect(dialog.getByText('Informe o código de pareamento: 8 letras e números, como ABCD-2345.')).toBeVisible()
    await dialog.getByRole('textbox', { name: 'Código de pareamento' }).fill(code.replace('-', '').toLowerCase())
    await dialog.getByRole('button', { name: 'Conectar', exact: true }).click()

    // O ERP levou ao Conecta, que conferiu o pareamento e voltou ao /oauth/authorize com PKCE e o nome da conta.
    await expect(page).toHaveURL(/\/oauth\/authorize\?/)
    await expect(page.getByRole('heading', { name: 'Autorizar o Conecta' })).toBeVisible({ timeout: 20_000 })
    expect(erp.lastPairing).toBe(code)
    await expect(page.getByText(`A conta ${CONECTA.accountLabel} do Conecta`)).toBeVisible()
    await expect(page.getByRole('region', { name: 'O que o Conecta poderá fazer' })).toContainText('Mandar WhatsApp em nome do ERP')
    const totp = page.getByLabel('Código do aplicativo autenticador')
    await totp.fill('000000')
    await page.getByRole('button', { name: 'Autorizar', exact: true }).click()
    await expect(page.getByText('Código incorreto. Confira no aplicativo autenticador e tente de novo.')).toBeVisible()
    await totp.fill(TOTP)
    await page.getByRole('button', { name: 'Autorizar', exact: true }).click()

    // O Conecta trocou o código (PKCE + client_secret_basic), fez o primeiro ping e devolveu a pessoa ao ERP.
    await expect(page).toHaveURL(/\/app\/configuracoes\/integracoes\/conecta\?conectado=1/)
    await expect(page.getByRole('heading', { name: `Conectado à conta ${CONECTA.accountLabel} do Conecta` })).toBeVisible({ timeout: 15_000 })
    await expect(page.getByRole('region', { name: 'Situação' }).getByText('Conectado', { exact: true })).toBeVisible()
  }

  test('(a) pareamento, conexão com 2FA, ping, "Enviar teste" assinado e "Trocar segredo" sem perder aviso', async ({ page }) => {
    await test.step('Conectar com o código de pareamento e o consentimento com 2FA', async () => {
      await connectByScreens(page)
      expect(conecta.accessToken).toMatch(/^bqa_/)
      expect(conecta.webhookSecret).toBeTruthy()
      await expect(page.getByRole('heading', { name: 'Avisos ao Conecta' })).toBeVisible()
      await expect(page.getByText('Os avisos estão chegando ao Conecta')).toBeVisible()
    })

    await test.step('Ping: o Conecta lê a conexão e a tela mostra o último uso', async () => {
      expect(conecta.pings).toHaveLength(1)
      expect(conecta.pings[0]).toMatchObject({ connection_id: conecta.connectionId, app: 'conecta', status: 'active', account_label: CONECTA.accountLabel })
      expect(conecta.pings[0].scopes).toContain('conecta.send_whatsapp')
      await page.reload()
      await expect(page.getByText(/^Último uso em /)).toBeVisible()
    })

    const sent = page.getByRole('table', { name: 'Avisos enviados' })
    const sendTest = async () => {
      const before = conecta.received.length
      await page.getByRole('button', { name: 'Enviar teste', exact: true }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Enviar teste', exact: true }).click()
      await expect.poll(() => conecta.received.length).toBe(before + 1)
      return conecta.received.at(-1)!
    }

    await test.step('"Enviar teste": o ping chega assinado com o segredo da conexão e aparece entregue', async () => {
      await page.goto('/app/configuracoes/integracoes/eventos?aba=enviados')
      await expect(page.getByText('Nenhum aviso enviado ainda.')).toBeVisible()
      const ping = await sendTest()
      expect(ping.type).toBe('ping')
      expect(ping.signatureValid).toBe(true)
      expect(ping.headers['bemaqui-signature']).toMatch(/^v1=[0-9a-f]{64}$/)
      expect(ping.headers['bemaqui-connection']).toBe(conecta.connectionId)
      expect(ping.headers['user-agent']).toBe('BemAqui-Webhooks/1')
      expect(ping.body).toMatchObject({ type: 'ping', contract: 1, tenant: COMPANY.key, resource: '/api/v1/integration/connection' })
      await expect(sent.getByRole('button', { name: 'Teste', exact: true })).toBeVisible()
      await expect(sent.getByText('Entregue')).toHaveCount(1)
    })

    await test.step('"Trocar segredo": na sobreposição saem dois v1, e o Conecta recebe o segredo novo na renovação sem perder aviso', async () => {
      const old = conecta.webhookSecret!
      await page.getByRole('button', { name: 'Trocar segredo', exact: true }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Trocar segredo', exact: true }).click()
      await expect(page.getByRole('alertdialog')).toHaveCount(0)

      // Antes da renovação, o Conecta só conhece o segredo anterior: o aviso passa pelo segundo v1.
      const overlap = await sendTest()
      expect(overlap.signatureValid).toBe(true)
      const v1 = overlap.headers['bemaqui-signature'].split(',')
      expect(v1).toHaveLength(2)
      expect(v1[1]).toBe(signature(old, overlap.headers['bemaqui-timestamp'], overlap.raw))

      // Renovou o acesso: chega o segredo novo (que ninguém viu na tela), e o anterior fica aceito na sobreposição.
      await conecta.refresh()
      expect(conecta.webhookSecret).not.toBe(old)
      const after = await sendTest()
      expect(after.signatureValid).toBe(true)
      expect(verifyNotice([conecta.webhookSecret!], after.headers['bemaqui-timestamp'], after.raw, after.headers['bemaqui-signature'])).toBe(true)
      // Corpo adulterado não passa.
      expect(verifyNotice([conecta.webhookSecret!, old], after.headers['bemaqui-timestamp'], after.raw.replace('"ping"', '"pong"'), after.headers['bemaqui-signature'])).toBe(false)
      await page.reload()
      await expect(sent.getByText('Entregue')).toHaveCount(3)
    })

    await test.step('O recebedor do Conecta falso aceita os vetores compartilhados (ATD-99 CA 2) e recusa o alterado', async () => {
      const file = JSON.parse(readFileSync(new URL('../../../docs/integracoes/vetores-assinatura-avisos-v1.json', import.meta.url), 'utf8')) as {
        vectors: { name: string; secret: string; previous_secret: string | null; timestamp: number; body: string; expected_headers: Record<string, string> }[]
      }
      expect(file.vectors.length).toBeGreaterThanOrEqual(4)
      for (const v of file.vectors) {
        const header = v.expected_headers['BemAqui-Signature']
        const ts = String(v.timestamp)
        expect(header, v.name).toBe([v.secret, ...(v.previous_secret ? [v.previous_secret] : [])].map((s) => signature(s, ts, v.body)).join(','))
        expect(verifyNotice([v.secret], ts, v.body, header, v.timestamp), v.name).toBe(true)
        if (v.previous_secret) expect(verifyNotice([v.previous_secret], ts, v.body, header, v.timestamp), v.name).toBe(true)
        expect(verifyNotice([v.secret], ts, v.body + ' ', header, v.timestamp), v.name).toBe(false)
        expect(verifyNotice([v.secret], ts, v.body, header, v.timestamp + 301), v.name).toBe(false)
        expect(verifyNotice(['segredo-errado'], ts, v.body, header, v.timestamp), v.name).toBe(false)
      }
    })
  })

  test('(b) cliente identificado pelo telefone e pelo código, painel e 2ª via', async () => {
    seedConnection()
    erp.whatsappEnabled = true
    const customer = CUSTOMERS.byPhone
    // Histórico do cliente: um pedido cobrado (boleto do Inter falso) para o painel e a 2ª via.
    const created = await conecta.send('POST', '/orders', { customerId: customer.id, lines: [{ productId: PRODUCT.id, quantity: 1 }], externalId: 'atd-hist-1' })
    const orderId = String(created.body.id)
    await conecta.send('POST', `/orders/${orderId}/confirm`, { version: 1 })
    await conecta.send('POST', `/orders/${orderId}/charge`, { dueDate: '2026-12-20' })

    await test.step('Pelo telefone da conversa: um resultado com telefone conferido identifica sozinho', async () => {
      const found = await conecta.get(`/customers?phone=${encodeURIComponent(customer.phone)}`)
      expect(found.status).toBe(200)
      const list = found.body as unknown as IntegrationCustomer[]
      expect(list).toHaveLength(1)
      expect(list[0]).toMatchObject({ id: customer.id, name: customer.name, document: '**.222.333/0001-**', city: 'São Paulo', state: 'SP', phoneSetByApp: false })
    })

    await test.step('Sem achar pelo telefone: pelo documento (só o primeiro nome) e confirmação pelo código', async () => {
      const other = CUSTOMERS.byCode
      expect((await conecta.get(`/customers?phone=${encodeURIComponent('+5511900000999')}`)).body).toEqual([])
      const byDocument = (await conecta.get(`/customers?document=${other.document}`)).body as unknown as IntegrationCustomer[]
      expect(byDocument).toHaveLength(1)
      expect(byDocument[0].name).toBe('Maria E. d. S.')

      const started = await conecta.send('POST', `/customers/${other.id}/identity-challenges`, { channel: 'phone' })
      expect(started.status).toBe(201)
      expect(started.body).toMatchObject({ channel: 'phone', maskedDestination: '(**) *****-0202' })
      // O código vai ao telefone conferido do cadastro pelo WhatsApp do ERP (pelo próprio Conecta); o cliente repete na conversa.
      const pending = (await conecta.get('/whatsapp-messages?status=pending')).body as { items: { id: string }[] }
      const message = (await conecta.get(`/whatsapp-messages/${pending.items[0].id}`)).body as unknown as IntegrationWhatsAppMessage
      expect(message).toMatchObject({ to: other.phone, template: 'identity_code' })
      const challengeId = String(started.body.challengeId)
      expect((await conecta.send('POST', `/customers/${other.id}/identity-challenges/${challengeId}/verify`, { code: '000000' })).body).toEqual({ verified: false, attemptsLeft: 4 })
      expect((await conecta.send('POST', `/customers/${other.id}/identity-challenges/${challengeId}/verify`, { code: message.variables.code })).body).toMatchObject({ verified: true })
    })

    await test.step('Painel do cliente: cadastro, pedidos e cobranças', async () => {
      expect((await conecta.get(`/customers/${customer.id}`)).body).toMatchObject({ id: customer.id, canBill: true })
      const orders = (await conecta.get(`/customers/${customer.id}/orders`)).body as unknown as IntegrationOrder[]
      expect(orders).toHaveLength(1)
      expect(orders[0]).toMatchObject({ id: orderId, origin: 'Conecta', status: 'AwaitingPayment' })
      const charges = (await conecta.get(`/customers/${customer.id}/charges`)).body as unknown as IntegrationChargeSummary[]
      expect(charges).toHaveLength(1)
      expect(charges[0]).toMatchObject({ amount: PRODUCT.price, balance: PRODUCT.price, overdue: false })
      expect(charges[0].slip).not.toBeNull()
    })

    await test.step('2ª via: linha digitável, Pix e o PDF só para o cliente da cobrança', async () => {
      const chargeId = erp.orders.get(orderId)!.charge!.id
      const charge = (await conecta.get(`/charges/${chargeId}?customerId=${customer.id}`)).body as unknown as IntegrationCharge
      expect(charge.digitableLine).toMatch(/^07790/)
      expect(charge.pixCopyPaste).toContain('br.gov.bcb.pix')
      const pdf = await conecta.get(`/charges/${chargeId}/pdf?customerId=${customer.id}`)
      expect(pdf.status).toBe(200)
      expect(pdf.type).toContain('application/pdf')
      expect(pdf.raw.subarray(0, 5).toString()).toBe('%PDF-')
      // De outro cliente, 404 igual ao inexistente.
      expect((await conecta.get(`/charges/${chargeId}?customerId=${CUSTOMERS.byCode.id}`)).status).toBe(404)
      expect((await conecta.get(`/charges/${chargeId}/pdf?customerId=${CUSTOMERS.byCode.id}`)).status).toBe(404)
    })
  })

  test('(c) pedido pelo atendente: rascunho, confirmado, cobrado no Inter falso, pago e o aviso assinado ao Conecta', async ({ page }) => {
    seedConnection()
    const customer = CUSTOMERS.byPhone
    let order: IntegrationOrder

    await test.step('Produto com preço e disponível; pedido nasce rascunho, com a mesma chave sem duplicar', async () => {
      const products = (await conecta.get('/products?q=polia')).body as { items: { id: string; price: number; available: number }[] }
      expect(products.items[0]).toMatchObject({ id: PRODUCT.id, price: PRODUCT.price, available: PRODUCT.available })
      const key = randomUUID()
      const input = { customerId: customer.id, lines: [{ productId: PRODUCT.id, quantity: 2 }], externalId: 'atd-0001', note: 'Atendente: Bruno' }
      const created = await conecta.send('POST', '/orders', input, key)
      expect(created.status).toBe(201)
      order = created.body as unknown as IntegrationOrder
      expect(order).toMatchObject({ status: 'Draft', origin: 'Conecta', externalId: 'atd-0001', total: 251, message: 'Pedido do Conecta: confirme com o cliente', charge: null })
      expect(await conecta.send('POST', '/orders', input, key)).toEqual(created)
      expect((await conecta.send('POST', '/orders', input, null)).body.code).toBe('idempotency_key_required')
      expect(erp.orders.size).toBe(1)
    })

    await test.step('ERP → Loja → Pedidos: o pedido aparece em rascunho, com a origem Conecta', async () => {
      await page.goto('/app/loja/pedidos')
      const card = page.getByRole('list', { name: 'Pedidos' }).getByRole('listitem').filter({ hasText: order.number })
      await expect(card).toBeVisible()
      await expect(card.getByText('Rascunho', { exact: true })).toBeVisible()
      await expect(card.getByText('Conecta', { exact: true })).toBeVisible()
      await expect(card.getByText(customer.name)).toBeVisible()
    })

    await test.step('Confirmar (reserva) e cobrar: boleto com Pix emitido pelo Inter falso', async () => {
      const confirmed = await conecta.send('POST', `/orders/${order.id}/confirm`, { version: order.version })
      expect(confirmed.body).toMatchObject({ status: 'Open', message: 'Estoque reservado por 2 h: gere a cobrança' })
      const charged = await conecta.send('POST', `/orders/${order.id}/charge`, { dueDate: '2026-12-12', sendEmail: false, version: confirmed.body.version })
      expect(charged.status).toBe(202)
      expect(charged.body).toMatchObject({ status: 'AwaitingPayment', charge: { status: 'Open', slipStatus: 'Registered' } })
      order = charged.body as unknown as IntegrationOrder
      const charge = (await conecta.get(`/charges/${order.charge!.id}?customerId=${customer.id}`)).body as unknown as IntegrationCharge
      expect(erp.inter.slips.get(charge.slipId!)).toMatchObject({ amount: 251, paid: false })
      await expect.poll(() => conecta.received.map((n) => n.type)).toEqual(['billing_slip.issued'])
    })

    await test.step('Inter falso: o cliente paga; o Conecta recebe "pedido pago" assinado e relê o pedido', async () => {
      await erp.inter.pay(erp.charges.get(order.charge!.id)!.slipId!)
      await expect.poll(() => conecta.received.map((n) => n.type)).toEqual(['billing_slip.issued', 'billing_slip.paid', 'sales_order.paid'])
      for (const notice of conecta.received) expect(notice.signatureValid, notice.type).toBe(true)
      const paid = conecta.received.at(-1)!
      expect(paid.body).toMatchObject({ resource: `/api/v1/integration/orders/${order.id}`, data: { id: order.id, number: order.number, status: 'paid', total: 251, party_id: customer.id } })
      const reread = (await conecta.get(`/orders/${order.id}`)).body as unknown as IntegrationOrder
      expect(reread.status).toBe('Paid')
      expect(reread.dates.paidAt).toBeTruthy()
    })

    await test.step('ERP: o pedido do Conecta fica pago e o aviso aparece entregue', async () => {
      await page.goto('/app/loja/pedidos')
      const card = page.getByRole('list', { name: 'Pedidos' }).getByRole('listitem').filter({ hasText: order.number })
      await expect(card.getByText('Pago', { exact: true })).toBeVisible()
      await page.goto('/app/configuracoes/integracoes/eventos?aba=enviados')
      const sent = page.getByRole('table', { name: 'Avisos enviados' })
      await sent.getByRole('button', { name: 'Pedido pago', exact: true }).click()
      const panel = page.getByRole('dialog', { name: 'Aviso enviado' })
      await expect(panel.getByLabel('Conteúdo do aviso')).toContainText(`"number":"${order.number}"`)
      await expect(panel.getByText(/HTTP 200/)).toBeVisible()
    })
  })

  test('(d) opt-out: o SAIR do Conecta por categoria, o do ERP chegando ao Conecta e nada sem conexão ativa', async ({ page }) => {
    seedConnection()
    erp.whatsappEnabled = true
    const phone = CUSTOMERS.byPhone.phone
    // Um código de verificação ainda não enviado ao telefone que vai pedir para sair.
    await conecta.send('POST', `/customers/${CUSTOMERS.byPhone.id}/identity-challenges`, { channel: 'phone' })
    const optOut = (category: string, action: string, keyword: string, key: string | null = randomUUID(), token?: string | null) =>
      conecta.send('POST', '/whatsapp-opt-outs', { to: phone, keyword, category, action, occurred_at: new Date().toISOString() }, key, token ?? conecta.accessToken)

    await test.step('Conecta → ERP: SAIR de marketing só registra; de avisos derruba o envio e cancela o que não saiu; VOLTAR limpa a marca', async () => {
      expect((await optOut('marketing', 'stop', 'SAIR')).body).toEqual({ applied: false })
      expect(erp.messages[0].status).toBe('Pending')
      expect((await optOut('transactional', 'stop', 'SAIR', null)).body.code).toBe('idempotency_key_required')
      expect((await optOut('transactional', 'stop', 'SAIR')).body).toEqual({ applied: true })
      expect(erp.messages[0].status).toBe('Cancelled')
      // Com o telefone fora, o ERP não manda mais nada para ele.
      expect((await conecta.send('POST', `/customers/${CUSTOMERS.byPhone.id}/identity-challenges`, { channel: 'phone' })).body.code).toBe('channel_unavailable')

      await page.goto('/app/configuracoes/integracoes/whatsapp')
      const recent = page.getByRole('region', { name: 'Mensagens recentes' })
      await expect(recent.getByText('Cancelada')).toBeVisible()
      await expect(recent.getByText('O telefone pediu para sair pelo WhatsApp.')).toBeVisible()

      expect((await optOut('all', 'resume', 'VOLTAR')).body).toEqual({ applied: true })
      expect(erp.optedOut.has(phone)).toBe(false)
    })

    await test.step('ERP → Conecta: "Marcar que pediu para sair" avisa o Conecta, que lê a marca e a reconciliação (ATD-07 CA 17)', async () => {
      const other = CUSTOMERS.byCode.phone
      await page.getByRole('textbox', { name: 'Telefone com DDI e DDD' }).fill(other)
      await page.getByRole('button', { name: 'Marcar que pediu para sair' }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Marcar', exact: true }).click()
      await expect(page.getByRole('status').filter({ hasText: 'Marcado: esse telefone não recebe avisos pelo WhatsApp.' })).toContainText('O Conecta fica sabendo.')

      await expect.poll(() => conecta.received.map((n) => n.type)).toEqual(['whatsapp_opt_out.changed'])
      const notice = conecta.received[0]
      expect(notice.signatureValid).toBe(true)
      const changeId = String((notice.body.data as { id: string }).id)
      expect(notice.body).toMatchObject({ data: { action: 'stop' }, resource: `/api/v1/integration/whatsapp-opt-outs/${changeId}` })
      expect((await conecta.get(`/whatsapp-opt-outs/${changeId}`)).body).toMatchObject({ id: changeId, to: other, action: 'stop' })
      const reconciliation = (await conecta.get('/whatsapp-opt-outs')).body as unknown as IntegrationWhatsAppOptOutPage
      // Só o que nasceu no ERP: o SAIR que veio do Conecta não volta para ele.
      expect(reconciliation.items.map((i) => i.to)).toEqual([other])
      expect(reconciliation.hasMore).toBe(false)
    })

    await test.step('Sem conexão ativa: o ERP recusa o opt-out do Conecta e a marca do ERP vale só nele, sem nada pendente', async () => {
      const oldToken = conecta.accessToken
      expect(await conecta.revoke()).toBe(200)
      expect((await optOut('transactional', 'stop', 'SAIR', randomUUID(), oldToken)).status).toBe(401)
      expect((await conecta.get('/whatsapp-opt-outs', oldToken)).status).toBe(401)

      const before = { received: conecta.received.length, deliveries: erp.deliveries.length }
      await page.reload()
      await page.getByRole('textbox', { name: 'Telefone com DDI e DDD' }).fill('+5511900000303')
      await page.getByRole('button', { name: 'Marcar que pediu para sair' }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Marcar', exact: true }).click()
      await expect(page.getByRole('status').filter({ hasText: 'Marcado:' })).toContainText('O Conecta não está conectado: a marca vale só no ERP.')
      expect(conecta.received.length).toBe(before.received)
      expect(erp.deliveries.length).toBe(before.deliveries)
    })
  })

  test('(f) WhatsApp do ERP pelo Conecta: ligar, mandar a um número de teste e ver "Entregue"', async ({ page }) => {
    seedConnection()

    await test.step('Configurações → WhatsApp: pronto e desligado; liga o envio pelo Conecta', async () => {
      await page.goto('/app/configuracoes/integracoes/whatsapp')
      await expect(page.getByText('Pronto, envio desligado')).toBeVisible()
      await expect(page.getByText(`As mensagens são cobradas pela Meta na conta do WhatsApp que a ${COMPANY.name} usa no Conecta.`).first()).toBeVisible()
      await page.getByRole('button', { name: 'Enviar avisos pelo WhatsApp do Conecta' }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Ligar', exact: true }).click()
      await expect(page.getByText('Enviando pelo Conecta')).toBeVisible()
      expect(erp.whatsappEnabled).toBe(true)
    })

    await test.step('O ERP pede o envio (código de verificação ao número de teste); o Conecta varre, lê e devolve a situação', async () => {
      await conecta.send('POST', `/customers/${CUSTOMERS.byPhone.id}/identity-challenges`, { channel: 'phone' })
      const pending = (await conecta.get('/whatsapp-messages?status=pending')).body as { items: { id: string; not_after: string }[]; total: number }
      expect(pending.total).toBe(1)
      const id = pending.items[0].id
      const message = (await conecta.get(`/whatsapp-messages/${id}`)).body as unknown as IntegrationWhatsAppMessage
      expect(message).toMatchObject({ to: TEST_PHONE, template: 'identity_code', language: 'pt_BR', variables: { company_name: COMPANY.name, link: null } })
      expect(message.variables.code).toMatch(/^\d{6}$/)
      expect((await conecta.send('POST', `/whatsapp-messages/${id}/status`, { status: 'sent', provider_message_id: 'wamid.TESTE-0001', reason: null })).body).toEqual({ id, status: 'sent' })
      expect((await conecta.send('POST', `/whatsapp-messages/${id}/status`, { status: 'delivered', provider_message_id: null, reason: null })).body).toEqual({ id, status: 'delivered' })
      // A situação só anda para a frente; e a mensagem que já saiu não é lida de novo.
      expect((await conecta.send('POST', `/whatsapp-messages/${id}/status`, { status: 'sent', provider_message_id: null, reason: null })).body).toEqual({ id, status: 'delivered' })
      expect((await conecta.get(`/whatsapp-messages/${id}`)).status).toBe(410)
    })

    await test.step('A tela mostra a mensagem entregue, com o telefone mascarado, e a contagem do dia', async () => {
      await page.reload()
      const recent = page.getByRole('region', { name: 'Mensagens recentes' })
      await expect(recent.getByText('(**) *****-0101')).toBeVisible()
      await expect(recent.getByText('Código de verificação')).toBeVisible()
      await expect(recent.getByText('Entregue', { exact: true })).toBeVisible()
      await expect(recent).not.toContainText(TEST_PHONE)
      await expect(page.getByText('1 de 200 mensagens hoje · até 5 por telefone por dia')).toBeVisible()
    })
  })

  test('(g) desconectar dos dois lados e reconectar sem pedido órfão nem perder a idempotência', async ({ page }) => {
    await connectByScreens(page)
    const firstConnection = conecta.connectionId
    const key = randomUUID()
    const input = { customerId: CUSTOMERS.byPhone.id, lines: [{ productId: PRODUCT.id, quantity: 1 }], externalId: 'atd-0042' }
    const created = await conecta.send('POST', '/orders', input, key)
    expect(created.status).toBe(201)
    const orderId = String(created.body.id)

    await test.step('ERP "Desconectar": o Conecta recebe o aviso assinado e o token antigo para de valer', async () => {
      const oldToken = conecta.accessToken
      await page.getByRole('button', { name: 'Desconectar', exact: true }).click()
      const dialog = page.getByRole('alertdialog')
      await expect(dialog).toContainText('Pedidos já criados continuam no ERP.')
      await dialog.getByRole('button', { name: 'Desconectar', exact: true }).click()
      await expect(page.getByRole('region', { name: 'Situação' }).getByText('Desconectado', { exact: true })).toBeVisible()
      await expect(page.getByText('Desconectado por Ana Souza')).toBeVisible()
      await expect(page.getByRole('button', { name: 'Conectar', exact: true })).toBeVisible()
      await expect.poll(() => conecta.received.map((n) => n.type)).toEqual(['app.disconnected'])
      expect(conecta.received[0].signatureValid).toBe(true)
      expect((await conecta.get(`/orders/${orderId}`, oldToken)).status).toBe(401)
    })

    await test.step('Reconectar: a conexão é nova, o pedido criado antes continua ligado e confirmável, e a mesma chave não duplica', async () => {
      await connectByScreens(page)
      expect(conecta.connectionId).not.toBe(firstConnection)
      const reread = await conecta.get(`/orders/${orderId}`)
      expect(reread.status).toBe(200)
      expect(reread.body).toMatchObject({ id: orderId, status: 'Draft', origin: 'Conecta', externalId: 'atd-0042' })
      expect((await conecta.send('POST', '/orders', input, key)).body).toEqual(created.body)
      expect(erp.orders.size).toBe(1)
      expect((await conecta.send('POST', `/orders/${orderId}/confirm`, { version: 1 })).body).toMatchObject({ status: 'Open' })
    })

    await test.step('Conecta "Desconectar" (POST /oauth/revoke): o ERP mostra "Desconectado pelo Conecta"', async () => {
      const oldToken = conecta.accessToken
      expect(await conecta.revoke()).toBe(200)
      expect((await conecta.get('/connection', oldToken)).status).toBe(401)
      await page.goto('/app/configuracoes/integracoes/conecta')
      await expect(page.getByText('Desconectado pelo Conecta')).toBeVisible()
      await expect(page.getByRole('button', { name: 'Conectar', exact: true })).toBeVisible()
      // O pedido segue no ERP, com a origem Conecta.
      await page.goto('/app/loja/pedidos')
      await expect(page.getByRole('list', { name: 'Pedidos' }).getByRole('listitem').filter({ hasText: String(created.body.number) }).getByText('Conecta', { exact: true })).toBeVisible()
    })
  })

  test('(h) pedido de orçamento da fábrica: orçamento em rascunho com a origem Conecta', async ({ page }) => {
    seedConnection()
    const key = randomUUID()
    const input = { customerId: CUSTOMERS.byCode.id, externalId: 'atd-orc-0001', request: 'Cliente pediu orçamento de 20 polias de 100 mm com entrega em Campinas.' }

    await test.step('POST /quote-requests: orçamento Draft com número; repetir a chave devolve o mesmo', async () => {
      const created = await conecta.send('POST', '/quote-requests', input, key)
      expect(created.status).toBe(201)
      expect(created.body).toMatchObject({ status: 'Draft', number: expect.stringMatching(/^ORC-2026-\d{4}$/) })
      expect(await conecta.send('POST', '/quote-requests', input, key)).toEqual(created)
      expect((await conecta.send('POST', '/quote-requests', { ...input, customerId: randomUUID() })).status).toBe(404)
      expect(erp.quotes).toHaveLength(1)
    })

    await test.step('Comercial → Orçamentos: o orçamento aparece com o chip "Pelo Conecta"', async () => {
      await page.goto('/app/orcamentos')
      const number = erp.quotes[0].number
      await expect(page.getByText(number)).toBeVisible()
      await expect(page.getByText('Pelo Conecta')).toBeVisible()
      await expect(page.getByText(CUSTOMERS.byCode.name)).toBeVisible()
    })
  })

  test('(e) do lado do ERP: o pedido criado pelo Conecta (IA ou atendente) fica em rascunho até a confirmação por chamada', async () => {
    // A IA, o resumo e o "Sim, confirmo" por botão são do Conecta (ATD-04). O ERP só garante que o pedido do aplicativo nasce rascunho,
    // sem reserva nem cobrança, e só anda com a chamada de confirmação.
    seedConnection()
    const created = await conecta.send('POST', '/orders', { customerId: CUSTOMERS.byPhone.id, lines: [{ productId: PRODUCT.id, quantity: 3 }], externalId: 'atd-ia-0001' })
    const id = String(created.body.id)
    expect(created.body).toMatchObject({ status: 'Draft', charge: null })
    expect((await conecta.send('POST', `/orders/${id}/charge`, {})).status).toBe(409)
    expect((await conecta.get(`/orders/${id}`)).body).toMatchObject({ status: 'Draft', dates: { confirmedAt: null } })
    expect((await conecta.send('POST', `/orders/${id}/confirm`, { version: 1 })).body).toMatchObject({ status: 'Open' })
  })
})
