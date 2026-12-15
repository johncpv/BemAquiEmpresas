import type { Route } from '@playwright/test'
import { allModules, json } from './mock-api'

/**
 * Backend em memória do E2E do configurador (CFG-E1): o exemplo fictício "Portão sob medida" (nenhum dado de cliente), do editor ao memorial, ao orçamento e
 * à BOM da OS. As regras reais estão nos testes de integração .NET; aqui só se prova o fluxo da tela, com as respostas no formato do servidor.
 */
type Handler = (r: Route) => Promise<void> | void
type Json = Record<string, unknown>

export const CONFIGURATOR_ID = 'c1'
export const REVISION_ID = 'r1'
export const MEMORIAL_ID = 'm1'
export const QUOTE_ID = 'q1'
export const ORDER_ID = 'of1'

const ACTIONS = ['view', 'create', 'edit', 'approve', 'delete', 'configure']
const NOTICE = 'O cálculo é uma sugestão do sistema e não substitui o projeto nem a conferência de quem responde pela obra.'

/** Itens fictícios do Estoque. */
export const ITEMS = [
  { id: 'it-portao', code: 'PORT-001', name: 'Portão sob medida', unitCode: 'UN', isActive: true },
  { id: 'it-dobradica', code: 'DOB-001', name: 'Dobradiça reforçada', unitCode: 'UN', isActive: true },
  { id: 'it-chapa', code: 'CHP-001', name: 'Chapa de aço', unitCode: 'KG', isActive: true },
]
const item = (id: string) => ITEMS.find((i) => i.id === id)!
const byCode = (code: string) => ITEMS.find((i) => i.code.toLowerCase() === code.toLowerCase())

/** O catálogo de módulos do mock com o Configurador (fora de todos os perfis: só aparece quando o tenant o liberou). */
export function modulesWithConfigurator(options: { configurator?: boolean; actions?: string[]; quoteActions?: string[] } = {}) {
  const base = allModules({ quotes: { actions: options.quoteActions ?? ['view', 'create', 'edit', 'approve', 'delete'] } as never, engineering: { actions: ['view', 'create', 'edit', 'approve', 'delete'] } as never, production: { actions: ['view', 'create', 'edit', 'approve', 'delete'] } as never })
  // Módulo fora de todos os perfis do tenant: oculto no menu (hidden) e, pela rota direta, a tela padrão de não liberado.
  if (options.configurator === false) return [...base, { code: 'configurator', name: 'Configurador de produto', area: 'Fábrica', order: 55, description: 'Transforma as respostas de uma obra em lista de materiais.', released: false, enabled: false, hidden: true, actions: [] }]
  return [...base, { code: 'configurator', name: 'Configurador de produto', area: 'Fábrica', order: 55, description: 'Transforma as respostas de uma obra em lista de materiais.', released: true, enabled: true, actions: options.actions ?? ACTIONS }]
}

export const permissions = (modules: unknown): Handler => (r) => json(r, { permissions: [], isOwner: false, version: '7', modules })

const paged = (items: unknown[]) => ({ items, page: 1, pageSize: 20, total: items.length })
const problem = (r: Route, status: number, code: string, detail: string, extra: Json = {}) => json(r, { status, title: detail, detail, code, ...extra }, status)

/** O código de 2FA de teste do ambiente (o segredo TOTP de teste vale só aqui). */
export const TEST_CODE = '123456'

/** Prova de 2FA recente simulada: a primeira ação protegida é recusada, o passo "Confirme o código" a libera. */
export function twoFactor() {
  const state = { proved: false, steps: 0 }
  const refuse = (r: Route) => problem(r, 403, 'two_factor_required', 'Para continuar, confirme o código da verificação em duas etapas.', { enrolled: true })
  const handler: Handler = (r) => { state.steps++; state.proved = true; return json(r, { accessToken: 'tok-prova', expiresAt: '2030-01-01T00:00:00Z' }) }
  return { state, refuse, handler }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Editor do configurador (CFG-01b, 01c, 02a, 02b, 02e)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

const sampleDefinition = (): Json => ({
  schemaVersion: 1,
  questions: [
    { id: 'q-largura', key: 'largura', label: 'Largura do vão', kind: 'Decimal', unitLabel: 'mm', isRequired: true, min: 500, max: 6000, options: null, defaultValue: '2500', groupName: 'Medidas', answeredBy: 'Sales', isCommercial: false, inSpecification: true, checkOnQuality: false, helpText: null },
    { id: 'q-acabamento', key: 'acabamento', label: 'Acabamento', kind: 'Option', unitLabel: null, isRequired: true, min: null, max: null, options: [{ value: 'galvanizado', label: 'Galvanizado' }, { value: 'pintado', label: 'Pintado' }], defaultValue: 'galvanizado', groupName: 'Acabamento', answeredBy: 'Sales', isCommercial: true, inSpecification: true, checkOnQuality: false, helpText: null },
  ],
  constants: [{ id: 'k-espessura', key: 'espessura', label: 'Espessura da chapa', value: 2, unitLabel: 'mm', notes: null, validationStatus: 'Validated', validatedAt: '2026-12-01T10:00:00Z', validatedBy: 'u1' }],
  variables: [
    { id: 'v-dobradicas', key: 'dobradicas', label: 'Dobradiças por folha', unitLabel: 'un', decimals: 0, inSpecification: false, ruleKind: 'PickByRange', ruleKindVersion: 1, ruleParams: {}, formula: 'BUSCAR(faixas; dobradicas; largura)', phrase: 'da tabela Dobradiças por largura, pela largura do vão', issues: [], resultType: 'Number' },
  ],
  productRule: { id: 'p1', ruleKind: 'FixedItem', ruleKindVersion: 1, ruleParams: { item: 'it-portao' }, formula: 'ITEM("PORT-001")', phrase: 'PORT-001 · Portão sob medida', issues: [], resultType: 'Item' },
  lines: [
    { id: 'l1', groupName: 'Ferragens', item: { ruleKind: 'FixedItem', ruleKindVersion: 1, ruleParams: { item: 'it-dobradica' }, formula: 'ITEM("DOB-001")', phrase: 'DOB-001 · Dobradiça reforçada', issues: [], resultType: 'Item' },
      quantity: { ruleKind: 'Free', ruleKindVersion: null, ruleParams: { formula: 'dobradicas * 2' }, formula: 'dobradicas * 2', phrase: null, issues: [], resultType: 'Number' }, when: { ruleKind: 'Always', ruleKindVersion: 1, ruleParams: {}, formula: 'VERDADEIRO', phrase: 'sempre', issues: [], resultType: 'Logical' }, unitId: null, scrapPct: null, scrapConstantId: null, notes: null, problems: [] },
  ],
  checks: [],
  scenarios: [],
})

const sampleTables = (): Json[] => [{
  id: 't-faixas', version: 1, key: 'faixas', name: 'Dobradiças por largura', kind: 'Range', notes: null,
  columns: [
    { id: 'tc1', key: 'ate', label: 'Até (mm)', kind: 'Number', role: 'Upto', unitLabel: 'mm' },
    { id: 'tc2', key: 'dobradicas', label: 'Dobradiças', kind: 'Number', role: 'Value', unitLabel: null },
  ],
  rows: [['2000', '2'], ['3000', '3'], ['6000', '4']],
}]

const kind = (k: string, name: string, extra: Json = {}) => ({ kind: k, version: 1, name, explanation: `${name}.`, example: 'exemplo', isReadyRule: k !== 'Free', fields: [], ...extra })
const free = kind('Free', 'Fórmula livre', { fields: [{ name: 'formula', label: 'Fórmula', type: 'formula', required: true }] })
const ruleKinds = () => ({
  sites: [
    { site: 'calculation', kinds: [free] },
    { site: 'check', kinds: [free] },
    { site: 'quantity', kinds: [kind('Fixed', 'Quantidade fixa'), free] },
    { site: 'item', kinds: [kind('FixedItem', 'Item fixo'), free] },
    { site: 'product', kinds: [kind('FixedItem', 'Item fixo')] },
    { site: 'condition', kinds: [kind('Always', 'Sempre'), free] },
  ],
})

let seq = 1000
const withIds = (value: unknown): unknown => {
  if (Array.isArray(value)) return value.map(withIds)
  if (value && typeof value === 'object') {
    const out: Json = {}
    for (const [k, v] of Object.entries(value)) out[k] = k === 'id' && (v === null || v === undefined) ? `gen-${seq++}` : withIds(v)
    // Objetos de regra sem a chave "id" (ex.: pergunta e cenário novos sempre a trazem como null): mantém como veio.
    return out
  }
  return value
}

export interface EditorOptions {
  /** A lista de configuradores começa vazia ("Começar por um exemplo") ou já com o exemplo importado. */
  imported?: boolean
  released?: boolean
}

/** Configurador de teste: lista, importação do exemplo, rascunho gravável, simulação com cenários e liberação com 2FA. */
export function editorApi(options: EditorOptions = {}) {
  const tf = twoFactor()
  const calls: { method: string; path: string; body: unknown }[] = []
  const state = {
    imported: options.imported ?? false,
    released: options.released ?? false,
    version: 1,
    definition: sampleDefinition(),
    tables: sampleTables(),
  }
  if (state.released) {
    ;(state.definition.scenarios as unknown[]) = [{ id: 'sc1', name: 'Obra de 2,5 m', notes: null, answers: [{ key: 'largura', value: '2500' }, { key: 'acabamento', value: 'galvanizado' }], expected: [{ itemId: 'it-dobradica', quantity: 4 }] }]
  }
  const log = (r: Route) => calls.push({ method: r.request().method(), path: new URL(r.request().url()).pathname, body: r.request().postData() ? r.request().postDataJSON() : null })
  const questions = () => state.definition.questions as unknown[]
  const view = () => ({
    id: REVISION_ID, configuratorId: CONFIGURATOR_ID, revision: 0, status: state.released ? 'Released' : 'Draft', isReadOnly: state.released, definition: state.definition, tables: state.tables,
    definitionHash: `hash-${state.version}`, releasedAt: state.released ? '2026-12-03T12:00:00Z' : null, releasedByName: state.released ? 'Ana Souza' : null, updatedAt: '2026-12-03T10:00:00Z',
    version: state.version, userNames: { u1: 'Ana Souza' }, items: ITEMS.map(({ id, code, name, isActive }) => ({ id, code, name, isActive })), importOrigin: 'sample',
    health: { questions: questions().length, constants: 1, constantsToValidate: 0, constantsEmpty: 0, tables: 1, emptyValueCells: 0, inactiveItems: 0, variables: (state.definition.variables as unknown[]).length, productDefined: true, lines: 1, ruleErrors: 0, checks: (state.definition.checks as unknown[]).length },
    insights: { usage: [], lines: [] },
  })
  const detail = () => ({
    id: CONFIGURATOR_ID, code: 'PORTAO', name: 'Portão sob medida', description: 'Exemplo fictício para aprender.', responsibilityNotice: NOTICE, isActive: true, version: 1, createdAt: '2026-12-03T09:00:00Z',
    releasedRevisionId: state.released ? REVISION_ID : null, draftRevisionId: state.released ? null : REVISION_ID, canDelete: !state.released,
    revisions: [{ id: REVISION_ID, revision: 0, status: state.released ? 'Released' : 'Draft', createdAt: '2026-12-03T09:00:00Z', releasedAt: state.released ? '2026-12-03T12:00:00Z' : null, releasedByName: state.released ? 'Ana Souza' : null, questionCount: questions().length, constantCount: 1, tableCount: 1 }],
  })
  const summary = () => ({ id: CONFIGURATOR_ID, code: 'PORTAO', name: 'Portão sob medida', isActive: true, releasedRevision: state.released ? 0 : null, releasedAt: state.released ? '2026-12-03T12:00:00Z' : null, draftRevision: state.released ? null : 0, questionCount: questions().length })
  const scenarios = () => (state.definition.scenarios ?? []) as { id: string; expected?: { itemId: string; quantity: number }[] }[]
  const simulation = (scenarioId: string | null) => {
    const expected = scenarioId ? scenarios().find((s) => s.id === scenarioId)?.expected ?? [] : []
    const calculated = [{ sequence: 1, group: 'Ferragens', item: item('it-dobradica'), quantity: 4, scrapPct: 0, pending: 'None', pendingCode: null, reason: null, ruleIds: ['l1'], whyIds: [] }]
    const comparison = expected.length === 0 ? null : {
      status: 'Equal', totalRows: 1, equalRows: 1, differentRows: 0, pendingRows: 0, unidentifiedPending: 0,
      rows: [{ itemId: 'it-dobradica', code: 'DOB-001', name: 'Dobradiça reforçada', isActive: true, expected: expected[0].quantity, calculated: 4, difference: 0, situation: 'Equal' }],
    }
    return {
      configuratorId: CONFIGURATOR_ID, revisionId: REVISION_ID, revision: 0, revisionStatus: state.released ? 'Released' : 'Draft', engineVersion: 1, resultHash: 'res', steps: 12,
      product: { item: item('it-portao'), pending: 'None', reason: null, whyId: null }, specification: [{ key: 'largura', label: 'Largura do vão', value: '2500', unit: 'mm', isCalculation: false, pending: 'None', whyId: null }],
      checks: ((state.definition.checks as { id: string; message: string }[]) ?? []).map((c) => ({ id: c.id, severity: 'Block', state: 'Passed', label: c.message, message: null, whyId: null })),
      lines: calculated, skipped: [], pendings: [], rulesWithError: 0, blocked: false, suggestions: [], why: {}, comparison, ignoredAnswers: 0,
    }
  }

  const base = `/api/v1/configurator/configurators`
  const api: Record<string, Handler> = {
    'GET /api/v1/me/permissions': permissions(modulesWithConfigurator()),
    'GET /api/v1/configurator/rule-kinds': (r) => json(r, ruleKinds()),
    'GET /api/v1/configurator/samples': (r) => json(r, [{ key: 'portao-sob-medida', name: 'Portão sob medida', explanation: 'Um portão com largura, acabamento e dobradiças por faixa.', suggestedCode: 'PORTAO' }]),
    'POST /api/v1/configurator/samples/portao-sob-medida/preview': (r) => {
      log(r)
      return json(r, {
        source: 'sample', sampleKey: 'portao-sob-medida', fileHash: 'abc', formatVersion: 1, engineVersion: 1, configuratorCode: 'PORTAO', configuratorName: 'Portão sob medida', description: 'Exemplo fictício para aprender.',
        suggestedCode: 'PORTAO', codeAvailable: true, counts: { questions: 2, constants: 1, tables: 1, calculations: 1, rules: 1, checks: 0, scenarios: 0 },
        items: [{ code: 'DOB-001', name: 'Dobradiça reforçada', situation: 'Matched', matchedName: 'Dobradiça reforçada', uses: [] }], rulesWithErrors: 0, canImport: true, keyLocked: false, problems: [],
      })
    },
    'GET /api/v1/configurator/configurators': (r) => json(r, paged(state.imported ? [summary()] : [])),
    'POST /api/v1/configurator/configurators/import': (r) => {
      log(r)
      state.imported = true
      return json(r, { configuratorId: CONFIGURATOR_ID, revisionId: REVISION_ID, revision: 0, isSample: true, rulesWithErrors: 0, itemsNotFound: 0, fileHash: 'abc' }, 201)
    },
    [`GET ${base}/${CONFIGURATOR_ID}`]: (r) => json(r, detail()),
    [`GET ${base}/${CONFIGURATOR_ID}/revisions/${REVISION_ID}`]: (r) => json(r, view()),
    [`GET ${base}/${CONFIGURATOR_ID}/history`]: (r) => json(r, { items: [], page: 1, pageSize: 20, total: 0 }),
    [`PUT ${base}/${CONFIGURATOR_ID}/revisions/${REVISION_ID}`]: (r) => {
      log(r)
      const body = r.request().postDataJSON() as { definition: Json; tables: Json[] }
      state.definition = withIds(body.definition) as Json
      state.tables = withIds(body.tables) as Json[]
      state.version++
      return json(r, view())
    },
    [`GET ${base}/${CONFIGURATOR_ID}/revisions/${REVISION_ID}/release-preview`]: (r) => json(r, {
      revision: 0, questions: questions().length, constantsToValidate: 0, constantsEmpty: 0, inactiveItems: 0, canRelease: true, problems: [], responsibilityNotice: NOTICE, findings: [], warnings: [],
    }),
    [`POST ${base}/${CONFIGURATOR_ID}/revisions/${REVISION_ID}/release`]: (r) => {
      log(r)
      if (!tf.state.proved) return tf.refuse(r)
      state.released = true
      state.version++
      return json(r, view())
    },
    [`POST ${base}/${CONFIGURATOR_ID}/revisions/${REVISION_ID}/simulate`]: (r) => {
      log(r)
      const body = r.request().postDataJSON() as { scenarioId?: string | null }
      return json(r, simulation(body.scenarioId ?? null))
    },
    'POST /api/v1/configurator/items/resolve': (r) => {
      const body = r.request().postDataJSON() as { codes: string[] }
      return json(r, body.codes.map(byCode).filter(Boolean))
    },
    'GET /api/v1/configurator/items': (r) => json(r, ITEMS.map(({ id, code, name, unitCode }) => ({ id, code, name, unitCode }))),
    'POST /api/v1/me/2fa/step-up': (r) => { log(r); return tf.handler(r) },
  }
  return { api, calls, state, twoFactor: tf }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Orçamento, memorial e BOM (CFG-03a, 03b, 03d, 04a)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

export interface FlowOptions {
  /** Já tem o item aplicado (Sugestão a validar) em vez de um orçamento sem item. */
  applied?: boolean
  /** O vendedor vê a lista de materiais (permissão de custo). */
  seeCost?: boolean
  /** O módulo está desligado no tenant: nenhum elemento do configurador. */
  moduleOff?: boolean
}

const QUESTIONS = [
  { key: 'largura', label: 'Largura do vão', kind: 'Decimal', unit: 'mm', required: true, min: 500, max: 6000, options: [], defaultValue: '2500', group: 'Medidas', answeredByEngineering: false, helpText: null },
  { key: 'acabamento', label: 'Acabamento', kind: 'Option', unit: null, required: true, min: null, max: null, options: [{ value: 'galvanizado', label: 'Galvanizado' }, { value: 'pintado', label: 'Pintado' }], defaultValue: 'galvanizado', group: 'Acabamento', answeredByEngineering: false, helpText: null },
  { key: 'fixacao', label: 'Tipo de fixação', kind: 'Text', unit: null, required: false, min: null, max: null, options: [{ value: 'parede', label: 'Parede' }, { value: 'coluna', label: 'Coluna' }], defaultValue: null, group: 'Obra', answeredByEngineering: true, helpText: null },
]

const spec = (estimated: boolean) => [
  { label: 'Largura do vão', value: '2500', unit: 'mm', estimated: false },
  { label: 'Acabamento', value: 'Galvanizado', unit: null, estimated: false },
  { label: 'Tipo de fixação', value: 'Parede', unit: null, estimated, },
]

/** Orçamento ORC-2026-0001 com o configurador "Portão sob medida", o memorial CFG-2026-0001 e a OS que nasce da aprovação. */
export function flowApi(options: FlowOptions = {}) {
  const tf = twoFactor()
  const calls: { method: string; path: string; body: unknown }[] = []
  const log = (r: Route) => calls.push({ method: r.request().method(), path: new URL(r.request().url()).pathname, body: r.request().postData() ? r.request().postDataJSON() : null })
  const state = {
    quoteStatus: 'Draft' as 'Draft' | 'Sent' | 'Approved',
    version: 3,
    applied: options.applied ?? false,
    memorialStatus: 'Suggested' as 'Suggested' | 'Validated',
    requested: false,
    adjusted: false,
    changedAfterApply: false,
    itemUpdated: false,
    approved: false,
    bom: null as null | 'Draft' | 'Released',
    bomFromMemorial: false,
    sentCount: 0,
    calculations: 0,
  }

  const lines = () => [
    { id: 'ml1', sequence: 1, group: 'Ferragens', item: item('it-dobradica'), quantity: state.adjusted ? 6 : 4, scrapPct: 0, source: 'Rule', pending: 'None', pendingReason: null, isAdjusted: state.adjusted,
      overrideReason: state.adjusted ? 'Medido no local: folha mais pesada' : null, originalItem: state.adjusted ? item('it-dobradica') : null, originalQuantity: state.adjusted ? 4 : null, originalPending: 'None', isRemoved: false, whyIds: [] },
    { id: 'ml2', sequence: 2, group: 'Estrutura', item: item('it-chapa'), quantity: 18.5, scrapPct: 5, source: 'Rule', pending: 'None', pendingReason: null, isAdjusted: false, overrideReason: null, originalItem: null, originalQuantity: null, originalPending: 'None', isRemoved: false, whyIds: [] },
  ]
  const memorial = () => ({
    id: MEMORIAL_ID, rootId: 'root1', number: 'CFG-2026-0001', revision: 0, status: state.memorialStatus, isCurrent: true, version: 1 + (state.adjusted ? 1 : 0) + (state.memorialStatus === 'Validated' ? 1 : 0),
    configuratorId: CONFIGURATOR_ID, configuratorCode: 'PORTAO', configuratorName: 'Portão sob medida', configuratorRevisionId: REVISION_ID, configuratorRevision: 0, rulesOutdated: false, engineVersion: 1, origin: 'Quote',
    quoteItemId: 'i1', projectId: null, projectItemId: null,
    answers: [
      { key: 'largura', label: 'Largura do vão', value: '2500', raw: '2500', unit: 'mm', estimated: false, answeredBy: 'Sales' },
      { key: 'acabamento', label: 'Acabamento', value: 'Galvanizado', raw: 'galvanizado', unit: null, estimated: false, answeredBy: 'Sales' },
    ],
    estimatedKeys: [], product: { item: item('it-portao'), pending: 'None', reason: null, definedByEngineering: false, definedReason: null, whyId: null },
    specification: [{ key: 'largura', label: 'Largura do vão', value: '2500', unit: 'mm', isCalculation: false, pending: 'None', estimated: false, whyId: null }],
    values: null, checks: [], lines: lines(), notes: [], issues: [], why: {}, usesUnvalidated: false, unvalidatedConstants: null, hasPending: false, blocked: false, lineCount: 2,
    adjustmentCount: state.adjusted ? 1 : 0, resultHash: 'rh', validatedHash: state.memorialStatus === 'Validated' ? 'vh' : null, calculatedAt: '2026-12-03T10:00:00Z', calculatedByName: 'Bia Vendedora',
    validationRequestedAt: state.requested ? '2026-12-03T10:30:00Z' : null, validationRequestedByName: state.requested ? 'Bia Vendedora' : null,
    validatedAt: state.memorialStatus === 'Validated' ? '2026-12-03T11:00:00Z' : null, validatedByName: state.memorialStatus === 'Validated' ? 'Ana Souza' : null, validationNotes: null,
    responsibleRegister: 'CREA 000000', cancelledAt: null, cancelReason: null, canSeeExplanation: true, questions: null,
  })
  const row = () => ({
    id: MEMORIAL_ID, rootId: 'root1', number: 'CFG-2026-0001', revision: 0, status: state.memorialStatus, configuratorName: 'Portão sob medida', productCode: 'PORT-001', productName: 'Portão sob medida',
    origin: 'Quote', quoteItemId: 'i1', calculatedByName: 'Bia Vendedora', calculatedAt: '2026-12-03T10:00:00Z', validationRequestedAt: state.requested ? '2026-12-03T10:30:00Z' : null,
    validationRequestedByName: state.requested ? 'Bia Vendedora' : null, validatedAt: state.memorialStatus === 'Validated' ? '2026-12-03T11:00:00Z' : null,
    validatedByName: state.memorialStatus === 'Validated' ? 'Ana Souza' : null, hasPending: false, usesUnvalidated: false, rulesOutdated: false, blocked: false,
  })

  const configurationState = () => (state.memorialStatus === 'Validated' && !state.changedAfterApply ? 'Validated' : 'Suggested')
  const itemConfiguration = () => ({
    configuratorId: CONFIGURATOR_ID, number: 'CFG-2026-0001', appliedRevision: 0, state: configurationState(), validatedByName: configurationState() === 'Validated' ? 'Ana Souza' : null,
    validationRequested: state.requested && configurationState() !== 'Validated', estimatedCount: 1, specification: spec(configurationState() !== 'Validated'), productOverridden: false,
    changed: state.changedAfterApply, changedAt: state.changedAfterApply ? '2026-12-03T11:05:00Z' : null, blocked: false, hasPending: false,
  })
  const quote = () => ({
    id: QUOTE_ID, number: 'ORC-2026-0001', revision: 0, status: state.quoteStatus, isCurrent: true, partyId: 'c1', partyName: 'Aurora Serralheria', contactId: null, siteAddressId: null, deliveryDays: 30, notes: null,
    pricingMode: 'Markup', sentAt: state.quoteStatus === 'Draft' ? null : '2026-12-03T12:00:00Z', createdAt: '2026-12-03T09:00:00Z', validUntil: '2026-12-18', lostReason: null, lostDetail: null, copiedFromNumber: null, parentQuoteId: null,
    items: state.applied ? [{
      id: 'i1', sequence: 1, kind: 'Equipment', itemId: 'it-portao', itemName: 'Portão sob medida', description: 'Portão sob medida: largura 2500 mm, galvanizado', quantity: 1, unitPrice: 1850, priceOverridden: false, total: 1850,
      unitCode: 'UN', configuration: options.moduleOff ? { ...itemConfiguration(), state: 'ModuleOff' } : itemConfiguration(),
    }] : [],
    totalPrice: state.applied ? 1850 : 0, version: state.version,
  })
  const result = (materials: boolean) => ({
    configuratorId: CONFIGURATOR_ID, productItemId: 'it-portao', productCode: 'PORT-001', productName: 'Portão sob medida', dependsOnEngineering: false, blocked: false, hasPending: false, problems: [],
    specification: spec(true), estimatedCount: 1, description: 'Portão sob medida: largura 2500 mm, galvanizado', suggestedUnitPrice: 1850, priceMessage: null,
    materialCount: materials ? 2 : null,
    materials: materials ? [
      { itemId: 'it-dobradica', code: 'DOB-001', name: 'Dobradiça reforçada', unitCode: 'UN', quantity: 4, unitCost: 25, total: 100, noCost: false },
      { itemId: 'it-chapa', code: 'CHP-001', name: 'Chapa de aço', unitCode: 'KG', quantity: 18.5, unitCost: 12, total: 222, noCost: false },
    ] : null,
    unitCost: materials ? 322 : null, marginPct: materials ? 42 : null, anyNoCost: false,
  })

  // OS e BOM (CFG-04a)
  const order = {
    id: ORDER_ID, number: 'OS-2026-00041', status: 'InProgress', projectId: 'p1', projectNumber: 'PRJ-2026-0003', projectName: 'Aurora Serralheria', partyId: 'cli1', partyName: 'Aurora Serralheria',
    promisedDate: '2026-12-20', projectItemId: 'pi1', itemDescription: 'Portão sob medida', productId: 'it-portao', productCode: 'PORT-001', productName: 'Portão sob medida', quantity: 1, priority: 0, routingTemplateId: 'rt1',
    routingTemplateName: 'Portão', steps: [{ id: 's1', sequence: 1, code: 'P', name: 'Projeto', workCenterId: 'c1', workCenterName: 'Engenharia', line: 'Linha 1', standardHours: 2, status: 'Ready', isQualityStep: false, requiresApproval: false, checklist: [], appliedHours: 0, awaitingApproval: false, selfApproved: false }],
    totalStandardHours: 2, currentStepIndex: 0, started: true, delayDays: null, cancelReason: null, cancelledAt: null, createdAt: '2026-12-03T12:00:00Z', version: 2,
  }
  const header = { id: ORDER_ID, number: 'OS-2026-00041', status: 'InProgress', projectId: 'p1', productId: 'it-portao', productCode: 'PORT-001', productName: 'Portão sob medida', quantity: 1, closed: false, currentStepCode: 'P', currentStepName: 'Projeto', currentStepSequence: 1 }
  const units = [{ unitId: 'un', code: 'UN', isStockUnit: true, toStock: 1 }]
  const bomLine = (id: string, sequence: number, it: ReturnType<typeof item>, quantity: number, override: boolean) => ({
    id, sequence, itemId: it.id, itemCode: it.code, itemName: it.name, itemType: 'RawMaterial', itemActive: true, quantity, unitId: 'un', unitCode: it.unitCode, scrapPct: 0, notes: null,
    requiredQuantity: quantity, stockUnitId: 'un', stockUnitCode: it.unitCode, onHand: null, reserved: null, available: null, shortage: null, estimatedCost: null, units, fromConfigurationOverride: override,
  })
  const bom = () => ({
    id: 'b1', productionOrderId: ORDER_ID, revision: 0, status: state.bom, releasedAt: state.bom === 'Released' ? '2026-12-03T14:00:00Z' : null, releasedBy: null, releasedByName: state.bom === 'Released' ? 'Ana Souza' : null,
    copiedFromBomId: null, copiedFromOrderNumber: null, copiedFromRevision: null, lines: [bomLine('bl1', 1, item('it-dobradica'), 6, true), bomLine('bl2', 2, item('it-chapa'), 18.5, false)],
    shortageCount: 0, stockConnected: false, estimatedCost: null, version: 1, createdAt: '2026-12-03T13:00:00Z', copiedFromConfigurationId: MEMORIAL_ID,
    configuration: { configurationId: MEMORIAL_ID, number: 'CFG-2026-0001', revision: 0, validatedByName: 'Ana Souza', validatedAt: '2026-12-03T11:00:00Z' }, configurationExcluded: [],
  })
  const offer = () => ({
    configurationId: MEMORIAL_ID, rootId: 'root1', number: 'CFG-2026-0001', revision: 0, validatedHash: 'vh', validatedByName: 'Ana Souza', validatedAt: '2026-12-03T11:00:00Z', productItemId: 'it-portao', productCode: 'PORT-001',
    productName: 'Portão sob medida', productMismatch: false, commercialChanged: false, lineCount: 2, overLimit: false, maxLines: 200, excluded: [],
  })
  const bomView = () => ({
    order: header, released: state.bom === 'Released' ? bom() : null, draft: state.bom === 'Draft' ? bom() : null,
    revisions: state.bom ? [{ id: 'b1', revision: 0, status: state.bom, lineCount: 2, createdAt: '2026-12-03T13:00:00Z', releasedAt: state.bom === 'Released' ? '2026-12-03T14:00:00Z' : null, releasedByName: null }] : [],
    configuration: options.moduleOff ? null : offer(),
  })

  const api: Record<string, Handler> = {
    'GET /api/v1/me/permissions': permissions(modulesWithConfigurator({ configurator: !options.moduleOff, quoteActions: ['view', 'create', 'edit', 'approve', 'delete', ...(options.seeCost ? ['view_cost'] : [])] })),
    // Orçamento
    [`GET /api/v1/quotes/${QUOTE_ID}`]: (r) => json(r, quote()),
    [`GET /api/v1/quotes/${QUOTE_ID}/costs`]: (r) => json(r, { quoteId: QUOTE_ID, pricingMode: 'Markup', defaultPct: 40, totalCost: 322, totalPrice: 1850, marginPct: 42, items: [], staleLaborCosts: false }),
    [`GET /api/v1/quotes/${QUOTE_ID}/conditions`]: (r) => json(r, { milestones: [], percentSum: 100, warning: null, validUntil: '2026-12-18', defaultPaymentTermId: null, version: state.version }),
    [`GET /api/v1/quotes/${QUOTE_ID}/revisions`]: (r) => json(r, []),
    [`GET /api/v1/quotes/${QUOTE_ID}/contract`]: (r) => json(r, state.approved ? { contractId: 'k1', contractNumber: 'CTR-2026-0001', projectId: 'p1', projectNumber: 'PRJ-2026-0003' } : { contractId: null }),
    'GET /api/v1/quotes/lookups/customers/c1/contacts': (r) => json(r, []),
    'GET /api/v1/quotes/lookups/customers/c1/addresses': (r) => json(r, []),
    'GET /api/v1/quotes/configurators': (r) => json(r, options.moduleOff ? [] : [{ id: CONFIGURATOR_ID, code: 'PORTAO', name: 'Portão sob medida' }]),
    [`GET /api/v1/quotes/configurators/${CONFIGURATOR_ID}`]: (r) => json(r, { id: CONFIGURATOR_ID, code: 'PORTAO', name: 'Portão sob medida', revision: 0, questions: QUESTIONS }),
    [`POST /api/v1/quotes/${QUOTE_ID}/configuration/calculate`]: (r) => {
      log(r)
      state.calculations++
      return json(r, result(!!options.seeCost))
    },
    [`POST /api/v1/quotes/${QUOTE_ID}/configuration/apply`]: (r) => {
      log(r)
      state.applied = true
      state.version++
      return json(r, quote(), 201)
    },
    [`POST /api/v1/quotes/${QUOTE_ID}/items/i1/configuration/request-validation`]: (r) => { log(r); state.requested = true; return json(r, itemConfiguration()) },
    [`GET /api/v1/quotes/${QUOTE_ID}/items/i1/configuration/update-preview`]: (r) => json(r, {
      beforeDescription: 'Portão sob medida: largura 2500 mm, galvanizado', beforeUnitPrice: 1850, beforeProductName: 'Portão sob medida', after: { ...result(!!options.seeCost), description: 'Portão sob medida: largura 2500 mm, galvanizado (dobradiças ajustadas)' }, priceKept: false, beforeMaterials: null,
    }),
    [`POST /api/v1/quotes/${QUOTE_ID}/items/i1/configuration/update`]: (r) => { log(r); state.changedAfterApply = false; state.itemUpdated = true; state.version++; return json(r, quote()) },
    [`GET /api/v1/quotes/${QUOTE_ID}/send-draft`]: (r) => json(r, { to: 'compras@aurora.com.br', subject: 'Orçamento ORC-2026-0001 rev. 0', message: 'Olá,\n\nSegue o orçamento.', customerEmails: ['compras@aurora.com.br'], configurationNotice: null }),
    [`POST /api/v1/quotes/${QUOTE_ID}/email`]: (r) => {
      log(r)
      if (state.applied && configurationState() !== 'Validated' && !options.moduleOff) {
        return problem(r, 409, 'configuration_not_validated', 'O item 1 tem memorial ainda não validado pela Engenharia.', { items: [{ sequence: 1, itemId: 'i1', reason: 'not_validated' }] })
      }
      state.quoteStatus = 'Sent'
      state.sentCount++
      state.version++
      return json(r, { generated: [], uploaded: [], dispatches: [], companyComplete: true })
    },
    [`GET /api/v1/quotes/${QUOTE_ID}/documents`]: (r) => json(r, { generated: [], uploaded: [], dispatches: [], companyComplete: true }),
    [`GET /api/v1/quotes/${QUOTE_ID}/approval`]: (r) => json(r, {
      preconditions: [{ ok: true, text: 'Só a revisão mais recente pode ser aprovada.', fixTab: 'revisoes' }, { ok: true, text: 'Defina ao menos um marco de pagamento.', fixTab: 'condicoes' }],
      totalValue: 1850, items: 1, deliveryDays: 30, milestones: [{ description: 'Sinal', percent: 100, amount: 1850, when: 'na assinatura do contrato' }],
      revenueAccounts: [{ id: 'a11', label: '1.1 Venda de equipamentos' }], suggestedRevenueAccountId: 'a11', projectName: 'Aurora Serralheria: Portão sob medida', createsProject: true,
    }),
    [`POST /api/v1/quotes/${QUOTE_ID}/approve`]: (r) => {
      log(r)
      state.quoteStatus = 'Approved'
      state.approved = true
      return json(r, { contractId: 'k1', contractNumber: 'CTR-2026-0001', projectId: 'p1', projectNumber: 'PRJ-2026-0003' }, 201)
    },
    // Memorial
    'GET /api/v1/configurator/configurations': (r) => {
      const url = new URL(r.request().url())
      const only = url.searchParams.get('requested') === 'true'
      const tab = url.searchParams.get('tab')
      const visible = state.applied && (tab === 'Validated' ? state.memorialStatus === 'Validated' : state.memorialStatus === 'Suggested') && (!only || state.requested)
      return json(r, paged(visible ? [row()] : []))
    },
    [`GET /api/v1/configurator/configurations/${MEMORIAL_ID}`]: (r) => json(r, memorial()),
    [`GET /api/v1/configurator/configurations/${MEMORIAL_ID}/history`]: (r) => json(r, []),
    [`POST /api/v1/configurator/configurations/${MEMORIAL_ID}/lines`]: (r) => { log(r); state.adjusted = true; return json(r, memorial()) },
    [`GET /api/v1/configurator/configurations/${MEMORIAL_ID}/validation-preview`]: (r) => json(r, {
      version: memorial().version, canValidate: true, issues: [], adjustments: state.adjusted ? ['Dobradiça reforçada: calculado 4, ajustado 6 (Medido no local: folha mais pesada)'] : [], estimatedLabels: [], alerts: [],
      lineCount: 2, bomMaxLines: 200, responsibleRegister: 'CREA 000000', responsibilityNotice: NOTICE, declaration: 'Conferi a lista de materiais e respondo por ela.',
    }),
    [`POST /api/v1/configurator/configurations/${MEMORIAL_ID}/validate`]: (r) => {
      log(r)
      if (!tf.state.proved) return tf.refuse(r)
      state.memorialStatus = 'Validated'
      state.changedAfterApply = state.applied
      return json(r, memorial())
    },
    'GET /api/v1/configurator/items': (r) => json(r, ITEMS.map(({ id, code, name, unitCode }) => ({ id, code, name, unitCode }))),
    'POST /api/v1/me/2fa/step-up': (r) => { log(r); return tf.handler(r) },
    // OS e BOM
    [`GET /api/v1/production/production-orders/${ORDER_ID}`]: (r) => json(r, order),
    [`GET /api/v1/attachments/ProductionOrder/${ORDER_ID}`]: (r) => json(r, []),
    [`GET /api/v1/production/production-orders/${ORDER_ID}/labor-entries`]: (r) => json(r, { orderId: ORDER_ID, orderNumber: 'OS-2026-00041', entries: [], totalHours: 0, awaitingApprovalStepId: null, awaitingApprovalStepName: null, version: 2 }),
    [`GET /api/v1/engineering/boms/orders/${ORDER_ID}`]: (r) => json(r, bomView()),
    'POST /api/v1/engineering/boms': (r) => {
      log(r)
      state.bom = 'Draft'
      state.bomFromMemorial = (r.request().postDataJSON() as { copyFromConfigurationId?: string }).copyFromConfigurationId === MEMORIAL_ID
      return json(r, bom(), 201)
    },
    'GET /api/v1/engineering/boms/b1/release-preview': (r) => json(r, {
      bomId: 'b1', revision: 0, isRevision: false, previousRevision: null, empty: false, stockConnected: false, reservationsConnected: false, shortageCount: 0, inactiveCount: 0, lines: [],
    }),
    'POST /api/v1/engineering/boms/b1/release': (r) => { log(r); state.bom = 'Released'; return json(r, bom()) },
  }
  return { api, calls, state, twoFactor: tf }
}
