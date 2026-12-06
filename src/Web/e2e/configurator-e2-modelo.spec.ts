import { expect, type Page, test } from '@playwright/test'
import { TEST_CODE } from './configurator-api'
import { ORIGINAL_FORMULA, modelApi, validationQueueApi } from './configurator-e2-modelo-api'
import { mockApi } from './mock-api'

/**
 * Fechamento da Entrega 2 do configurador (CFG-E2 CA 2), parte do modelo: um cenário por fluxo principal, com o exemplo fictício "Portão sob medida".
 * O backend é simulado (e2e/configurator-e2-modelo-api.ts); o 2FA, a trava dos casos de teste, a análise da fórmula, o comparador e os avisos reais estão
 * nos testes de integração .NET (ConfiguratorTestCaseTests e afins).
 */

/** O passo "Confirme o código" que a recusa de 2FA recente abre: confirma o código de teste e a ação é repetida. */
async function confirmCode(page: Page) {
  const stepUp = page.getByRole('dialog', { name: 'Confirme o código' })
  await expect(stepUp.getByText('Para continuar, confirme o código da verificação em duas etapas.')).toBeVisible()
  await stepUp.getByLabel('Código do aplicativo').fill(TEST_CODE)
  await stepUp.getByRole('button', { name: 'Confirmar' }).click()
}

/** Abre a regra de material das dobradiças e troca a fórmula livre da quantidade ("Quanto"). */
async function editQuantityFormula(page: Page, formula: string) {
  await page.getByRole('tab', { name: 'Regras de material' }).click()
  await page.getByRole('button', { name: 'Editar regra 1' }).click()
  const rule = page.getByRole('dialog', { name: 'Regra de material' })
  await rule.getByRole('combobox', { name: 'Fórmula', exact: true }).fill(formula)
  await expect(rule.getByText('Resulta em número')).toBeVisible()
  await rule.getByRole('button', { name: 'Salvar', exact: true }).click()
  await expect(rule).toHaveCount(0)
}

test.describe('Configurador de produto: Entrega 2, modelo (CFG-E2)', () => {
  test('1. Casos de teste (CFG-02c): promover o cenário, quebrar a regra, liberação travada, corrigir e liberar com 2FA', async ({ page }, info) => {
    test.skip(info.project.name === 'celular', 'O editor é só leitura abaixo de tablet (CFG-01b CA 41)')
    test.setTimeout(120_000)
    const { api, calls, state, twoFactor } = modelApi()
    await mockApi(page, api)
    const puts = () => calls.filter((c) => c.method === 'PUT').length
    const releases = () => calls.filter((c) => c.path.endsWith('/release')).length

    await page.goto('/app/configurador/modelos/c1')
    await expect(page.getByRole('heading', { level: 1, name: 'PORTAO · Portão sob medida' })).toBeVisible()

    // Simular: o cenário da obra de referência (com a lista colada) é promovido a caso de teste depois de conferido.
    await page.getByRole('button', { name: 'Simular', exact: true }).first().click()
    const simulate = page.getByRole('dialog', { name: /Simular · PORTAO/ })
    await simulate.getByRole('button', { name: 'Obra de 2,5 m' }).click()
    await simulate.getByRole('button', { name: 'Promover a caso de teste' }).click()
    const promote = page.getByRole('alertdialog')
    await expect(promote.getByRole('heading', { name: 'Promover "Obra de 2,5 m" a caso de teste' })).toBeVisible()
    const preview = promote.getByRole('table', { name: 'Resultado calculado do cenário Obra de 2,5 m' })
    await expect(preview.getByRole('row', { name: /DOB-001 · Dobradiça reforçada/ })).toContainText('Igual')
    // Sem "Conferi esta lista" o botão não promove.
    await expect(promote.getByRole('button', { name: 'Promover', exact: true })).toBeDisabled()
    await promote.getByRole('checkbox', { name: 'Conferi esta lista' }).check()
    await promote.getByRole('button', { name: 'Promover', exact: true }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Caso de teste promovido' }).first()).toBeVisible()
    await expect(simulate.getByRole('button', { name: 'Voltar a cenário' })).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/promote'))).toHaveLength(1)

    await simulate.getByRole('button', { name: 'Rodar casos de teste' }).click()
    await expect(simulate.getByText('1 de 1 caso passou · pode liberar a revisão')).toBeVisible()
    await simulate.getByRole('button', { name: 'Fechar' }).click()

    // Quebrar a regra: a quantidade das dobradiças passa a "dobradicas * 3" e o rascunho é salvo.
    await editQuantityFormula(page, 'dobradicas * 3')
    await page.getByRole('button', { name: 'Salvar rascunho' }).first().click()
    await expect.poll(puts).toBe(1)
    expect(state.definition.scenarios).toEqual([expect.objectContaining({ id: 'sc1', isTestCase: true })])

    // O caso falha, com a diferença linha a linha.
    await page.getByRole('button', { name: 'Simular', exact: true }).first().click()
    await simulate.getByRole('button', { name: 'Rodar casos de teste' }).click()
    await expect(simulate.getByText('0 de 1 caso passou · 1 caso falhou')).toBeVisible()
    const diff = simulate.getByRole('table', { name: 'Diferença do caso Obra de 2,5 m' })
    await expect(diff.getByRole('row', { name: /DOB-001/ })).toContainText('Quantidade diferente')
    await expect(diff.getByRole('row', { name: /DOB-001/ })).toContainText('+2')
    await simulate.getByRole('button', { name: 'Fechar' }).click()

    // Liberar: o 2FA é pedido no ato e, com o código, a liberação roda os casos de novo e fica travada pelo caso que falhou. Nada muda.
    await page.getByRole('button', { name: 'Liberar revisão' }).first().click()
    const release = page.getByRole('alertdialog')
    await expect(release.getByText('Aviso de responsabilidade')).toBeVisible()
    await release.getByRole('button', { name: 'Liberar revisão' }).click()
    await confirmCode(page)
    const refusal = release.getByRole('alert')
    await expect(refusal).toContainText('1 caso de teste está falhando. Corrija a regra ou confira o esperado antes de liberar.')
    await expect(refusal).toContainText('Obra de 2,5 m: o resultado calculado é diferente do esperado.')
    expect(twoFactor.state.proved).toBe(true)
    expect(state.released).toBe(false)
    expect(releases()).toBe(2)
    await release.getByRole('button', { name: 'Voltar' }).click()

    // Corrigir a regra, salvar e liberar: o 2FA confirmado agora há pouco vale, os casos passam e a revisão fica liberada.
    await editQuantityFormula(page, ORIGINAL_FORMULA)
    await page.getByRole('button', { name: 'Salvar rascunho' }).first().click()
    await expect.poll(puts).toBe(2)
    await page.getByRole('button', { name: 'Liberar revisão' }).first().click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Liberar revisão' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Revisão 0 liberada' }).first()).toBeVisible()
    expect(state.released).toBe(true)
    expect(state.testCasesPassed).toBe(1)
    expect(releases()).toBe(3)
    expect(twoFactor.state.steps).toBe(1)
    await expect(page.getByText('Revisão liberada, só leitura.', { exact: false })).toBeVisible()
    await expect(page.getByText('Esta revisão foi liberada sem casos de teste.', { exact: false })).toHaveCount(0)
  })

  test('2. Editor avançado (CFG-02d): erro da fórmula livre na posição, correção e comparação com a revisão anterior', async ({ page }, info) => {
    test.skip(info.project.name === 'celular', 'O editor é só leitura abaixo de tablet, a fórmula livre inclusive (CFG-02d CA 5)')
    test.setTimeout(90_000)
    const { api, calls, formula } = modelApi({ twoRevisions: true })
    await mockApi(page, api)

    await page.goto('/app/configurador/modelos/c1')
    await expect(page.getByRole('heading', { level: 1, name: 'PORTAO · Portão sob medida' })).toBeVisible()
    await expect(page.getByText('Revisão 1 em rascunho. A revisão 0 continua valendo até esta ser liberada.')).toBeVisible()

    // A fórmula livre da quantidade, no editor avançado.
    await page.getByRole('tab', { name: 'Regras de material' }).click()
    await page.getByRole('button', { name: 'Editar regra 1' }).click()
    const rule = page.getByRole('dialog', { name: 'Regra de material' })
    const editor = rule.getByRole('combobox', { name: 'Fórmula', exact: true })
    await expect(editor).toHaveValue(ORIGINAL_FORMULA)

    // Erro: o trecho fica sublinhado na posição que o servidor devolveu e a mensagem é anunciada (não só pintada).
    await editor.fill('dobradicas * * 2')
    await expect(rule.getByRole('alert').filter({ hasText: 'Coluna 14: Era esperado um número, texto, nome, função ou parêntese.' })).toBeVisible()
    await expect(editor).toHaveAttribute('aria-invalid', 'true')
    await expect(rule.locator('span.decoration-wavy')).toHaveText('*')
    expect(calls.filter((c) => c.path.endsWith('/analyze')).length).toBeGreaterThan(0)

    // Corrigido: o erro some e o editor diz o tipo do resultado.
    await editor.fill('dobradicas * 3')
    await expect(rule.getByText('Resulta em número')).toBeVisible()
    await expect(editor).toHaveAttribute('aria-invalid', 'false')
    await expect(rule.getByRole('alert')).toHaveCount(0)
    await rule.getByRole('button', { name: 'Salvar', exact: true }).click()
    await page.getByRole('button', { name: 'Salvar rascunho' }).first().click()
    await expect.poll(() => calls.filter((c) => c.method === 'PUT').length).toBe(1)
    expect(formula()).toBe('dobradicas * 3')

    // Comparar o rascunho (revisão 1) com a liberada (revisão 0): a mudança em frase legível e o próximo passo.
    await page.getByRole('tab', { name: 'Revisões' }).click()
    await expect(page.getByRole('list', { name: 'Revisões do configurador' })).toBeVisible()
    await page.getByRole('button', { name: 'Comparar com a anterior' }).click()
    const comparison = page.getByRole('region', { name: 'Comparação da revisão 0 com a revisão 1' })
    await expect(comparison.getByRole('heading', { name: 'Revisão 0 → revisão 1' })).toBeVisible()
    await expect(comparison.getByText('1 muda.')).toBeVisible()
    await expect(comparison.getByText("Regra Dobradiça reforçada: de 'dobradicas * 2' para 'dobradicas * 3'")).toBeVisible()
    await expect(comparison.getByText('Mudou', { exact: true })).toBeVisible()
    const next = comparison.getByRole('region', { name: 'Próximo passo' })
    await expect(next.getByRole('button', { name: 'Simular' })).toBeVisible()
    await expect(next.getByRole('button', { name: 'Liberar revisão' })).toBeVisible()
    const compared = calls.find((c) => c.path.endsWith('/revisions/compare'))
    expect(compared?.search).toContain('from=r0')
    expect(compared?.search).toContain('to=r1')
  })

  test('3. Fila de validação (CFG-03c): pedir pelo orçamento, ver na Minha pauta de quem valida, validar com 2FA e o aviso de volta', async ({ page }) => {
    test.setTimeout(120_000)
    const { api, calls, state, flow, twoFactor } = validationQueueApi()
    await mockApi(page, api)

    // Quem vende pede a validação do item configurado.
    state.persona = 'vendas'
    await page.goto('/app/orcamentos/q1?aba=itens')
    const itemsList = page.getByRole('list', { name: 'Itens do orçamento' })
    await expect(itemsList.getByText('Sugestão a validar')).toBeVisible()
    await page.getByRole('button', { name: 'Pedir validação' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Validação pedida' }).first()).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/configuration/request-validation'))).toHaveLength(1)
    expect(state.notices.map((n) => n.to)).toEqual(['engenharia'])

    // Quem valida vê o memorial na Minha pauta e o aviso no sino (só número, produto e link: nada de cliente nem valor).
    state.persona = 'engenharia'
    await page.goto('/app')
    const pauta = page.getByRole('region', { name: 'Minha pauta' })
    const card = pauta.getByRole('group', { name: 'Destrava outra pessoa ou dinheiro' })
    await expect(card.getByRole('heading', { name: '1 memorial a validar' })).toBeVisible()
    await expect(card.getByText('Portão sob medida · pedido por Bia Vendedora')).toBeVisible()
    await page.getByRole('button', { name: '1 notificações não lidas' }).click()
    const notice = page.getByRole('button', { name: /Memorial CFG-2026-0001 \(Portão sob medida\) espera a sua validação\./ })
    await expect(notice).toBeVisible()
    await expect(notice).not.toContainText('Aurora')
    await page.keyboard.press('Escape')

    // A pauta leva direto ao memorial; a validação pede o código de 2FA no ato.
    await card.getByRole('link', { name: 'Validar memorial: CFG-2026-0001' }).click()
    await expect(page).toHaveURL(/\/app\/configurador\/memoriais\/m1$/)
    await expect(page.getByRole('heading', { level: 1, name: 'CFG-2026-0001' })).toBeVisible()
    await page.getByRole('button', { name: 'Validar memorial' }).click()
    const validate = page.getByRole('dialog', { name: /Validar CFG-2026-0001/ })
    await validate.getByRole('checkbox').check()
    await validate.getByRole('button', { name: 'Validar memorial' }).click()
    await confirmCode(page)
    await expect(page.getByRole('status').filter({ hasText: 'Validado' }).first()).toBeVisible()
    expect(twoFactor.state.proved).toBe(true)
    expect(flow.memorialStatus).toBe('Validated')

    // Validado, sai da pauta.
    await page.goto('/app')
    await expect(page.getByText('Nada pendente para você hoje.')).toBeVisible()

    // Quem pediu recebe o aviso de volta, que leva ao orçamento; o próximo passo é atualizar o item.
    state.persona = 'vendas'
    await page.goto('/app')
    await page.getByRole('button', { name: '1 notificações não lidas' }).click()
    await page.getByRole('button', { name: /Memorial CFG-2026-0001 validado\./ }).click()
    await expect(page).toHaveURL(/\/app\/orcamentos\/q1(\?|$)/)
    expect(state.notices.find((n) => n.id === 'n2')?.readAt).not.toBeNull()
    await page.goto('/app/orcamentos/q1?aba=itens')
    await expect(itemsList.getByText('O memorial mudou depois de aplicado')).toBeVisible()
    await itemsList.getByRole('button', { name: 'Ver o que muda' }).click()
    await itemsList.getByRole('button', { name: 'Atualizar o item' }).click()
    await expect(itemsList.getByText('Validado por Ana Souza')).toBeVisible()
  })
})
