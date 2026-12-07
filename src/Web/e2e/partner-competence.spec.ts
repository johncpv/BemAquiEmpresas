import { expect, test } from '@playwright/test'
import { mockApi } from './mock-api'
import { CONTRACT, FakePartnerApp, PartnerSandbox } from './partner-api'

const COMPETENCE = '2026-11'
const LINES = [
  { contractExternalId: 'ctr_cli_000123', type: 'receita', amount: 2400, category: 'marketplace' },
  { contractExternalId: 'ctr_cli_000123', type: 'deducao_imposto', amount: 144 },
  { contractExternalId: 'ctr_cli_000123', type: 'custo_repasse', amount: 1500 },
  { contractExternalId: 'ctr_cli_000123', type: 'taxa', amount: 36 },
]
const TOTALS = { byType: { receita: 2400, deducao_imposto: 144, custo_repasse: 1500, taxa: 36 }, contracts: 1, lines: 4, result: 720 }

/**
 * INT-99 CA 3 — "Competência", no sandbox: o fechamento do mês chega com a soma errada e é recusado na chegada (aparece em "Recusados na chegada" com o
 * motivo); o aplicativo corrige e manda outro, com externalId novo; o Financeiro aceita na tela; o DRE e o resultado do contrato mostram os valores; e
 * qualquer escrita nova na competência travada dá 409 period_closed. A conexão vem pronta. Backend simulado em partner-api.ts.
 */
test.describe('Aplicativo parceiro: competência (INT-99)', () => {
  let sandbox: PartnerSandbox
  let app: FakePartnerApp

  test.beforeEach(async () => {
    sandbox = new PartnerSandbox()
    app = new FakePartnerApp(await sandbox.listen())
    sandbox.webhookTarget = await app.listen()
    app.use(sandbox.seedConnection())
    await app.write('PUT', '/parties/cli_000123', { document: '11.222.333/0001-81', legalName: 'Loja Exemplo Comércio Ltda' })
    await app.write('PUT', '/contracts/ctr_cli_000123', { partyExternalId: 'cli_000123', title: 'Plano marketplace — Loja Exemplo', startsOn: '2026-11-01', status: 'active' })
  })

  test.afterEach(async () => {
    await app.close()
    await sandbox.close()
  })

  test('fechamento recusado, corrigido e aceito; DRE e resultado do contrato com os valores; a competência trava', async ({ page }, info) => {
    test.skip(info.project.name !== 'desktop', 'Fluxo completo só no desktop; as telas a 400 px têm specs próprios.')
    test.setTimeout(120_000)
    await mockApi(page, sandbox.routes())

    await test.step('Aplicativo falso: o fechamento com a soma errada é recusado inteiro', async () => {
      const refused = await app.write('POST', '/period-closings', {
        externalId: `fech_${COMPETENCE}_v1`, competence: COMPETENCE, lines: LINES, totals: { ...TOTALS, byType: { ...TOTALS.byType, receita: 2500 }, result: 820 },
      })
      expect(refused.status).toBe(422)
      expect(refused.body.code).toBe('closing_rejected')
      expect(JSON.stringify(refused.body.reasons)).toContain('totals_mismatch')

      await page.goto('/app/financeiro/fechamentos')
      const refusals = page.getByRole('region', { name: 'Recusados na chegada' })
      await expect(refusals).toContainText(`fech_${COMPETENCE}_v1`)
      await expect(refusals).toContainText('Soma diferente dos totais')
    })

    await test.step('Aplicativo falso: o fechamento corrigido, com externalId novo, fica aguardando aceite', async () => {
      const sent = await app.write('POST', '/period-closings', { externalId: `fech_${COMPETENCE}_v2`, competence: COMPETENCE, lines: LINES, totals: TOTALS })
      expect(sent.status).toBe(201)
      expect(sent.body).toMatchObject({ status: 'awaiting_acceptance', outcome: 'created' })

      await page.reload()
      const table = page.getByRole('table', { name: 'Fechamentos do aplicativo' })
      await expect(table.getByText('Aguardando aceite')).toBeVisible()
      await table.getByRole('link', { name: '11/2026' }).click()
    })

    await test.step('Financeiro: aceita o fechamento na tela', async () => {
      await expect(page.getByRole('heading', { level: 1, name: 'Fechamento 11/2026' })).toBeVisible()
      const summary = page.getByRole('region', { name: 'Resumo' })
      await expect(summary).toContainText('Aguardando aceite')
      await expect(summary).toContainText('720,00')
      await page.getByRole('button', { name: 'Aceitar fechamento', exact: true }).click()
      const dialog = page.getByRole('alertdialog')
      await expect(dialog).toContainText('Aceitar o fechamento 11/2026 de Aplicativo Exemplo?')
      await dialog.getByRole('button', { name: 'Aceitar', exact: true }).click()
      const decision = page.getByRole('region', { name: 'Decisão' })
      await expect(decision).toContainText('Aceito por Ana Souza')
      await expect(decision).toContainText('O mês está travado para o aplicativo.')
      await expect(summary).toContainText('Aceito')

      // O aplicativo recebe o aceite assinado.
      await expect.poll(() => app.received.map((n) => n.type)).toContain('period_closing.accepted')
      expect(app.received.find((n) => n.type === 'period_closing.accepted')?.signatureValid).toBe(true)
    })

    await test.step('DRE: a competência mostra receita, deduções, custos, taxas e o resultado', async () => {
      await page.getByRole('region', { name: 'Próximos passos' }).getByRole('button', { name: 'Ver no DRE' }).click()
      await expect(page).toHaveURL(/\/app\/financeiro\/dre/)
      const grid = page.getByRole('treegrid', { name: 'Demonstração de resultado' })
      // Âncora no início: o nome da linha "= Receita líquida" também cita "Receita bruta" (texto da dica).
      await expect(grid.getByRole('row', { name: /^Receita bruta/ })).toContainText('2.400,00')
      await expect(grid.getByRole('row', { name: /^\(−\) Deduções/ })).toContainText('144,00')
      await expect(grid.getByRole('row', { name: /^\(−\) Custos/ })).toContainText('1.500,00')
      await expect(grid.getByRole('row', { name: /^= Resultado do período/ })).toContainText('720,00')
    })

    await test.step('Resultado do contrato: o fechamento aceito por competência', async () => {
      await page.goto(`/app/contratos/${CONTRACT.id}`)
      await page.getByRole('tab', { name: 'Resultado' }).click()
      const closings = page.getByRole('table', { name: 'Resultado do contrato por fechamento do aplicativo' })
      const row = closings.getByRole('row', { name: /Fechamento 11\/2026/ })
      await expect(row).toContainText('2.400,00')
      await expect(row).toContainText('1.500,00')
      await expect(row).toContainText('720,00')
    })

    await test.step('Competência travada: nova escrita do aplicativo dá 409', async () => {
      const receivable = await app.write('PUT', '/receivables/fat_2026_11_000999', {
        partyExternalId: 'cli_000123', contractExternalId: 'ctr_cli_000123', description: 'Cobrança atrasada de novembro', competence: COMPETENCE, issueDate: '2026-12-02',
        dueDate: '2026-12-12', amount: 100, collection: 'erp',
      })
      expect(receivable.status).toBe(409)
      expect(receivable.body.code).toBe('period_closed')
      const closing = await app.write('POST', '/period-closings', { externalId: `fech_${COMPETENCE}_v3`, competence: COMPETENCE, lines: LINES, totals: TOTALS })
      expect(closing.status).toBe(409)
      expect(closing.body.code).toBe('period_closed')
    })
  })
})
