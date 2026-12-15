import type { Route } from '@playwright/test'
import { CONFIGURATOR_ID, ITEMS, MEMORIAL_ID, QUOTE_ID, editorApi, flowApi, modulesWithConfigurator, permissions, twoFactor } from './configurator-api'
import { json } from './mock-api'

/**
 * Backend em memória do E2E da Entrega 2 do configurador, parte do modelo (CFG-E2 CA 2): casos de teste e trava na liberação (CFG-02c), editor da
 * fórmula livre e comparação de revisões (CFG-02d) e o aviso a quem valida, a Minha pauta e o aviso de volta (CFG-03c). O exemplo é o fictício
 * "Portão sob medida" da Entrega 1 (configurator-api.ts), sem dado de cliente. As regras reais (2FA, trava, comparador, análise da fórmula) estão nos
 * testes de integração .NET; aqui só se prova o fluxo da tela, com as respostas no formato do servidor.
 */
type Handler = (r: Route) => Promise<void> | void
type Json = Record<string, unknown>
type Call = { method: string; path: string; search: string; body: unknown }

const NOTICE = 'O cálculo é uma sugestão do sistema e não substitui o projeto nem a conferência de quem responde pela obra.'
/** O texto do servidor quando falta caso de teste (ConfiguratorRevisionService.MissingCasesMessage). */
const MISSING_CASES = 'Promova ao menos um cenário a caso de teste antes de liberar a revisão.'
/** A quantidade das dobradiças sai de "dobradicas * N" (2 dobradiças por folha no exemplo): com a regra original, 4. */
export const ORIGINAL_FORMULA = 'dobradicas * 2'

const problem = (r: Route, status: number, code: string, detail: string, extra: Json = {}) => json(r, { status, title: detail, detail, code, ...extra }, status)
const item = (id: string) => ITEMS.find((i) => i.id === id)!
const caseItem = (id: string) => { const i = item(id); return { id: i.id, code: i.code, name: i.name, isActive: true } }

interface ScenarioState {
  id: string
  name: string
  notes: string | null
  answers: { key: string; value: string }[]
  expected: { itemId: string; quantity: number }[]
  isTestCase?: boolean
  testExpected?: Json | null
  checkedBy?: string | null
  checkedAt?: string | null
}

interface LineState { id: string; item?: Json; when?: Json | null; quantity?: { ruleKind?: string; ruleParams?: { formula?: string }; formula?: string; phrase?: string | null } & Json }

export interface ModelOptions {
  /** Revisão 0 liberada e a revisão 1 em rascunho (para "Comparar com a anterior"); sem isto, só o rascunho da revisão 0. */
  twoRevisions?: boolean
}

/**
 * Configurador "Portão sob medida" com o cenário "Obra de 2,5 m" (lista esperada colada: DOB-001 = 4) num rascunho: promover a caso de teste, rodar os
 * casos, salvar o rascunho (a quantidade da regra de material muda o resultado), liberar com 2FA e a trava dos casos, analisar a fórmula livre e comparar
 * a revisão em rascunho com a liberada.
 */
export function modelApi(options: ModelOptions = {}) {
  const seed = editorApi({ imported: true })
  const tf = twoFactor()
  const calls: Call[] = []
  const log = (r: Route) => {
    const url = new URL(r.request().url())
    calls.push({ method: r.request().method(), path: url.pathname, search: url.search, body: r.request().postData() ? r.request().postDataJSON() : null })
  }
  const two = !!options.twoRevisions
  const draftId = two ? 'r1' : 'r0'
  const definition = seed.state.definition
  definition.routingRules = []
  definition.routingReference = null
  definition.scenarios = [{
    id: 'sc1', name: 'Obra de 2,5 m', notes: 'Obra de referência do exemplo', answers: [{ key: 'largura', value: '2500' }, { key: 'acabamento', value: 'galvanizado' }],
    expected: [{ itemId: 'it-dobradica', quantity: 4 }], isTestCase: false, testExpected: null, checkedBy: null, checkedAt: null,
  } satisfies ScenarioState]
  const state = {
    released: false,
    testCasesPassed: null as number | null,
    version: 1,
    definition: definition as Json,
    tables: seed.state.tables,
  }

  const scenarios = () => state.definition.scenarios as ScenarioState[]
  const lines = () => state.definition.lines as LineState[]
  const formula = () => String(lines()[0]?.quantity?.ruleParams?.formula ?? lines()[0]?.quantity?.formula ?? ORIGINAL_FORMULA)
  /** O "motor" do mock: dobradiças por folha (2) vezes o fator da fórmula da regra de material. */
  const quantity = () => 2 * Number(/\*\s*(\d+)/.exec(formula())?.[1] ?? '2')
  const testCases = () => scenarios().filter((s) => s.isTestCase)
  const revisionNumber = two ? 1 : 0

  const view = () => ({
    id: draftId, configuratorId: CONFIGURATOR_ID, revision: revisionNumber, status: state.released ? 'Released' : 'Draft', isReadOnly: state.released, definition: state.definition, tables: state.tables,
    definitionHash: `hash-${formula()}`, releasedAt: state.released ? '2026-12-06T12:00:00Z' : null, releasedByName: state.released ? 'Ana Souza' : null, updatedAt: '2026-12-06T10:00:00Z',
    version: state.version, userNames: { u1: 'Ana Souza' }, items: ITEMS.map(({ id, code, name, isActive }) => ({ id, code, name, isActive })), importOrigin: null,
    health: {
      questions: (state.definition.questions as unknown[]).length, constants: 1, constantsToValidate: 0, constantsEmpty: 0, tables: 1, emptyValueCells: 0, inactiveItems: 0,
      variables: (state.definition.variables as unknown[]).length, productDefined: true, lines: lines().length, ruleErrors: 0, checks: 0, testCases: testCases().length, scenarios: scenarios().length,
    },
    insights: { usage: [], lines: [] },
    testCasesPassed: state.released ? state.testCasesPassed : null,
  })
  const summary = (id: string, revision: number, status: string) => ({
    id, revision, status, createdAt: '2026-12-01T09:00:00Z', releasedAt: status === 'Released' ? '2026-12-02T12:00:00Z' : null, releasedByName: status === 'Released' ? 'Ana Souza' : null,
    questionCount: 2, constantCount: 1, tableCount: 1,
  })
  const detail = () => ({
    id: CONFIGURATOR_ID, code: 'PORTAO', name: 'Portão sob medida', description: 'Exemplo fictício para aprender.', responsibilityNotice: NOTICE, isActive: true, version: 1, createdAt: '2026-12-01T09:00:00Z',
    releasedRevisionId: two ? 'r0' : state.released ? 'r0' : null, draftRevisionId: state.released ? null : draftId, canDelete: !two && !state.released,
    revisions: two ? [summary('r0', 0, 'Released'), summary('r1', 1, 'Draft')] : [summary('r0', 0, state.released ? 'Released' : 'Draft')],
  })

  // Casos de teste (CaseResultView): produto, a linha das dobradiças com a quantidade esperada e a calculada, e a assinatura do que a pessoa viu.
  const expectedOf = (s: ScenarioState): number | null => {
    if (s.isTestCase) return ((s.testExpected?.lines as { quantity: number }[] | undefined)?.[0]?.quantity) ?? null
    return s.expected[0]?.quantity ?? null
  }
  const caseResult = (s: ScenarioState) => {
    const calculated = quantity()
    const expected = expectedOf(s)
    const equal = expected === null || expected === calculated
    const product = { item: caseItem('it-portao'), pending: 'None' }
    return {
      scenarioId: s.id, name: s.name, isTestCase: !!s.isTestCase, preview: !s.isTestCase, hasPasted: s.expected.length > 0, passed: equal, message: null, questionKey: null,
      signature: `sig-${calculated}`, expectedProduct: product, calculatedProduct: product, expectedUnidentified: 0, calculatedUnidentified: 0,
      equalRows: equal ? 1 : 0, differentRows: equal ? 0 : 1,
      rows: [{
        item: caseItem('it-dobradica'), expectedQuantity: expected, expectedPending: 'None', calculatedQuantity: calculated, calculatedPending: 'None',
        difference: expected === null ? 0 : calculated - expected, situation: equal ? 'Equal' : 'QuantityDifferent',
      }],
    }
  }
  const run = (scenarioId: string | null) => {
    const picked = scenarioId ? scenarios().filter((s) => s.id === scenarioId) : testCases()
    const results = picked.map(caseResult)
    const cases = results.filter((r) => r.isTestCase)
    return { configuratorId: CONFIGURATOR_ID, revisionId: draftId, total: cases.length, passed: cases.filter((r) => r.passed).length, failed: cases.filter((r) => !r.passed).length, results }
  }

  const simulation = (scenarioId: string | null) => {
    const calculated = quantity()
    const expected = scenarioId ? scenarios().find((s) => s.id === scenarioId)?.expected ?? [] : []
    const same = expected.length > 0 && expected[0].quantity === calculated
    const comparison = expected.length === 0 ? null : {
      status: same ? 'Equal' : 'Different', totalRows: 1, equalRows: same ? 1 : 0, differentRows: same ? 0 : 1, pendingRows: 0, unidentifiedPending: 0,
      rows: [{ itemId: 'it-dobradica', code: 'DOB-001', name: 'Dobradiça reforçada', isActive: true, expected: expected[0].quantity, calculated, difference: calculated - expected[0].quantity, situation: same ? 'Equal' : 'Different' }],
    }
    return {
      configuratorId: CONFIGURATOR_ID, revisionId: draftId, revision: revisionNumber, revisionStatus: state.released ? 'Released' : 'Draft', engineVersion: 1, resultHash: `res-${calculated}`, steps: 12,
      product: { item: item('it-portao'), pending: 'None', reason: null, whyId: null },
      specification: [{ key: 'largura', label: 'Largura do vão', value: '2500', unit: 'mm', isCalculation: false, pending: 'None', whyId: null }],
      checks: [], lines: [{ sequence: 1, group: 'Ferragens', item: item('it-dobradica'), quantity: calculated, scrapPct: 0, pending: 'None', pendingCode: null, reason: null, ruleIds: ['l1'], whyIds: [] }],
      skipped: [], pendings: [], rulesWithError: 0, blocked: false, suggestions: [], why: {}, comparison, ignoredAnswers: 0,
    }
  }

  /** O que a tela grava volta como veio, com três cuidados do servidor: id nos novos, os campos de caso de teste mantidos (o servidor é o dono deles) e as tabelas não enviadas mantidas. */
  const merge = (body: { definition: Json; tables: Json[] }) => {
    const before = new Map(scenarios().map((s) => [s.id, s]))
    const oldLines = new Map(lines().map((l) => [l.id, l]))
    const next = body.definition
    next.scenarios = ((next.scenarios ?? []) as ScenarioState[]).map((s, i) => {
      const old = before.get(s.id)
      return old ? { ...s, isTestCase: old.isTestCase, testExpected: old.testExpected, checkedBy: old.checkedBy, checkedAt: old.checkedAt } : { ...s, id: s.id ?? `sc-novo-${i}`, isTestCase: false, testExpected: null }
    })
    next.lines = ((next.lines ?? []) as LineState[]).map((l, i) => {
      const old = oldLines.get(l.id)
      const q = l.quantity
      // A regra pronta "Item fixo" do mock não tem campos: o item da regra gravada continua o mesmo.
      return { ...l, id: l.id ?? `l-novo-${i}`, item: old?.item ?? l.item, quantity: q?.ruleKind === 'Free' ? { ...q, formula: q.ruleParams?.formula ?? '', phrase: null, issues: [], resultType: 'Number' } : q, when: l.when ?? old?.when ?? null }
    })
    state.definition = next
    const sent = new Map((body.tables ?? []).map((t) => [t.id, t]))
    state.tables = state.tables.map((t) => sent.get(t.id) ?? t)
    state.version++
  }

  const base = `/api/v1/configurator/configurators/${CONFIGURATOR_ID}`
  const revision = `${base}/revisions/${draftId}`
  const api: Record<string, Handler> = {
    'GET /api/v1/me/permissions': permissions(modulesWithConfigurator()),
    'GET /api/v1/configurator/rule-kinds': seed.api['GET /api/v1/configurator/rule-kinds'],
    'GET /api/v1/configurator/items': seed.api['GET /api/v1/configurator/items'],
    'POST /api/v1/configurator/items/resolve': seed.api['POST /api/v1/configurator/items/resolve'],
    // A referência das funções do motor (uma fonte só para o editor e a ajuda).
    'GET /api/v1/configurator/formula-reference': (r) => json(r, {
      functions: [
        { name: 'BUSCAR', signature: 'BUSCAR(tabela; coluna; chave)', summary: 'Procura o valor da coluna na linha da tabela que casa com a chave.', example: 'BUSCAR(faixas; dobradicas; largura)', resultType: 'Any' },
        { name: 'ARRED', signature: 'ARRED(valor; casas)', summary: 'Arredonda o valor para o número de casas decimais.', example: 'ARRED(largura / 1000; 2)', resultType: 'Number' },
      ],
    }),
    'GET /api/v1/configurator/configurators': (r) => json(r, { items: [], page: 1, pageSize: 20, total: 0 }),
    [`GET ${base}`]: (r) => json(r, detail()),
    [`GET ${revision}`]: (r) => json(r, view()),
    [`GET ${base}/history`]: (r) => json(r, { items: [], page: 1, pageSize: 20, total: 0 }),
    [`GET ${base}/engine-checks`]: (r) => json(r, []),
    [`PUT ${revision}`]: (r) => {
      log(r)
      merge(r.request().postDataJSON() as { definition: Json; tables: Json[] })
      return json(r, view())
    },
    [`POST ${revision}/simulate`]: (r) => {
      log(r)
      return json(r, simulation((r.request().postDataJSON() as { scenarioId?: string | null }).scenarioId ?? null))
    },
    // CFG-02c: rodar os casos (ou a prévia de um cenário), promover e a liberação com a trava.
    [`POST ${revision}/test-cases/run`]: (r) => {
      log(r)
      return json(r, run((r.request().postDataJSON() as { scenarioId?: string | null }).scenarioId ?? null))
    },
    [`POST ${revision}/scenarios/sc1/promote`]: (r) => {
      log(r)
      const body = r.request().postDataJSON() as { source?: string | null; signature: string }
      const s = scenarios().find((x) => x.id === 'sc1')!
      if (body.signature !== `sig-${quantity()}`) return problem(r, 409, 'test_case_result_changed', 'O resultado mudou depois que você conferiu. Confira de novo.')
      const expected = body.source === 'pasted' ? s.expected[0].quantity : quantity()
      Object.assign(s, {
        isTestCase: true, checkedBy: 'u1', checkedAt: '2026-12-06T10:30:00Z',
        testExpected: { productItemId: 'it-portao', productPending: 'None', lines: [{ itemId: 'it-dobradica', quantity: expected, pending: 'None' }], unidentifiedPending: 0 },
      })
      state.version++
      return json(r, view())
    },
    [`GET ${revision}/release-preview`]: (r) => {
      const missing = testCases().length === 0
      return json(r, {
        revision: revisionNumber, questions: (state.definition.questions as unknown[]).length, constantsToValidate: 0, constantsEmpty: 0, inactiveItems: 0, canRelease: !missing,
        problems: missing ? [MISSING_CASES] : [], responsibilityNotice: NOTICE, findings: missing ? [{ tab: 'simular', id: null, message: MISSING_CASES, code: 'test_cases_missing' }] : [],
        warnings: [], testCases: testCases().length, changes: two ? { previousRevision: 0, added: 0, removed: 0, changed: formula() === ORIGINAL_FORMULA ? 0 : 1 } : null,
      })
    },
    [`POST ${revision}/release`]: (r) => {
      log(r)
      // O 2FA recente é da rota (vem antes da regra); os casos rodam de novo dentro da liberação.
      if (!tf.state.proved) return tf.refuse(r)
      if (testCases().length === 0) return problem(r, 422, 'test_cases_missing', MISSING_CASES, { errors: { testCases: [MISSING_CASES] } })
      const failing = testCases().map(caseResult).filter((c) => !c.passed)
      if (failing.length > 0) {
        return problem(r, 422, 'test_cases_failing', failing.length === 1 ? '1 caso de teste está falhando. Corrija a regra ou confira o esperado antes de liberar.' : `${failing.length} casos de teste estão falhando. Corrija a regra ou confira o esperado antes de liberar.`,
          { errors: { testCases: failing.map((c) => `${c.name}: o resultado calculado é diferente do esperado.`) } })
      }
      state.released = true
      state.testCasesPassed = testCases().length
      state.version++
      return json(r, view())
    },
    // CFG-02d: análise da fórmula livre (erro com a posição) e a comparação das revisões.
    [`POST ${revision}/analyze`]: (r) => {
      log(r)
      const text = String((r.request().postDataJSON() as { formula: string }).formula ?? '')
      const doubled = /\*\s*\*/.exec(text)
      if (doubled) {
        const start = doubled.index + doubled[0].length - 1
        return json(r, { isValid: false, resultType: null, unit: null, errors: [{ code: 'formula_syntax', message: 'Era esperado um número, texto, nome, função ou parêntese.', start, end: start + 1 }] })
      }
      return json(r, { isValid: true, resultType: 'Number', unit: null, errors: [] })
    },
    [`GET ${base}/revisions/compare`]: (r) => {
      log(r)
      const changed = formula() !== ORIGINAL_FORMULA
      return json(r, {
        fromRevisionId: 'r0', fromRevision: 0, toRevisionId: draftId, toRevision: revisionNumber,
        comparison: {
          sections: changed ? [{ key: 'lines', title: 'Regras de material', changes: [{ kind: 'changed', element: 'line', elementId: 'l1', text: `Regra Dobradiça reforçada: de '${ORIGINAL_FORMULA}' para '${formula()}'` }] }] : [],
          added: 0, removed: 0, changed: changed ? 1 : 0, truncated: false, isEmpty: !changed,
        },
      })
    },
    'POST /api/v1/me/2fa/step-up': (r) => { log(r); return tf.handler(r) },
  }
  return { api, calls, state, twoFactor: tf, quantity, formula }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// CFG-03c: pedir validação pelo orçamento, Minha pauta de quem valida, validar e o aviso de volta
// ---------------------------------------------------------------------------------------------------------------------------------------------------

export type Persona = 'vendas' | 'engenharia'

const PEOPLE: Record<Persona, { userId: string; name: string; email: string }> = {
  vendas: { userId: 'u2', name: 'Bia Vendedora', email: 'bia@exemplo.com.br' },
  engenharia: { userId: 'u1', name: 'Ana Souza', email: 'ana@exemplo.com.br' },
}

interface Notice { id: string; to: Persona; type: string; title: string; link: string; createdAt: string; readAt: string | null }

/**
 * O orçamento ORC-2026-0001 com o item aplicado (memorial CFG-2026-0001 em "Sugestão a validar") da Entrega 1, mais o que a CFG-03c acrescenta: a notificação
 * a quem valida no pedido, a categoria `configurator.validation_pending` da Minha pauta e a notificação de volta a quem pediu. As duas pessoas usam o mesmo
 * navegador: `state.persona` troca quem está logado (o servidor real filtra pauta e sino pelo usuário).
 */
export function validationQueueApi() {
  const flow = flowApi({ applied: true })
  const state = { persona: 'vendas' as Persona, notices: [] as Notice[] }
  const memorialLink = `/app/configurador/memoriais/${MEMORIAL_ID}`

  const requestKey = `POST /api/v1/quotes/${QUOTE_ID}/items/i1/configuration/request-validation`
  const validateKey = `POST /api/v1/configurator/configurations/${MEMORIAL_ID}/validate`
  const request = flow.api[requestKey]
  const validate = flow.api[validateKey]

  const mine = () => state.notices.filter((n) => n.to === state.persona)
  const agenda = () => {
    const waiting = flow.state.requested && flow.state.memorialStatus === 'Suggested'
    if (!waiting || state.persona !== 'engenharia') return { items: [], failures: [], total: 0 }
    return {
      items: [{
        category: 'configurator.validation_pending', title: '1 memorial a validar', why: 'O pedido mais antigo é de 06/12.', link: '/app/configurador/memoriais?pedidas=true',
        dueDate: null, amount: null, tier: 'Unblocks', count: 1, action: 'Validar memorial',
        entries: [{ title: 'CFG-2026-0001', detail: 'Portão sob medida · pedido por Bia Vendedora', link: memorialLink, dueDate: null, amount: null, badge: null }],
      }],
      failures: [], total: 1,
    }
  }

  const api: Record<string, Handler> = {
    ...flow.api,
    'GET /api/v1/me': (r) => json(r, { ...PEOPLE[state.persona], tenantId: 't1' }),
    'GET /api/v1/me/agenda': (r) => json(r, agenda()),
    'GET /api/v1/notifications/': (r) => json(r, { page: { items: mine().map(({ to: _to, ...n }) => n), page: 1, pageSize: 10, total: mine().length }, unread: mine().filter((n) => !n.readAt).length }),
    'POST /api/v1/notifications/*/read': (r) => {
      const id = new URL(r.request().url()).pathname.split('/').at(-2)
      const notice = state.notices.find((n) => n.id === id)
      if (notice) notice.readAt = '2026-12-06T11:10:00Z'
      return r.fulfill({ status: 204 })
    },
    // O aviso leva só número, produto e link (nada de cliente, valor ou custo); o destinatário chega ao memorial.
    [requestKey]: async (r) => {
      const first = !flow.state.requested
      await request(r)
      if (first) state.notices.push({ id: 'n1', to: 'engenharia', type: 'configurator.validation_requested', title: 'Memorial CFG-2026-0001 (Portão sob medida) espera a sua validação.', link: memorialLink, createdAt: '2026-12-06T10:30:00Z', readAt: null })
    },
    // O aviso de volta vai a quem pediu, com o link do orçamento.
    [validateKey]: async (r) => {
      const before = flow.state.memorialStatus
      await validate(r)
      if (before !== 'Validated' && flow.state.memorialStatus === 'Validated') {
        state.notices.push({
          id: 'n2', to: 'vendas', type: 'configurator.memorial_validated', title: flow.state.adjusted ? 'Memorial CFG-2026-0001 validado com ajustes: atualize o item.' : 'Memorial CFG-2026-0001 validado.',
          link: `/app/orcamentos/${QUOTE_ID}`, createdAt: '2026-12-06T11:00:00Z', readAt: null,
        })
      }
    },
  }
  return { api, calls: flow.calls, state, flow: flow.state, twoFactor: flow.twoFactor }
}
