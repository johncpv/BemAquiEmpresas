import { expect, test } from '@playwright/test'
import { contractOrderApi, revisionApi, supplyApi } from './configurator-e2-fabrica-api'
import { mockApi } from './mock-api'

/**
 * Fechamento da Entrega 2 do configurador (CFG-E2 CA 2), fluxos da Fábrica: um cenário por fluxo principal, com o exemplo fictício "Portão sob medida". O
 * backend é simulado (e2e/configurator-e2-fabrica-api.ts); as regras reais (contrato intocado, 2FA, recomposição das solicitações, custo da OS do conjunto)
 * estão nos testes de integração .NET.
 */
test.describe('Configurador de produto: Entrega 2 na Fábrica (CFG-E2)', () => {
  test('1. Revisão depois da visita técnica: aviso de aditivo e rascunho da BOM atualizado (CFG-04b)', async ({ page }) => {
    test.setTimeout(90_000)
    const { api, calls, state } = revisionApi()
    await mockApi(page, api)

    // Projeto 360, bloco "Especificação": o memorial validado do item e "Revisar depois da visita técnica".
    await page.goto('/app/projetos/p1')
    const specification = page.getByRole('region', { name: 'Especificação' })
    await expect(specification.getByRole('link', { name: 'CFG-2026-0001 rev. 0' })).toBeVisible()
    await specification.getByRole('button', { name: 'Revisar depois da visita técnica', exact: true }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revisar depois da visita técnica', exact: true }).click()

    // A revisão 1 abre em sugestão, com a medida da Engenharia ainda estimada.
    await expect(page).toHaveURL(/\/app\/configurador\/memoriais\/m2/)
    await expect(page.getByRole('heading', { level: 1, name: 'CFG-2026-0001 rev. 1' })).toBeVisible()
    await expect(page.getByText('Informe as medidas da visita técnica: Tipo de fixação ainda está como estimado.', { exact: false })).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/m1/revise'))).toHaveLength(1)

    // Recalcular com as medidas da visita: a largura medida (2700 mm) é diferente da vendida (2500 mm).
    await page.getByRole('button', { name: 'Recalcular', exact: true }).click()
    const recalc = page.getByRole('alertdialog')
    await recalc.getByLabel('Largura do vão (mm)').fill('2700')
    await recalc.getByLabel(/Tipo de fixação/).selectOption('coluna')
    await recalc.getByRole('button', { name: 'Recalcular', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Recalculado' }).first()).toBeVisible()

    // "O que mudou" e o aviso de aditivo, com o valor vendido, o novo e "Criar aditivo" (o sistema só abre o rascunho).
    const changed = page.getByRole('region', { name: /O que mudou/ })
    await expect(changed.getByText('Largura do vão: 2500 mm → 2700 mm').first()).toBeVisible()
    const amendment = changed.getByRole('note').filter({ hasText: 'Esta mudança altera o que foi vendido' })
    await expect(amendment.getByRole('row', { name: /Largura do vão/ })).toContainText('2700 mm')
    await expect(amendment.getByRole('link', { name: 'Criar aditivo' })).toHaveAttribute('href', /\/app\/contratos\/k1\/aditivos\/novo/)

    // Validar pede a confirmação "Sei que esta mudança pede aditivo".
    await page.getByRole('button', { name: 'Validar memorial', exact: true }).click()
    const validate = page.getByRole('dialog', { name: /Validar CFG-2026-0001 rev\. 1/ })
    await validate.getByRole('checkbox', { name: 'Conferi a lista de materiais e respondo por ela.' }).check()
    await expect(validate.getByRole('button', { name: 'Validar memorial', exact: true })).toBeDisabled()
    await validate.getByRole('checkbox', { name: /Sei que esta mudança pede aditivo/ }).check()
    await validate.getByRole('button', { name: 'Validar memorial', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Validado' }).first()).toBeVisible()
    expect(state.validated).toBe(true)

    // Próximo passo: a BOM da OS do item, em rascunho da rev. 0, avisa da revisão mais nova e é atualizada depois da confirmação.
    await page.getByRole('link', { name: 'BOM da OS OS-2026-00041 (rev. 0, em rascunho)' }).click()
    await expect(page).toHaveURL(/\/app\/producao\/os\/of1\?aba=bom/)
    const newer = page.getByRole('note').filter({ hasText: 'Há uma revisão mais nova do memorial.' })
    await expect(newer).toContainText('Este rascunho veio da rev. 0; o memorial vigente é a rev. 1.')
    await newer.getByRole('button', { name: 'Atualizar o rascunho', exact: true }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Atualizar o rascunho', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Rascunho atualizado' }).first()).toBeVisible()
    await expect(page.getByText('Criada do memorial CFG-2026-0001, rev. 1.')).toBeVisible()
    await expect(page.getByText('Há uma revisão mais nova do memorial.')).toHaveCount(0)
    expect(calls.filter((c) => c.path.endsWith('/b1/copy-configuration'))).toHaveLength(1)

    // O Projeto 360 mostra o aditivo pendente; o contrato não foi tocado (o sistema nunca cria nem aprova aditivo sozinho).
    await page.goto('/app/projetos/p1')
    await expect(page.getByRole('note').filter({ hasText: 'O memorial mudou o que foi vendido. Aditivo pendente.' })).toBeVisible()
    await expect(page.getByRole('region', { name: 'Especificação' }).getByRole('link', { name: 'CFG-2026-0001 rev. 1' })).toBeVisible()
    expect(state.contractTouched).toBe(false)
    expect(calls.filter((c) => c.path.includes('/contracts/'))).toHaveLength(0)
  })

  test('2. OS de item com memorial validado: "Conforme contrato" na qualidade e roteiro ajustado pelo memorial (CFG-04c, CFG-06)', async ({ page }) => {
    test.setTimeout(90_000)
    const { api, calls } = contractOrderApi()
    await mockApi(page, api)

    // "Gerar OS de fabricação" no item do projeto.
    await page.goto('/app/projetos/p1?aba=itens')
    await page.getByRole('button', { name: 'Gerar OS de fabricação', exact: true }).click()
    await expect(page).toHaveURL(/\/app\/producao\/os\/of1/)
    expect(calls.find((c) => c.method === 'POST' && c.path === '/api/v1/production/production-orders')?.body).toEqual({ projectItemId: 'pi1' })
    await expect(page.getByRole('button', { name: 'Ajustar as etapas' })).toBeVisible()

    // A faixa do roteiro: a etapa que saiu e as horas que mudaram pelo memorial.
    const routing = page.getByRole('note').filter({ hasText: 'Etapas ajustadas pelo memorial' })
    await expect(routing).toContainText('Etapas ajustadas pelo memorial CFG-2026-0001, rev. 1')
    await expect(routing.getByText('Saíram: P · Pintura.')).toBeVisible()
    await expect(routing.getByText('C · Corte: 2 h para 3,5 h.')).toBeVisible()
    await expect(page.getByLabel('Nome da etapa 1')).toHaveValue('Corte')
    await expect(page.getByLabel('Nome da etapa 3')).toHaveValue('Qualidade')

    // A etapa de qualidade traz, depois dos itens do roteiro, a conferência do contrato com o número do memorial e a marca do que difere do vendido.
    await expect(page.getByRole('heading', { name: /Conforme contrato.*Memorial CFG-2026-0001, rev\. 1/ })).toBeVisible()
    const contract = page.getByRole('list', { name: 'Conforme contrato da etapa Qualidade' })
    await expect(contract.getByRole('listitem')).toHaveCount(2)
    await expect(contract.getByRole('listitem').filter({ hasText: 'Largura do vão: 2700 mm' })).toContainText('difere do contrato: aditivo pendente')
    await expect(contract.getByRole('listitem').filter({ hasText: 'Acabamento: Galvanizado' })).not.toContainText('difere do contrato')
  })

  test('3. Item Fabricado: aviso ao comprador, BOM liberada em dois grupos, solicitação sem ele e OS do conjunto (CFG-05a, CFG-05b)', async ({ page }) => {
    test.setTimeout(120_000)
    const { api, calls, state } = supplyApi()
    await mockApi(page, api)

    // Estoque → Itens: marcar a folha do portão como Fabricado em lote; a prévia diz que a linha da SC-2026-0007 sai.
    await page.goto('/app/estoque/itens')
    await page.getByRole('checkbox', { name: 'Selecionar Folha do portão' }).check()
    await page.getByRole('button', { name: 'Marcar como fabricado (1)' }).click()
    const batch = page.getByRole('alertdialog')
    await expect(batch.getByText('Marcar 1 item como fabricado?')).toBeVisible()
    await expect(batch.getByText('Saem das solicitações: SC-2026-0007.')).toBeVisible()
    await batch.getByRole('button', { name: 'Marcar como fabricado', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Marcados como fabricado' }).first()).toBeVisible()
    expect(calls.find((c) => c.path === '/api/v1/inventory/items/supply-mode')?.body).toEqual({ itemIds: ['it-folha'], supplyMode: 'Make' })

    // Filtro "Como é suprido": Fabricado.
    await page.goto('/app/estoque/itens?suprimento=Make')
    const itemsTable = page.getByRole('table', { name: 'Itens', exact: true })
    await expect(itemsTable.getByText('Folha do portão')).toBeVisible()
    await expect(itemsTable.getByText('Chapa de aço')).toHaveCount(0)

    // O comprador é avisado da linha que saiu, com quem mudou.
    await page.getByRole('button', { name: /notificações/i }).click()
    await expect(page.getByText('O item Folha do portão passou a Fabricado e saiu da solicitação SC-2026-0007. (alterado por Ana Souza)')).toBeVisible()
    await page.keyboard.press('Escape')

    // Liberar a BOM: a prévia separa o que se compra do que se fabrica.
    await page.goto('/app/producao/os/of1?aba=bom')
    await page.getByRole('button', { name: 'Liberar BOM', exact: true }).click()
    const release = page.getByRole('alertdialog')
    await expect(release.getByText(/Para comprar: 1 · Para fabricar: 1\./)).toBeVisible()
    await expect(release.getByText('Fabricar', { exact: true })).toBeVisible()
    await release.getByRole('button', { name: 'Liberar BOM', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'BOM liberada' }).first()).toBeVisible()
    expect(state.released).toBe(true)

    // A solicitação de compra gerada pela falta só tem a chapa.
    await page.getByRole('button', { name: 'Ver solicitações de compra geradas' }).click()
    await expect(page).toHaveURL(/\/app\/compras\/solicitacoes\?.*os=of1/)
    const requests = page.getByRole('table', { name: 'Solicitações de compra' })
    await expect(requests.getByText('SC-2026-0008')).toBeVisible()
    await expect(requests.getByText('CHP-001 Chapa de aço')).toBeVisible()
    await expect(requests.getByText(/Folha do portão|FOL-001/)).toHaveCount(0)

    // Parte B: a OS de origem oferece "Gerar OS dos conjuntos", com a quantidade sugerida (o que falta).
    await page.goto('/app/producao/os/of1')
    const components = page.getByRole('region', { name: /OS dos conjuntos/ })
    await expect(components.getByText('Nenhuma OS de conjunto ainda. A BOM liberada tem 1 item fabricado.')).toBeVisible()
    await components.getByRole('button', { name: 'Gerar OS dos conjuntos', exact: true }).click()
    const generate = page.getByRole('alertdialog')
    const candidate = generate.getByRole('list', { name: 'Conjuntos da BOM' }).getByRole('listitem').filter({ hasText: 'Folha do portão' })
    await expect(candidate).toContainText('Necessidade 2 UN · disponível 0 · falta 2')
    await expect(candidate.getByRole('textbox', { name: /Quantidade/ })).toHaveValue('2')
    await generate.getByRole('button', { name: 'Gerar 1 OS', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'OS geradas' }).first()).toBeVisible()
    expect(calls.find((c) => c.method === 'POST' && c.path.endsWith('/of1/component-orders'))?.body).toEqual({ lines: [{ bomLineId: 'bl1', quantity: 2 }], complement: false })
    await expect(components.getByRole('link', { name: 'OS-2026-00042' })).toBeVisible()

    // Próximo passo: a BOM da OS do conjunto, ligada à de origem, com a estrutura padrão como ponto de partida (nada liberado sozinho).
    await page.getByRole('button', { name: 'Abrir a BOM da OS-2026-00042' }).click()
    await expect(page).toHaveURL(/\/app\/producao\/os\/of2\?aba=bom/)
    await expect(page.getByRole('link', { name: 'Conjunto da OS-2026-00041' })).toBeVisible()
    await expect(page.getByText('Esta OS ainda não tem BOM.')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Criar pela estrutura padrão (rev. 0)' })).toBeVisible()
  })
})
