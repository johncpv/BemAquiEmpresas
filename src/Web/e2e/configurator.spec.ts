import { expect, type Page, test } from '@playwright/test'
import { editorApi, flowApi, TEST_CODE } from './configurator-api'
import { mockApi } from './mock-api'

/**
 * Fechamento da Entrega 1 do configurador (CFG-E1): um cenário por fluxo principal, com o exemplo fictício "Portão sob medida". O backend é simulado
 * (e2e/configurator-api.ts); as regras reais, o 2FA e a trava estão nos testes de integração .NET. Os cenários 1 a 5 contam a mesma história em
 * telas diferentes; o 6 prova o tenant sem o módulo.
 */

async function noOverflow(page: Page) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

/** O passo "Confirme o código" que a recusa de 2FA recente abre: confirma o código de teste e a ação é repetida. */
async function confirmCode(page: Page) {
  const stepUp = page.getByRole('dialog', { name: 'Confirme o código' })
  await expect(stepUp.getByText('Para continuar, confirme o código da verificação em duas etapas.')).toBeVisible()
  await stepUp.getByLabel('Código do aplicativo').fill(TEST_CODE)
  await stepUp.getByRole('button', { name: 'Confirmar' }).click()
}

test.describe('Configurador de produto: Entrega 1 (CFG-E1)', () => {
  test('1. Montar e liberar: exemplo, ajustes pela tela, cenário com lista esperada e liberação com 2FA', async ({ page }, info) => {
    test.skip(info.project.name === 'celular', 'O editor é só leitura abaixo de tablet (CFG-01b CA 41)')
    test.setTimeout(90_000)
    const { api, calls, state, twoFactor } = editorApi()
    await mockApi(page, api)

    // Vazio: a lista oferece "Começar por um exemplo".
    await page.goto('/app/configurador/modelos')
    await expect(page.getByText('Nenhum configurador ainda.')).toBeVisible()
    await page.getByRole('button', { name: /Começar por um exemplo/ }).first().click()
    const sample = page.getByRole('alertdialog')
    await expect(sample.getByText('O que vem no arquivo')).toBeVisible()
    await expect(sample.getByText('Nenhuma regra com erro: tudo no arquivo tem par neste Estoque.')).toBeVisible()
    await sample.getByRole('button', { name: 'Importar', exact: true }).click()

    // O editor abre com o rascunho do exemplo: pergunta, tabela por faixa, cálculo e regra de material com regra pronta.
    await expect(page.getByRole('heading', { level: 1, name: 'PORTAO · Portão sob medida' })).toBeVisible()
    await expect(page.getByText('Exemplo', { exact: true })).toBeVisible()
    await expect(page.getByRole('list', { name: 'Perguntas do configurador' }).getByText('Largura do vão')).toBeVisible()

    // Uma pergunta nova.
    await page.getByRole('button', { name: 'Nova pergunta' }).click()
    await page.getByRole('textbox', { name: 'Rótulo', exact: true }).fill('Altura da folha')
    // A tabela por faixa do exemplo, na aba Dados técnicos.
    await page.getByRole('tab', { name: 'Dados técnicos' }).click()
    await expect(page.getByRole('grid', { name: 'Linhas da tabela Dobradiças por largura' })).toBeVisible()
    // Um cálculo em fórmula livre.
    await page.getByRole('tab', { name: 'Cálculos' }).click()
    await page.getByRole('button', { name: 'Novo cálculo' }).first().click()
    const calculation = page.getByRole('dialog', { name: 'Novo cálculo' })
    await calculation.getByRole('textbox', { name: 'Rótulo' }).fill('Folga lateral')
    await calculation.getByRole('textbox', { name: 'Fórmula' }).fill('largura / 1000')
    await calculation.getByRole('button', { name: 'Salvar', exact: true }).click()
    await expect(page.getByText('Folga lateral')).toBeVisible()
    // Uma verificação que bloqueia.
    await page.getByRole('tab', { name: 'Verificações' }).click()
    await page.getByRole('button', { name: 'Nova verificação' }).first().click()
    const check = page.getByRole('dialog', { name: 'Nova verificação' })
    await check.getByRole('textbox', { name: 'Fórmula' }).fill('largura <= 5000')
    await expect(check.getByRole('combobox', { name: 'Quando falhar' })).toHaveValue('Block')
    await check.getByRole('textbox', { name: 'Mensagem' }).fill('A largura do vão passa de 5000 mm.')
    await check.getByRole('button', { name: 'Salvar', exact: true }).click()
    await expect(page.getByText('A largura do vão passa de 5000 mm.')).toBeVisible()

    await page.getByRole('button', { name: 'Salvar rascunho' }).first().click()
    await expect(page.getByRole('status').filter({ hasText: 'Rascunho salvo' }).first()).toBeVisible()
    expect(calls.filter((c) => c.method === 'PUT')).toHaveLength(1)
    expect(state.definition.checks).toHaveLength(1)

    // Simular: salva um cenário com a lista esperada colada da planilha e roda todos.
    await page.getByRole('button', { name: 'Simular', exact: true }).first().click()
    const simulate = page.getByRole('dialog', { name: /Simular · PORTAO/ })
    await expect(simulate.getByText('Simulação: nada vira memorial.')).toBeVisible()
    // A pergunta nova ainda não tem resposta: o cálculo só roda com todas as respostas obrigatórias.
    await simulate.getByRole('textbox', { name: 'Altura da folha' }).fill('2000')
    await expect(simulate.getByText('DOB-001', { exact: false }).first()).toBeVisible()
    await simulate.getByRole('button', { name: 'Salvar estas respostas' }).click()
    const naming = page.getByRole('alertdialog')
    await naming.getByRole('textbox', { name: 'Nome do cenário' }).fill('Obra de 2,5 m')
    await naming.getByRole('button', { name: 'Salvar estas respostas' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Cenário salvo' }).first()).toBeVisible()
    await simulate.getByRole('button', { name: 'Colar a lista esperada' }).click()
    const paste = page.getByRole('alertdialog')
    await paste.getByRole('textbox', { name: 'Linhas da planilha' }).fill('DOB-001\t4')
    await expect(paste.getByText('1 linha na prévia · sem erros')).toBeVisible()
    await paste.getByRole('button', { name: 'Guardar a lista esperada' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Lista esperada guardada' }).first()).toBeVisible()
    await simulate.getByRole('button', { name: 'Rodar todos' }).click()
    await expect(simulate.getByText('Igual ao esperado').first()).toBeVisible()
    await simulate.getByRole('button', { name: 'Fechar' }).click()

    // Liberar pede o código de 2FA no ato: a primeira tentativa é recusada, o código libera e a revisão fica liberada.
    await page.getByRole('button', { name: 'Liberar revisão' }).first().click()
    const release = page.getByRole('alertdialog')
    await expect(release.getByText('Aviso de responsabilidade')).toBeVisible()
    await release.getByRole('button', { name: 'Liberar revisão' }).click()
    await confirmCode(page)
    await expect(page.getByRole('status').filter({ hasText: 'Revisão 0 liberada' }).first()).toBeVisible()
    expect(twoFactor.state.proved).toBe(true)
    expect(calls.filter((c) => c.path.endsWith('/release'))).toHaveLength(2)
    await expect(page.getByText('Revisão liberada, só leitura.', { exact: false })).toBeVisible()

    // O Simular da revisão liberada mostra a lista esperada do cenário salvo.
    await page.getByRole('button', { name: 'Simular', exact: true }).first().click()
    await page.getByRole('button', { name: 'Obra de 2,5 m' }).click()
    await expect(page.getByText('Diferença para o esperado')).toBeVisible()
  })

  test('2. Configurar no orçamento: nada é gravado antes de "Aplicar ao item" e o vendedor sem custo não vê a lista de materiais', async ({ page }) => {
    const { api, calls } = flowApi()
    await mockApi(page, api)
    await page.goto('/app/orcamentos/q1?aba=itens')
    await expect(page.getByText('Adicione o equipamento ou serviço que o cliente pediu.')).toBeVisible()
    await page.getByRole('button', { name: 'Configurar novo item' }).click()
    const panel = page.getByRole('dialog', { name: 'Configurar o item' })
    await expect(panel.getByLabel('Largura do vão (mm)')).toHaveValue('2500')
    await expect(panel.getByLabel('Acabamento')).toHaveValue('galvanizado')
    await panel.getByRole('button', { name: 'Calcular' }).click()

    // Resultado: sugestão, preço e especificação; nenhum memorial existe ainda.
    await expect(panel.getByText('Sugestão a validar')).toBeVisible()
    await expect(panel.getByText('Portão sob medida', { exact: true })).toBeVisible()
    await expect(panel.getByText('Preço sugerido')).toBeVisible()
    await expect(panel.getByText('Lista de materiais')).toHaveCount(0)
    expect(calls.filter((c) => c.path.endsWith('/configuration/calculate'))).toHaveLength(1)
    expect(calls.filter((c) => c.path.endsWith('/configuration/apply'))).toHaveLength(0)
    await noOverflow(page)

    await panel.getByRole('button', { name: 'Revisar o que vai mudar' }).click()
    await expect(panel.getByText('O que vai mudar no item')).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/configuration/apply'))).toHaveLength(0)
    await panel.getByRole('button', { name: 'Aplicar ao item' }).click()

    // O item fica com o produto, o preço sugerido e o chip; só agora o memorial nasceu.
    const itemsList = page.getByRole('list', { name: 'Itens do orçamento' })
    await expect(itemsList.getByText('Sugestão a validar')).toBeVisible()
    await expect(itemsList.getByText('CFG-2026-0001')).toBeVisible()
    await expect(itemsList.getByText('Estimado (1)')).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/configuration/apply'))).toHaveLength(1)
  })

  test('2b. Com a permissão de custo, o resultado traz a lista de materiais', async ({ page }) => {
    const { api } = flowApi({ seeCost: true })
    await mockApi(page, api)
    await page.goto('/app/orcamentos/q1?aba=itens')
    await page.getByRole('button', { name: 'Configurar novo item' }).click()
    const panel = page.getByRole('dialog', { name: 'Configurar o item' })
    await panel.getByRole('button', { name: 'Calcular' }).click()
    await expect(panel.getByText('Lista de materiais (2)')).toBeVisible()
  })

  test('3. Trava "Antes de enviar": o envio com memorial não validado é recusado e a validação é pedida', async ({ page }) => {
    const { api, calls, state } = flowApi({ applied: true })
    await mockApi(page, api)
    await page.goto('/app/orcamentos/q1?aba=documentos')
    await page.getByRole('button', { name: 'Enviar por e-mail' }).click()
    const send = page.getByRole('alertdialog')
    await send.getByRole('button', { name: 'Enviar orçamento' }).click()
    await expect(send.getByText('O item 1 tem memorial ainda não validado pela Engenharia.')).toBeVisible()
    expect(state.quoteStatus).toBe('Draft')
    await page.keyboard.press('Escape')

    await page.goto('/app/orcamentos/q1?aba=itens')
    await page.getByRole('button', { name: 'Pedir validação' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Validação pedida' })).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/configuration/request-validation'))).toHaveLength(1)
    await expect(page.getByRole('button', { name: 'Pedir validação' })).toHaveCount(0)
  })

  test('4. Validar: ajuste com motivo, validação com 2FA, atualizar o item, enviar com a especificação técnica', async ({ page }) => {
    test.setTimeout(90_000)
    const { api, calls, state, twoFactor } = flowApi({ applied: true })
    state.requested = true
    await mockApi(page, api)

    // A Engenharia abre a lista "A validar" filtrada pelas pedidas.
    await page.goto('/app/configurador/memoriais')
    await page.getByRole('checkbox', { name: /Só as pedidas/ }).check()
    await expect(page.getByText('Validação pedida').first()).toBeVisible()
    await page.getByRole('link', { name: 'CFG-2026-0001' }).first().click() // a linha da lista tem o link da linha inteira e o do número: ambos levam ao memorial
    await expect(page.getByRole('heading', { level: 1, name: 'CFG-2026-0001' })).toBeVisible()

    // Ajuste manual com motivo na linha das dobradiças.
    await page.getByRole('button', { name: 'Ajustar' }).first().click()
    const adjust = page.getByRole('alertdialog')
    await adjust.getByLabel('Quantidade (unidade de estoque)').fill('6')
    await adjust.getByLabel('Motivo').fill('Medido no local: folha mais pesada')
    await adjust.getByRole('button', { name: 'Ajustar linha' }).click()
    await expect(page.getByText('Medido no local: folha mais pesada', { exact: false })).toBeVisible()
    expect(calls.filter((c) => c.path.endsWith('/lines'))).toHaveLength(1)
    await noOverflow(page)

    // Validar com o código de 2FA no ato.
    await page.getByRole('button', { name: 'Validar memorial' }).click()
    const validate = page.getByRole('dialog', { name: /Validar CFG-2026-0001/ })
    await expect(validate.getByText('Ajustes manuais')).toBeVisible()
    await expect(validate.getByText('Dobradiça reforçada: calculado 4, ajustado 6', { exact: false })).toBeVisible()
    await validate.getByRole('checkbox').check()
    await validate.getByRole('button', { name: 'Validar memorial' }).click()
    await confirmCode(page)
    await expect(page.getByRole('status').filter({ hasText: 'Validado' }).first()).toBeVisible()
    expect(twoFactor.state.proved).toBe(true)
    expect(calls.filter((c) => c.path.endsWith('/validate'))).toHaveLength(2)
    await noOverflow(page)

    // O item do orçamento avisa que o memorial mudou, atualiza e passa a mostrar quem validou.
    await page.goto('/app/orcamentos/q1?aba=itens')
    const itemsList = page.getByRole('list', { name: 'Itens do orçamento' })
    await expect(itemsList.getByText('O memorial mudou depois de aplicado')).toBeVisible()
    await itemsList.getByRole('button', { name: 'Ver o que muda' }).click()
    await itemsList.getByRole('button', { name: 'Atualizar o item' }).click()
    await expect(itemsList.getByText('Validado por Ana Souza')).toBeVisible()
    await expect(itemsList.getByText('Especificação técnica').first()).toBeVisible()

    // Com o memorial validado, o orçamento é enviado.
    await page.goto('/app/orcamentos/q1?aba=documentos')
    await page.getByRole('button', { name: 'Enviar por e-mail' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Enviar orçamento' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Orçamento enviado' }).first()).toBeVisible()
    expect(state.sentCount).toBe(1)
  })

  test('5. Aprovar e criar a BOM pelo memorial: linha ajustada marcada e liberação como hoje', async ({ page }) => {
    test.setTimeout(90_000)
    const { api, state } = flowApi({ applied: true })
    state.memorialStatus = 'Validated'
    state.adjusted = true
    state.quoteStatus = 'Sent'
    await mockApi(page, api)

    await page.goto('/app/orcamentos/q1?aprovar=1')
    const approve = page.getByRole('alertdialog')
    await approve.getByRole('button', { name: 'Aprovar e gerar contrato' }).click()
    await expect(page.getByText('Aprovado: contrato e projeto criados. Gerando as parcelas…')).toBeVisible()
    expect(state.approved).toBe(true)

    // A OS sem BOM oferece "Criar pelo memorial"; a BOM nasce em rascunho com a linha ajustada marcada.
    await page.goto('/app/producao/os/of1?aba=bom')
    await expect(page.getByText('Esta OS ainda não tem BOM.')).toBeVisible()
    await page.getByRole('button', { name: 'Criar pelo memorial CFG-2026-0001 (rev. 0)' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Criar pelo memorial' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'BOM criada' }).first()).toBeVisible()
    await expect(page.getByText('Criada do memorial CFG-2026-0001, rev. 0.')).toBeVisible()
    await expect(page.getByText('Ajuste manual', { exact: true })).toBeVisible()
    expect(state.bom).toBe('Draft')
    expect(state.bomFromMemorial).toBe(true)

    // Liberada como hoje.
    await page.getByRole('button', { name: 'Liberar BOM' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Liberar BOM' }).click()
    await expect(page.getByRole('button', { name: 'Revisar BOM' })).toBeVisible()
    expect(state.bom).toBe('Released')
  })

  test('6. Módulo desligado: nenhum elemento do configurador e o fluxo de hoje funciona', async ({ page }) => {
    test.setTimeout(90_000)
    const { api, state } = flowApi({ moduleOff: true })
    state.quoteStatus = 'Sent'
    await mockApi(page, api)

    await page.goto('/app/orcamentos/q1?aba=itens')
    await expect(page.getByText('Adicione o equipamento ou serviço que o cliente pediu.')).toBeVisible()
    await expect(page.getByRole('button', { name: /Configurar/ })).toHaveCount(0)
    await expect(page.getByText('Sugestão a validar')).toHaveCount(0)
    await expect(page.getByRole('link', { name: /Configurador/ })).toHaveCount(0)

    await page.goto('/app/orcamentos/q1?aprovar=1')
    await page.getByRole('alertdialog').getByRole('button', { name: 'Aprovar e gerar contrato' }).click()
    await expect(page.getByText('Aprovado: contrato e projeto criados. Gerando as parcelas…')).toBeVisible()

    await page.goto('/app/producao/os/of1?aba=bom')
    await expect(page.getByText('Esta OS ainda não tem BOM.')).toBeVisible()
    await expect(page.getByRole('button', { name: /Criar pelo memorial/ })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Criar BOM' })).toBeVisible()

    // A rota direta do módulo continua com a tela padrão.
    await page.goto('/app/configurador/modelos')
    await expect(page.getByText('Funcionalidade não liberada nessa versão do sistema.')).toBeVisible()
  })
})
