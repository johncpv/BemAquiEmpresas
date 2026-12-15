import { expect, test } from '@playwright/test'
import { mockApi } from './mock-api'
import { FakePartnerApp, PARTNER, PartnerSandbox, routePartnerSite, SANDBOX_TENANT, TOTP, validSignature } from './partner-api'

/**
 * INT-99 CA 1 — "Conectar e cobrar", no sandbox: a plataforma cadastra e libera o aplicativo parceiro para a empresa de teste; o Proprietário conecta com 2FA;
 * o aplicativo falso manda cliente, contrato e título (Idempotency-Key em toda escrita); o título é pago pela rota de simulação (INT-12b) e o aviso chega
 * assinado ao receptor do aplicativo e aparece em "Eventos enviados". Backend simulado em partner-api.ts (as regras reais estão nos testes .NET).
 */
test.describe('Aplicativo parceiro: conectar e cobrar (INT-99)', () => {
  let sandbox: PartnerSandbox
  let app: FakePartnerApp

  test.beforeEach(async () => {
    sandbox = new PartnerSandbox()
    app = new FakePartnerApp(await sandbox.listen())
    sandbox.webhookTarget = await app.listen()
  })

  test.afterEach(async () => {
    await app.close()
    await sandbox.close()
  })

  test('cadastra, libera, conecta com 2FA, envia cliente, contrato e título, paga no sandbox e recebe o aviso assinado', async ({ page }, info) => {
    test.skip(info.project.name !== 'desktop', 'Fluxo completo só no desktop; as telas a 400 px têm specs próprios.')
    test.setTimeout(120_000)
    await mockApi(page, sandbox.routes())
    await routePartnerSite(page, app)

    await test.step('Plataforma: cadastra o aplicativo, libera para teste e gera a credencial de teste', async () => {
      await page.goto('/plataforma/aplicativos-parceiros')
      await expect(page.getByText('Nenhum aplicativo parceiro cadastrado.')).toBeVisible()
      await page.getByRole('link', { name: 'Novo aplicativo' }).first().click()

      const id = page.getByRole('group', { name: 'Identificação' })
      await id.getByLabel(/^Nome/).fill(PARTNER.name)
      await id.getByLabel(/^Identificador/).fill(PARTNER.clientId)
      await id.getByLabel(/^Descrição/).fill('Aplicativo fictício do teste de ponta a ponta.')
      const contact = page.getByRole('group', { name: 'Contato técnico' })
      await contact.getByLabel(/^Nome/).fill(PARTNER.contactName)
      await contact.getByLabel(/^E-mail/).fill(PARTNER.contactEmail)
      await page.getByLabel(/^Início da conexão/).fill(`${PARTNER.origin}/conectar`)
      await page.getByLabel(/^Endereços de retorno/).fill(`${PARTNER.origin}/retorno`)
      await page.getByLabel(/^Endereço de avisos/).fill(`${PARTNER.origin}/avisos`)
      const scopes = page.getByRole('group', { name: 'Escopos' })
      for (const name of ['Ver clientes', 'Cadastrar clientes', 'Ver contratos do aplicativo', 'Registrar contratos do aplicativo', 'Ver títulos, lotes e fechamentos',
        'Lançar títulos, lotes e fechamentos', 'Alterar e cancelar títulos do aplicativo']) {
        await scopes.getByRole('checkbox', { name, exact: true }).check()
      }
      const events = page.getByRole('group', { name: 'Tipos de aviso' })
      await events.getByRole('checkbox', { name: 'Título emitido' }).check()
      await events.getByRole('checkbox', { name: 'Título pago' }).check()
      await page.getByRole('button', { name: 'Criar aplicativo' }).click()

      await expect(page).toHaveURL(new RegExp(`/plataforma/aplicativos-parceiros/${PARTNER.clientId}`))
      await expect(page.getByRole('heading', { level: 1, name: PARTNER.name })).toBeVisible()
      await page.getByRole('button', { name: 'Liberar para teste' }).click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Liberar para teste' }).click()
      await expect(page.getByRole('region', { name: 'Situação' }).getByText('Em teste')).toBeVisible()

      await page.getByRole('navigation', { name: 'Seções do aplicativo' }).getByRole('button', { name: 'Credenciais' }).click()
      await page.getByRole('button', { name: 'Gerar credencial de teste' }).click()
      const generate = page.getByRole('alertdialog')
      await generate.getByLabel('Código do autenticador').fill(TOTP)
      await generate.getByRole('button', { name: 'Gerar credencial de teste' }).click()
      const once = page.getByRole('alertdialog', { name: 'Guarde o segredo agora' })
      // O segredo aparece uma vez: o parceiro o recebe por fora do sistema; aqui, o aplicativo falso o guarda para o client_secret_basic.
      app.clientSecret = (await once.getByTestId('partner-secret').textContent())?.trim() ?? null
      expect(app.clientSecret).toMatch(/^bqa_test_/)
      await once.getByRole('checkbox', { name: 'Guardei o segredo' }).check()
      await once.getByRole('button', { name: 'Fechar' }).click()
    })

    await test.step('Plataforma: libera o aplicativo (ainda em teste) para a empresa de teste, com 2FA', async () => {
      await page.getByRole('navigation', { name: 'Seções do aplicativo' }).getByRole('button', { name: 'Empresas' }).click()
      await expect(page.getByText('Nenhuma empresa liberada.')).toBeVisible()
      await page.getByRole('button', { name: 'Liberar para empresa' }).first().click()
      const release = page.getByRole('alertdialog')
      await release.getByPlaceholder('Nome, CNPJ ou chave (2 letras ou mais)').fill('sbx')
      await release.getByRole('button', { name: new RegExp(SANDBOX_TENANT.name) }).click()
      await release.getByLabel('Código do autenticador').fill(TOTP)
      await release.getByRole('button', { name: 'Liberar para empresa' }).click()
      await expect(page.getByRole('cell', { name: SANDBOX_TENANT.name })).toBeVisible()
    })

    await test.step('Empresa de teste: o Proprietário conecta e confirma com o código do autenticador', async () => {
      await page.goto(`/app/configuracoes/integracoes/aplicativos/${PARTNER.clientId}`)
      await expect(page.getByRole('heading', { level: 1, name: PARTNER.name })).toBeVisible()
      await expect(page.getByText('Conexão de teste: este aplicativo ainda não foi homologado.').first()).toBeVisible()
      await page.getByRole('button', { name: 'Conectar', exact: true }).first().click()
      await page.getByRole('alertdialog').getByRole('button', { name: 'Conectar' }).click()

      // O ERP levou ao início da conexão do aplicativo, que voltou ao /oauth/authorize com PKCE: a tela de consentimento.
      await expect(page).toHaveURL(/\/oauth\/authorize\?/)
      await expect(page.getByRole('heading', { name: `Autorizar o ${PARTNER.name}` })).toBeVisible({ timeout: 20_000 })
      await expect(page.getByRole('region', { name: `O que o ${PARTNER.name} poderá fazer` })).toContainText('Lançar títulos, lotes e fechamentos')
      const code = page.getByLabel('Código do aplicativo autenticador')
      await code.fill('000000')
      await page.getByRole('button', { name: 'Autorizar', exact: true }).click()
      await expect(page.getByText('Código incorreto. Confira no aplicativo autenticador e tente de novo.')).toBeVisible()
      await code.fill(TOTP)
      await page.getByRole('button', { name: 'Autorizar', exact: true }).click()

      // O aplicativo trocou o código (PKCE + client_secret_basic) e devolveu a pessoa ao ERP.
      await expect(page).toHaveURL(new RegExp(`/app/configuracoes/integracoes/aplicativos/${PARTNER.clientId}\\?conectado=1`))
      // A tela consulta a cada 2 s, por até 10 s, até a conexão ficar ativa; registra a faixa que apareceu para o diagnóstico.
      const banner = page.locator('section').filter({ hasText: /Conectado ao|Finalizando a conexão|não foi concluída/ }).first()
      await expect(banner).toBeVisible({ timeout: 15_000 })
      console.log(`INT-99 faixa da volta: ${await banner.innerText()}`)
      await expect(page.getByText(`Conectado ao ${PARTNER.name}. Ele já pode enviar e ler o que você autorizou.`)).toBeVisible({ timeout: 15_000 })
      expect(app.accessToken).toMatch(/^bqa_/)
      expect(app.webhookSecret).toBeTruthy()
    })

    await test.step('Aplicativo falso: cliente, contrato e título, com Idempotency-Key', async () => {
      const party = { document: '11.222.333/0001-81', legalName: 'Loja Exemplo Comércio Ltda', tradeName: 'Loja Exemplo', email: 'financeiro@loja.exemplo.com.br' }
      const first = await app.write('PUT', '/parties/cli_000123', party, 'idem-cli-1')
      expect(first.status).toBe(201)
      expect(first.body).toMatchObject({ externalId: 'cli_000123', status: 'created' })
      // Reenvio da mesma operação com a mesma chave: a mesma resposta, sem duplicar.
      const again = await app.write('PUT', '/parties/cli_000123', party, 'idem-cli-1')
      expect(again).toEqual(first)
      expect(sandbox.parties.size).toBe(1)
      // A mesma chave com outro corpo é recusada; sem a chave, também.
      expect((await app.write('PUT', '/parties/cli_000123', { ...party, tradeName: 'Outro nome' }, 'idem-cli-1')).body.code).toBe('idempotency_key_reused')
      expect((await app.write('PUT', '/parties/cli_000123', party, null)).body.code).toBe('idempotency_key_required')

      const contract = await app.write('PUT', '/contracts/ctr_cli_000123', {
        partyExternalId: 'cli_000123', title: 'Plano marketplace — Loja Exemplo', startsOn: '2026-11-01', endsOn: null, category: 'marketplace', status: 'active',
      })
      expect(contract.status).toBe(201)
      expect(contract.body).toMatchObject({ number: 'CTR-2026-0007', outcome: 'created' })

      const receivable = await app.write('PUT', '/receivables/fat_2026_12_000123', {
        partyExternalId: 'cli_000123', contractExternalId: 'ctr_cli_000123', category: 'marketplace', description: 'Mensalidade de dezembro', competence: '2026-12',
        issueDate: '2026-12-01', dueDate: '2026-12-10', amount: 1250, composition: [{ nature: 'receita_propria', amount: 250 }, { nature: 'repasse_terceiros', amount: 1000 }], collection: 'erp',
      })
      expect(receivable.status).toBe(201)
      expect(receivable.body).toMatchObject({ status: 'open', result: 'created' })
    })

    await test.step('Sandbox: paga o título e o aviso chega assinado', async () => {
      const paid = await app.write('POST', '/sandbox/receivables/fat_2026_12_000123/pay', {})
      expect(paid.status).toBe(200)
      expect(paid.body).toMatchObject({ status: 'paid', paidAmount: 1250 })
      expect((await app.read('/receivables/fat_2026_12_000123')).body).toMatchObject({ status: 'paid' })

      await expect.poll(() => app.received.map((n) => n.type)).toEqual(['receivable.issued', 'receivable.settled'])
      for (const notice of app.received) {
        expect(notice.signatureValid).toBe(true)
        expect(notice.headers['bemaqui-signature']).toMatch(/^v1=[0-9a-f]{64}$/)
        expect(notice.headers['bemaqui-connection']).toBe(notice.body.connection_id)
        expect(notice.body).toMatchObject({ environment: 'test', resource: '/api/v1/integration/receivables/fat_2026_12_000123' })
      }
      expect(app.received[1].body.data).toMatchObject({ external_id: 'fat_2026_12_000123', status: 'paid' })
      // Um corpo adulterado não passa na conferência do receptor.
      const settled = app.received[1]
      expect(validSignature(app.webhookSecret!, settled.headers['bemaqui-timestamp'], JSON.stringify({ ...settled.body, data: { status: 'open' } }), settled.headers['bemaqui-signature'])).toBe(false)
    })

    await test.step('Eventos enviados: o aviso de título pago aparece entregue, com o conteúdo', async () => {
      await page.goto(`/app/configuracoes/integracoes/aplicativos/${PARTNER.clientId}?aba=eventos-enviados`)
      const table = page.getByRole('table', { name: 'Avisos enviados' })
      await expect(table.getByRole('button', { name: 'Título pago', exact: true })).toBeVisible()
      await expect(table.getByText('Entregue')).toHaveCount(2)
      await table.getByRole('button', { name: 'Título pago', exact: true }).click()
      const panel = page.getByRole('dialog', { name: 'Aviso enviado' })
      await expect(panel.getByLabel('Conteúdo do aviso')).toContainText('"external_id":"fat_2026_12_000123"')
      await expect(panel.getByText(/HTTP 200/)).toBeVisible()
    })
  })
})
