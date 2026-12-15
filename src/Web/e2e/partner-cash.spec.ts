import { expect, test } from '@playwright/test'
import { mockApi } from './mock-api'
import { BANK, FakePartnerApp, PartnerSandbox } from './partner-api'

const DAY = '2026-12-05'

/**
 * INT-99 CA 2 — "Caixa", no sandbox: o aplicativo falso manda o lote de liquidação do dia (INT-14a); o extrato simulado entra pela rota de simulação (INT-12b);
 * na Conciliação, as três linhas do extrato fecham com o lançamento resumido dos repasses (N ↔ 1, INT-14b) e a taxa casa 1 ↔ 1; o lote fica Conciliado.
 * A conexão vem pronta (o fluxo "Conectar e cobrar" cobre o consentimento). Backend simulado em partner-api.ts.
 */
test.describe('Aplicativo parceiro: caixa (INT-99)', () => {
  let sandbox: PartnerSandbox
  let app: FakePartnerApp

  test.beforeEach(async () => {
    sandbox = new PartnerSandbox()
    app = new FakePartnerApp(await sandbox.listen())
    sandbox.webhookTarget = await app.listen()
    app.use(sandbox.seedConnection())
  })

  test.afterEach(async () => {
    await app.close()
    await sandbox.close()
  })

  test('lote do dia, extrato simulado e a conciliação N ↔ 1 confirmada na tela', async ({ page }, info) => {
    test.skip(info.project.name !== 'desktop', 'Fluxo completo só no desktop; a conciliação a 400 px tem spec próprio.')
    test.setTimeout(120_000)
    await mockApi(page, sandbox.routes())

    await test.step('Aplicativo falso: envia o lote do dia (repasses resumidos e a taxa)', async () => {
      const batch = {
        externalId: `lote_${BANK.key}_${DAY}`, accountKey: BANK.key, date: DAY,
        lines: [
          { type: 'repasse_terceiros', amount: 980, count: 3, contractExternalId: 'ctr_cli_000123', memo: 'Repasses do dia' },
          { type: 'taxa_gateway', amount: 12.5, count: 1 },
        ],
        totals: { in: 0, out: 992.5, net: -992.5, lines: 2 },
      }
      // Soma errada é recusada inteira; corrigida, o lote entra.
      const wrong = await app.write('POST', '/settlement-batches', { ...batch, totals: { ...batch.totals, out: 990 } })
      expect(wrong.status).toBe(422)
      expect(wrong.body.code).toBe('totals_mismatch')
      const sent = await app.write('POST', '/settlement-batches', batch)
      expect(sent.status).toBe(201)
      expect(sent.body).toMatchObject({ status: 'received', result: 'created' })
    })

    await test.step('Liquidações do aplicativo: o lote aparece Recebido, com as linhas', async () => {
      await page.goto('/app/financeiro/liquidacoes')
      const batches = page.getByRole('list', { name: 'Lotes de liquidação' })
      await expect(batches.getByText(`lote_${BANK.key}_${DAY}`, { exact: false })).toBeVisible()
      await expect(batches.getByText('Recebido', { exact: true })).toBeVisible()
      await batches.getByRole('button', { name: 'Ver linhas' }).click()
      await expect(page.getByRole('table', { name: 'Linhas do lote' })).toContainText('Repasse a terceiros')
    })

    await test.step('Conciliação antes do extrato: pede o extrato', async () => {
      await page.goto(`/app/financeiro/conciliacao?conta=${BANK.id}&de=2026-12-01&ate=2026-12-31`)
      await expect(page.getByText('Importe o extrato para conciliar.')).toBeVisible()
    })

    await test.step('Sandbox: o extrato simulado entra com as três saídas dos repasses e a da taxa', async () => {
      const lines = await app.write('POST', '/sandbox/statement-lines', {
        accountKey: BANK.key,
        lines: [
          { date: DAY, amount: -300, description: 'PIX ENVIADO REPASSE 1' },
          { date: DAY, amount: -280, description: 'PIX ENVIADO REPASSE 2' },
          { date: DAY, amount: -400, description: 'PIX ENVIADO REPASSE 3' },
          { date: DAY, amount: -12.5, description: 'TARIFA GATEWAY' },
        ],
      })
      expect(lines.body).toMatchObject({ added: 4, newCount: 4, rejectedCount: 0 })
    })

    await test.step('Conciliação: o grupo do lote fecha com diferença zero e é confirmado', async () => {
      await page.reload()
      const groups = page.getByRole('region', { name: 'Grupos do lote do aplicativo' })
      await expect(groups.getByText(/Repasse a terceiros · 3 movimentos/)).toBeVisible()
      const statementLines = groups.getByRole('list', { name: 'Linhas do extrato do grupo' })
      await expect(statementLines.getByRole('checkbox')).toHaveCount(3)
      for (const box of await statementLines.getByRole('checkbox').all()) await expect(box).toBeChecked()
      await expect(groups.getByText('Diferença R$ 0,00')).toBeVisible()

      await groups.getByRole('button', { name: 'Conciliar o grupo' }).click()
      const dialog = page.getByRole('alertdialog')
      await expect(dialog).toContainText('Conciliar 3 linhas com o lançamento resumido?')
      await dialog.getByRole('button', { name: 'Conciliar o grupo' }).click()
      await expect(page.getByRole('status').filter({ hasText: '3 linhas conciliadas com o lançamento resumido' }).first()).toBeVisible()
      await expect(groups).toHaveCount(0)

      // A taxa (um movimento) casa 1 ↔ 1 com a linha do extrato.
      const pairs = page.getByRole('region', { name: 'Pares sugeridos' })
      await expect(pairs.getByText('Confiança Alta')).toBeVisible()
      await pairs.getByRole('button', { name: 'Conciliar', exact: true }).click()
      await expect(page.getByRole('region', { name: 'Conciliadas' }).getByRole('listitem')).toHaveCount(2)
    })

    await test.step('Liquidações do aplicativo: o lote fica Conciliado', async () => {
      await page.goto('/app/financeiro/liquidacoes')
      await expect(page.getByRole('list', { name: 'Lotes de liquidação' }).getByText('Conciliado', { exact: true })).toBeVisible()
      expect(sandbox.batches[0].lines.every((l) => l.reconciled)).toBe(true)
    })
  })
})
