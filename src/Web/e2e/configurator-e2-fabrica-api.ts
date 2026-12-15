import type { Route } from '@playwright/test'
import { ITEMS, MEMORIAL_ID, modulesWithConfigurator, ORDER_ID, permissions } from './configurator-api'
import { json } from './mock-api'

/**
 * Backend em memória do E2E da Entrega 2 do configurador, na Fábrica (CFG-E2 CA 2): revisão do memorial depois da visita técnica (CFG-04b), OS de item com
 * "Conforme contrato" e roteiro pelo memorial (CFG-04c, CFG-06), item Fabricado e OS do conjunto (CFG-05a, CFG-05b Parte B). Exemplo fictício "Portão sob
 * medida" (PORT-001, DOB-001, CHP-001, OS-2026-00041); nenhum dado de cliente. As regras reais estão nos testes de integração .NET; aqui só se prova o fluxo
 * da tela, com as respostas no formato do servidor.
 */
type Handler = (r: Route) => Promise<void> | void
type Json = Record<string, unknown>

export const PROJECT_ID = 'p1'
export const PROJECT_ITEM_ID = 'pi1'
export const CONTRACT_ID = 'k1'
/** A revisão 1 do memorial, criada pela revisão depois da visita técnica. */
export const REVISED_ID = 'm2'
/** A OS do conjunto gerada na Parte B da CFG-05b. */
export const COMPONENT_ORDER_ID = 'of2'

const NUMBER = 'CFG-2026-0001'
const ROOT_ID = 'root1'
const NOTICE = 'O cálculo é uma sugestão do sistema e não substitui o projeto nem a conferência de quem responde pela obra.'
const item = (id: string) => ITEMS.find((i) => i.id === id)!
/** Componente fictício que passa a Fabricado (CFG-05a): a folha do portão é feita na própria fábrica. */
const LEAF = { id: 'it-folha', code: 'FOL-001', name: 'Folha do portão', unitCode: 'UN', isActive: true }

const paged = (items: unknown[], pageSize = 20) => ({ items, page: 1, pageSize, total: items.length })
const calls = () => {
  const list: { method: string; path: string; body: unknown }[] = []
  const log = (r: Route) => list.push({ method: r.request().method(), path: new URL(r.request().url()).pathname, body: r.request().postData() ? r.request().postDataJSON() : null })
  return { list, log }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Projeto, contrato e a página da OS (comuns aos três cenários)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

const project = (extra: Json = {}) => ({
  id: PROJECT_ID, number: 'PRJ-2026-0003', name: 'Aurora Serralheria: Portão sob medida', status: 'Planned', partyId: 'cli1', partyName: 'Aurora Serralheria', contractId: CONTRACT_ID,
  contractNumber: 'CTR-2026-0001', siteAddressId: null, siteAddress: null, promisedDate: '2026-12-20', forecastDate: null, priority: null, managerUserId: 'u1', managerName: 'Ana Souza',
  createdAt: '2026-12-03T12:00:00Z', items: [{ id: PROJECT_ITEM_ID, sequence: 1, description: 'Portão sob medida', quantity: 1, itemId: 'it-portao', quoteItemId: 'i1' }], version: 1,
  fabricatedOn: null, deliveredOn: null, deliveredManually: false, hasFabricationMilestone: true, contractStatus: 'Active', isOnboarding: false, fabricationOrders: 0, openFabricationOrders: 0,
  ...extra,
})

/** O memorial vendido no snapshot do contrato: rev. 0, largura 2500 mm. */
const contract = () => ({
  id: CONTRACT_ID, number: 'CTR-2026-0001', status: 'Active', partyId: 'cli1', partyName: 'Aurora Serralheria', partyDocument: null, totalValue: 1850, signedAt: '2026-12-03T12:00:00Z',
  revenueAccountId: null, revenueAccount: null, quoteId: 'q1', quoteNumber: 'ORC-2026-0001', quoteRevision: 0, projectId: PROJECT_ID, projectNumber: 'PRJ-2026-0003',
  projectName: 'Aurora Serralheria: Portão sob medida', createdAt: '2026-12-03T12:00:00Z', milestones: [], receivables: 0, version: 1,
  snapshot: {
    schema: '1', quoteNumber: 'ORC-2026-0001', quoteRevision: 0, party: { id: 'cli1', name: 'Aurora Serralheria' }, deliveryDays: 30, notes: null, pricingMode: 'Markup', milestones: [], totalPrice: 1850,
    totalCost: null, marginPct: null,
    items: [{
      sequence: 1, kind: 'Equipment', itemId: 'it-portao', description: 'Portão sob medida: largura 2500 mm, galvanizado', quantity: 1, unitPrice: 1850, total: 1850, unitCost: null, costs: null,
      configuration: {
        rootId: ROOT_ID, number: NUMBER, revision: 0, configuratorRevision: 0, resultHash: 'rh0', validatedHash: 'vh0', validated: true, validatedByName: 'Ana Souza', validatedAt: '2026-12-03T11:00:00Z',
        professionalRegister: 'CREA 000000', responsibilityNotice: NOTICE, specification: [{ label: 'Largura do vão', value: '2500', unit: 'mm' }, { label: 'Acabamento', value: 'Galvanizado', unit: null }],
      },
    }],
  },
})

const projectPage = (getProject: () => Json): Record<string, Handler> => ({
  [`GET /api/v1/projects/${PROJECT_ID}`]: (r) => json(r, getProject()),
  [`GET /api/v1/projects/${PROJECT_ID}/financial`]: (r) => json(r, { receivables: [], payables: [], received: 0, toReceive: 1850, paid: 0, toPay: 0 }),
  [`GET /api/v1/contracts/${CONTRACT_ID}`]: (r) => json(r, contract()),
  [`GET /api/v1/attachments/Project/${PROJECT_ID}`]: (r) => json(r, []),
  [`GET /api/v1/attachments/Contract/${CONTRACT_ID}`]: (r) => json(r, []),
  'GET /api/v1/quotes/lookups/customers/cli1/addresses': (r) => json(r, []),
})

const center = { id: 'wc1', name: 'Serralheria', line: 'Linha 1', shifts: [], hoursPerDay: 8, calendarId: 'cal', isActive: true, createdAt: '2026-12-01T12:00:00Z' }
type Step = { id: string; sequence: number; code: string; name: string; standardHours: number; isQualityStep?: boolean; checklist?: string[]; contractChecks?: Json[] | null }
const step = (s: Step, ready: boolean) => ({
  workCenterId: center.id, workCenterName: center.name, line: center.line, status: ready ? 'Ready' : 'Waiting', isQualityStep: false, requiresApproval: false, checklist: [], appliedHours: 0,
  awaitingApproval: false, selfApproved: false, contractChecks: null, ...s,
})

/** OS de fabricação no formato de FabricationOrderDetail. */
export function fabricationOrder(o: { id: string; number: string; steps: Step[]; started?: boolean; quantity?: number; product?: typeof LEAF; extra?: Json }) {
  const product = o.product ?? item('it-portao')
  const started = o.started ?? false
  return {
    id: o.id, number: o.number, status: started ? 'InProgress' : 'Open', projectId: PROJECT_ID, projectNumber: 'PRJ-2026-0003', projectName: 'Aurora Serralheria', partyId: 'cli1',
    partyName: 'Aurora Serralheria', promisedDate: '2026-12-20', projectItemId: PROJECT_ITEM_ID, itemDescription: product.name, productId: product.id, productCode: product.code,
    productName: product.name, quantity: o.quantity ?? 1, priority: 0, routingTemplateId: 'rt1', routingTemplateName: 'Portão', steps: o.steps.map((s, i) => step(s, i === 0)),
    totalStandardHours: o.steps.reduce((t, s) => t + s.standardHours, 0), currentStepIndex: 0, started, delayDays: null, cancelReason: null, cancelledAt: null, createdAt: '2026-12-04T12:00:00Z',
    version: 2, qualityAttempt: 1, selfInspection: false, readyToComplete: false, openNonConformities: 0, completedAt: null, completedByName: null, completionBlocker: null,
    completionReversedAt: null, completionReversedByName: null, completionReversalReason: null, contract: null, parentOrderId: null, parentOrderNumber: null, ...o.extra,
  }
}

const noRouting = { applied: false, label: null, removed: [], changed: [], warnings: [], canApply: false, preview: null }
const noComponents = (orderId: string) => ({ orderId, parentOrderId: null, parentOrderNumber: null, bomReleased: false, fabricatedLines: 0, orders: [], openOrders: 0, depth: 0 })
const material = (orderId: string) => ({ productionOrderId: orderId, bomReleased: false, bomRevision: null, bomReleasedAt: null, reconciling: false, orderClosed: false, totalShortage: 0, totalOverIssued: 0, lines: [] })

/** Todas as GETs que a página da OS de fabricação faz ao abrir (sem elas o "{}" genérico derruba o bloco "OS dos conjuntos" ou a aba). */
function orderPage(id: string, get: {
  order: () => Json; bom: () => Json; routing?: () => Json; components?: () => Json
}): Record<string, Handler> {
  const base = `/api/v1/production/production-orders/${id}`
  return {
    [`GET ${base}`]: (r) => json(r, get.order()),
    [`GET ${base}/memorial-routing`]: (r) => json(r, get.routing ? get.routing() : noRouting),
    [`GET ${base}/component-orders`]: (r) => json(r, get.components ? get.components() : noComponents(id)),
    [`GET ${base}/history`]: (r) => json(r, paged([])),
    [`GET ${base}/labor-entries`]: (r) => json(r, { orderId: id, orderNumber: '', entries: [], totalHours: 0, awaitingApprovalStepId: null, awaitingApprovalStepName: null, version: 2 }),
    [`GET /api/v1/attachments/ProductionOrder/${id}`]: (r) => json(r, []),
    [`GET /api/v1/inventory/production-orders/${id}/reservations`]: (r) => json(r, material(id)),
    [`GET /api/v1/engineering/boms/orders/${id}`]: (r) => json(r, get.bom()),
  }
}

const shared: Record<string, Handler> = {
  'GET /api/v1/me/permissions': permissions(modulesWithConfigurator()),
  'GET /api/v1/production/work-centers': (r) => json(r, paged([center], 100)),
  'GET /api/v1/production/schedule/orders': (r) => json(r, []),
}

const units = [{ unitId: 'un', code: 'UN', isStockUnit: true, toStock: 1 }]
const bomLine = (id: string, sequence: number, it: { id: string; code: string; name: string; unitCode: string }, quantity: number, extra: Json = {}) => ({
  id, sequence, itemId: it.id, itemCode: it.code, itemName: it.name, itemType: 'RawMaterial', itemActive: true, quantity, unitId: 'un', unitCode: it.unitCode, scrapPct: 0, notes: null,
  requiredQuantity: quantity, stockUnitId: 'un', stockUnitCode: it.unitCode, onHand: null, reserved: null, available: null, shortage: null, estimatedCost: null, units, fromConfigurationOverride: false,
  ...extra,
})
const bomHeader = (id: string, number: string, product: { id: string; code: string; name: string }, extra: Json = {}) => ({
  id, number, status: 'InProgress', projectId: PROJECT_ID, productId: product.id, productCode: product.code, productName: product.name, quantity: 1, closed: false,
  currentStepCode: 'C', currentStepName: 'Corte', currentStepSequence: 1, projectItemId: PROJECT_ITEM_ID, ...extra,
})

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Cenário 1: revisão do memorial depois da visita técnica (CFG-04b)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

const QUESTIONS = [
  { id: 'q-largura', key: 'largura', label: 'Largura do vão', kind: 'Decimal', unitLabel: 'mm', isRequired: true, min: 500, max: 6000, options: null, defaultValue: '2500', groupName: 'Medidas', answeredBy: 'Sales', isCommercial: true, inSpecification: true, checkOnQuality: true, helpText: null },
  { id: 'q-acabamento', key: 'acabamento', label: 'Acabamento', kind: 'Option', unitLabel: null, isRequired: true, min: null, max: null, options: [{ value: 'galvanizado', label: 'Galvanizado' }, { value: 'pintado', label: 'Pintado' }], defaultValue: 'galvanizado', groupName: 'Acabamento', answeredBy: 'Sales', isCommercial: true, inSpecification: true, checkOnQuality: true, helpText: null },
  { id: 'q-fixacao', key: 'fixacao', label: 'Tipo de fixação', kind: 'Option', unitLabel: null, isRequired: false, min: null, max: null, options: [{ value: 'parede', label: 'Parede' }, { value: 'coluna', label: 'Coluna' }], defaultValue: 'parede', groupName: 'Obra', answeredBy: 'Engineering', isCommercial: false, inSpecification: false, checkOnQuality: false, helpText: null },
]

/** Revisão depois da visita: o Projeto 360 revisa, a Engenharia recalcula com as medidas, valida (com o aviso de aditivo) e a BOM em rascunho é atualizada. */
export function revisionApi() {
  const { list, log } = calls()
  const state = { revised: false, recalculated: false, validated: false, bomFrom: 0, contractTouched: false }

  const view = (id: string) => {
    const rev = id === REVISED_ID ? 1 : 0
    const measured = rev === 1 && state.recalculated
    const status = rev === 0 ? (state.validated ? 'Superseded' : 'Validated') : state.validated ? 'Validated' : 'Suggested'
    const largura = measured ? '2700' : '2500'
    return {
      id, rootId: ROOT_ID, number: NUMBER, revision: rev, status, isCurrent: rev === 0 ? !state.validated : state.validated, version: rev === 0 ? 3 : 1 + (state.recalculated ? 1 : 0),
      configuratorId: 'c1', configuratorCode: 'PORTAO', configuratorName: 'Portão sob medida', configuratorRevisionId: 'r1', configuratorRevision: 0, rulesOutdated: false, engineVersion: 1,
      origin: 'Quote', quoteItemId: 'i1', projectId: PROJECT_ID, projectItemId: PROJECT_ITEM_ID,
      answers: [
        { key: 'largura', label: 'Largura do vão', value: largura, raw: largura, unit: 'mm', estimated: false, answeredBy: 'Sales' },
        { key: 'acabamento', label: 'Acabamento', value: 'Galvanizado', raw: 'galvanizado', unit: null, estimated: false, answeredBy: 'Sales' },
        { key: 'fixacao', label: 'Tipo de fixação', value: measured ? 'Coluna' : 'Parede', raw: measured ? 'coluna' : 'parede', unit: null, estimated: !measured, answeredBy: 'Engineering' },
      ],
      estimatedKeys: measured ? [] : ['fixacao'],
      product: { item: item('it-portao'), pending: 'None', reason: null, definedByEngineering: false, definedReason: null, whyId: null },
      specification: [
        { key: 'largura', label: 'Largura do vão', value: largura, unit: 'mm', isCalculation: false, pending: 'None', estimated: false, whyId: null, checkText: `Largura do vão: ${largura} mm` },
        { key: 'acabamento', label: 'Acabamento', value: 'Galvanizado', unit: null, isCalculation: false, pending: 'None', estimated: false, whyId: null, checkText: 'Acabamento: Galvanizado' },
      ],
      values: null, checks: [],
      lines: [
        { id: 'ml1', sequence: 1, group: 'Ferragens', item: item('it-dobradica'), quantity: 4, scrapPct: 0, source: 'Rule', pending: 'None', pendingReason: null, isAdjusted: false, overrideReason: null, originalItem: null, originalQuantity: null, originalPending: 'None', isRemoved: false, whyIds: [] },
        { id: 'ml2', sequence: 2, group: 'Estrutura', item: item('it-chapa'), quantity: measured ? 20 : 18.5, scrapPct: 5, source: 'Rule', pending: 'None', pendingReason: null, isAdjusted: false, overrideReason: null, originalItem: null, originalQuantity: null, originalPending: 'None', isRemoved: false, whyIds: [] },
      ],
      notes: [], issues: [], why: {}, usesUnvalidated: false, unvalidatedConstants: null, hasPending: false, blocked: false, lineCount: 2, adjustmentCount: 0, resultHash: `rh${rev}`,
      validatedHash: status === 'Suggested' ? null : `vh${rev}`, calculatedAt: '2026-12-05T10:00:00Z', calculatedByName: 'Ana Souza', validationRequestedAt: null, validationRequestedByName: null,
      validatedAt: status === 'Suggested' ? null : rev === 0 ? '2026-12-03T11:00:00Z' : '2026-12-05T11:00:00Z', validatedByName: status === 'Suggested' ? null : 'Ana Souza', validationNotes: null,
      responsibleRegister: 'CREA 000000', cancelledAt: null, cancelReason: null, canSeeExplanation: true, questions: QUESTIONS, commercialChanged: measured,
    }
  }
  const widthChange = { key: 'largura', label: 'Largura do vão', before: '2500', after: '2700', unit: 'mm' }
  const comparison = () => ({
    id: REVISED_ID, againstId: MEMORIAL_ID, number: NUMBER, revision: 1, againstRevision: 0, rulesRevision: 0, againstRulesRevision: 0, rulesChanged: false, answersChanged: state.recalculated,
    cause: state.recalculated ? 'answers' : 'none',
    answers: state.recalculated ? [widthChange, { key: 'fixacao', label: 'Tipo de fixação', before: 'Parede', after: 'Coluna', unit: null }] : [],
    specification: state.recalculated ? [widthChange] : [],
    lines: state.recalculated ? [{ kind: 'quantity', itemId: 'it-chapa', itemCode: 'CHP-001', itemName: 'Chapa de aço', unitCode: 'KG', before: 18.5, after: 20 }] : [],
    commercialChanges: state.recalculated ? [widthChange] : [], commercialChanged: state.recalculated,
  })
  const current = () => (state.validated ? REVISED_ID : MEMORIAL_ID)
  const specification = () => ({
    items: [{
      projectItemId: PROJECT_ITEM_ID, sequence: 1, description: 'Portão sob medida', configurationId: current(), rootId: ROOT_ID, number: NUMBER, revision: state.validated ? 1 : 0,
      validatedAt: state.validated ? '2026-12-05T11:00:00Z' : '2026-12-03T11:00:00Z', validatedByName: 'Ana Souza', commercialChanged: state.validated, amendmentPending: state.validated,
      soldRootId: ROOT_ID, soldRevision: 0, sameRoot: true,
    }],
    amendmentPending: state.validated, canRevise: true, canCreateAmendment: true, contractId: CONTRACT_ID,
  })

  // A BOM em rascunho da OS-2026-00041, criada do memorial rev. 0 (CFG-04a); "Atualizar o rascunho" troca as linhas pelas da rev. 1.
  const order = fabricationOrder({ id: ORDER_ID, number: 'OS-2026-00041', started: true, steps: [{ id: 's1', sequence: 1, code: 'C', name: 'Corte', standardHours: 2 }] })
  const bom = () => ({
    id: 'b1', productionOrderId: ORDER_ID, revision: 0, status: 'Draft', releasedAt: null, releasedBy: null, releasedByName: null, copiedFromBomId: null, copiedFromOrderNumber: null,
    copiedFromRevision: null, lines: [bomLine('bl1', 1, item('it-dobradica'), 4), bomLine('bl2', 2, item('it-chapa'), state.bomFrom === 1 ? 20 : 18.5)], shortageCount: 0, stockConnected: false,
    estimatedCost: null, version: 1 + state.bomFrom, createdAt: '2026-12-04T13:00:00Z', copiedFromConfigurationId: state.bomFrom === 1 ? REVISED_ID : MEMORIAL_ID,
    configuration: { configurationId: state.bomFrom === 1 ? REVISED_ID : MEMORIAL_ID, number: NUMBER, revision: state.bomFrom, validatedByName: 'Ana Souza', validatedAt: '2026-12-03T11:00:00Z' },
    configurationExcluded: [],
  })
  const bomView = () => ({
    order: bomHeader(ORDER_ID, 'OS-2026-00041', item('it-portao')), released: null, draft: bom(),
    revisions: [{ id: 'b1', revision: 0, status: 'Draft', lineCount: 2, createdAt: '2026-12-04T13:00:00Z', releasedAt: null, releasedByName: null }],
    standardBom: null,
    configuration: {
      configurationId: current(), rootId: ROOT_ID, number: NUMBER, revision: state.validated ? 1 : 0, validatedHash: state.validated ? 'vh1' : 'vh0', validatedByName: 'Ana Souza',
      validatedAt: '2026-12-05T11:00:00Z', productItemId: 'it-portao', productCode: 'PORT-001', productName: 'Portão sob medida', productMismatch: false, commercialChanged: state.validated,
      lineCount: 2, overLimit: false, maxLines: 200, excluded: [],
    },
  })

  const memorials = '/api/v1/configurator/configurations'
  const api: Record<string, Handler> = {
    ...shared,
    ...projectPage(() => project()),
    [`GET /api/v1/projects/${PROJECT_ID}/specification`]: (r) => json(r, specification()),
    [`GET ${memorials}/${MEMORIAL_ID}`]: (r) => json(r, view(MEMORIAL_ID)),
    [`GET ${memorials}/${REVISED_ID}`]: (r) => (state.revised ? json(r, view(REVISED_ID)) : json(r, { status: 404, code: 'configuration_not_found', title: 'Memorial não encontrado.' }, 404)),
    [`GET ${memorials}/${REVISED_ID}/history`]: (r) => json(r, paged([])),
    [`POST ${memorials}/${MEMORIAL_ID}/revise`]: (r) => { log(r); state.revised = true; return json(r, view(REVISED_ID), 201) },
    [`POST ${memorials}/${REVISED_ID}/recalculate`]: (r) => { log(r); state.recalculated = true; return json(r, view(REVISED_ID)) },
    [`GET ${memorials}/${REVISED_ID}/compare`]: (r) => json(r, comparison()),
    [`GET ${memorials}/${REVISED_ID}/validation-preview`]: (r) => json(r, {
      version: view(REVISED_ID).version, canValidate: true, issues: [], adjustments: [], estimatedLabels: [], alerts: [], lineCount: 2, bomMaxLines: 200, responsibleRegister: 'CREA 000000',
      responsibilityNotice: NOTICE, declaration: 'Conferi a lista de materiais e respondo por ela.', amendmentWarning: state.recalculated,
    }),
    [`POST ${memorials}/${REVISED_ID}/validate`]: (r) => { log(r); state.validated = true; return json(r, view(REVISED_ID)) },
    'GET /api/v1/engineering/boms/memorial-links': (r) => json(r, [{ productionOrderId: ORDER_ID, orderNumber: 'OS-2026-00041', situation: 'Draft', bomId: 'b1', revision: 0, copiedFromConfigurationId: MEMORIAL_ID }]),
    ...orderPage(ORDER_ID, { order: () => order, bom: bomView }),
    'POST /api/v1/engineering/boms/b1/copy-configuration': (r) => {
      log(r)
      if ((r.request().postDataJSON() as { configurationId?: string }).configurationId === REVISED_ID) state.bomFrom = 1
      return json(r, bom())
    },
    // O contrato nunca muda pela revisão do memorial (CA 6): qualquer escrita nele seria um defeito.
    [`PUT /api/v1/contracts/${CONTRACT_ID}`]: (r) => { log(r); state.contractTouched = true; return json(r, contract()) },
  }
  return { api, calls: list, state }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Cenário 2: OS de item com memorial validado, "Conforme contrato" e roteiro pelo memorial (CFG-04c, CFG-06)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

/** "Gerar OS de fabricação" no Projeto 360: a OS nasce com as etapas ajustadas pelo memorial e a conferência do contrato na etapa de qualidade. */
export function contractOrderApi() {
  const { list, log } = calls()
  const state = { created: false }
  // Vendido 2500 mm; a revisão 1 (validada depois da visita) mediu 2700 mm: o item da largura difere do contrato (S-5).
  const contractChecks = [
    { id: 'cc1', text: 'Largura do vão: 2700 mm', differsFromContract: true },
    { id: 'cc2', text: 'Acabamento: Galvanizado', differsFromContract: false },
  ]
  // O roteiro "Portão" tem P · Pintura (sai: acabamento galvanizado) e C · Corte com 2 h (passa a 3,5 h pela largura).
  const order = () => fabricationOrder({
    id: ORDER_ID, number: 'OS-2026-00041',
    steps: [
      { id: 's1', sequence: 1, code: 'C', name: 'Corte', standardHours: 3.5 },
      { id: 's2', sequence: 2, code: 'M', name: 'Montagem', standardHours: 4 },
      { id: 's3', sequence: 3, code: 'Q', name: 'Qualidade', standardHours: 1, isQualityStep: true, checklist: ['Solda sem rebarba'], contractChecks },
    ],
    extra: { contract: { memorialLabel: `${NUMBER}, rev. 1`, canBring: false, notice: null } },
  })
  const routing = () => ({
    applied: true, label: `${NUMBER}, rev. 1`, removed: [{ code: 'P', name: 'Pintura' }], changed: [{ code: 'C', name: 'Corte', from: 2, to: 3.5 }], warnings: [], canApply: false, preview: null,
  })
  const summary = () => ({
    id: ORDER_ID, number: 'OS-2026-00041', status: 'Open', projectId: PROJECT_ID, projectNumber: 'PRJ-2026-0003', projectName: 'Aurora Serralheria', partyId: 'cli1', partyName: 'Aurora Serralheria',
    projectItemId: PROJECT_ITEM_ID, itemDescription: 'Portão sob medida', productName: 'Portão sob medida', quantity: 1, promisedDate: '2026-12-20', delayDays: null, codes: ['C', 'M', 'Q'],
    stepNames: ['Corte', 'Montagem', 'Qualidade'], currentStepIndex: 0, noRouting: false,
  })
  const api: Record<string, Handler> = {
    ...shared,
    ...projectPage(() => project(state.created ? { fabricationOrders: 1, openFabricationOrders: 1 } : {})),
    'GET /api/v1/production/production-orders': (r) => json(r, paged(state.created ? [summary()] : [], 100)),
    'GET /api/v1/production/production-orders/pending-items': (r) => json(r, paged(state.created ? [] : [{
      projectItemId: PROJECT_ITEM_ID, projectId: PROJECT_ID, projectNumber: 'PRJ-2026-0003', projectName: 'Aurora Serralheria', partyName: 'Aurora Serralheria', sequence: 1,
      description: 'Portão sob medida', quantity: 1, kind: 'Product', productId: 'it-portao', productName: 'Portão sob medida', promisedDate: '2026-12-20',
    }], 100)),
    'GET /api/v1/production/installations': (r) => json(r, paged([], 100)),
    'GET /api/v1/production/shipments': (r) => json(r, paged([], 50)),
    'POST /api/v1/production/production-orders': (r) => { log(r); state.created = true; return json(r, order(), 201) },
    ...orderPage(ORDER_ID, {
      order,
      routing,
      bom: () => ({ order: bomHeader(ORDER_ID, 'OS-2026-00041', item('it-portao'), { status: 'Open' }), released: null, draft: null, revisions: [], standardBom: null, configuration: null }),
    }),
  }
  return { api, calls: list, state }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------
// Cenário 3: item Fabricado, aviso ao comprador, liberação da BOM e OS do conjunto (CFG-05a, CFG-05b Parte B)
// ---------------------------------------------------------------------------------------------------------------------------------------------------

/** Folha do portão passa a Fabricado (estava na SC-2026-0007 de uma OS anterior); a BOM da OS-2026-00041 libera e só a chapa vira compra; nasce a OS do conjunto. */
export function supplyApi() {
  const { list, log } = calls()
  const state = { made: false, released: false, generated: false, notifications: [] as Json[] }
  const listItem = (it: { id: string; code: string; name: string; unitCode: string }, type: string, supplyMode: string) => ({
    id: it.id, code: it.code, name: it.name, type, categoryName: null, unitCode: it.unitCode, ncm: '73089010', tracksLot: false, tracksSerial: false, minStock: 0, isActive: true, supplyMode,
  })
  const items = () => [
    listItem(item('it-chapa'), 'RawMaterial', 'Buy'),
    listItem(LEAF, 'Component', state.made ? 'Make' : 'Buy'),
    listItem(item('it-portao'), 'Finished', 'Buy'),
  ]

  const order = () => fabricationOrder({ id: ORDER_ID, number: 'OS-2026-00041', started: true, steps: [{ id: 's1', sequence: 1, code: 'C', name: 'Corte', standardHours: 2 }, { id: 's2', sequence: 2, code: 'M', name: 'Montagem', standardHours: 4 }] })
  const bom = () => ({
    id: 'b1', productionOrderId: ORDER_ID, revision: 0, status: state.released ? 'Released' : 'Draft', releasedAt: state.released ? '2026-12-05T14:00:00Z' : null, releasedBy: null,
    releasedByName: state.released ? 'Ana Souza' : null, copiedFromBomId: null, copiedFromOrderNumber: null, copiedFromRevision: null,
    lines: [bomLine('bl1', 1, LEAF, 2, { itemType: 'Component' }), bomLine('bl2', 2, item('it-chapa'), 18.5)], shortageCount: 0, stockConnected: true, estimatedCost: null, version: 1,
    createdAt: '2026-12-04T13:00:00Z', copiedFromConfigurationId: null, configuration: null, configurationExcluded: [],
  })
  const bomView = () => ({
    order: bomHeader(ORDER_ID, 'OS-2026-00041', item('it-portao')), released: state.released ? bom() : null, draft: state.released ? null : bom(),
    revisions: [{ id: 'b1', revision: 0, status: state.released ? 'Released' : 'Draft', lineCount: 2, createdAt: '2026-12-04T13:00:00Z', releasedAt: state.released ? '2026-12-05T14:00:00Z' : null, releasedByName: null }],
    standardBom: null, configuration: null,
  })
  const componentRow = { id: COMPONENT_ORDER_ID, number: 'OS-2026-00042', productId: LEAF.id, productCode: LEAF.code, productName: LEAF.name, quantity: 2, status: 'Open', codes: ['C', 'S'], currentStepIndex: 0, currentStepName: 'Corte', forecastEnd: null, noForecastReason: null, lateForParent: false, seq: 1 }
  const components = () => ({
    orderId: ORDER_ID, parentOrderId: null, parentOrderNumber: null, bomReleased: state.released, fabricatedLines: state.made && state.released ? 1 : 0,
    orders: state.generated ? [componentRow] : [], openOrders: state.generated ? 1 : 0, depth: 0,
  })
  const componentOrder = () => fabricationOrder({
    id: COMPONENT_ORDER_ID, number: 'OS-2026-00042', product: LEAF, quantity: 2,
    steps: [{ id: 'c1', sequence: 1, code: 'C', name: 'Corte', standardHours: 1 }, { id: 'c2', sequence: 2, code: 'S', name: 'Solda', standardHours: 2 }],
    extra: { parentOrderId: ORDER_ID, parentOrderNumber: 'OS-2026-00041' },
  })
  const request = {
    id: 'sc8', number: 'SC-2026-0008', origin: 'BomShortage', status: 'Open', projectId: PROJECT_ID, projectNumber: 'PRJ-2026-0003', projectName: 'Aurora Serralheria', productionOrderId: ORDER_ID,
    orderNumber: 'OS-2026-00041', itemSummary: 'CHP-001 Chapa de aço', lineCount: 1, openLineCount: 1, nearestNeededBy: '2026-12-12', createdAt: '2026-12-05T14:00:00Z',
  }

  const api: Record<string, Handler> = {
    ...shared,
    'GET /api/v1/notifications/': (r) => json(r, { page: paged(state.notifications, 10), unread: state.notifications.length }),
    // Estoque → Itens
    'GET /api/v1/inventory/categories': (r) => json(r, []),
    'GET /api/v1/inventory/items': (r) => {
      const mode = new URL(r.request().url()).searchParams.get('supplyMode')
      const rows = items().filter((i) => !mode || i.supplyMode === mode)
      return json(r, paged(rows))
    },
    'POST /api/v1/inventory/items/supply-mode/preview': (r) => {
      log(r)
      return json(r, {
        supplyMode: 'Make', total: 1, willChange: 1, alreadyThere: 0, linesLeaving: 1, linesStaying: 0, requestNumbers: ['SC-2026-0007'],
        lines: [{ itemId: LEAF.id, itemCode: LEAF.code, requestId: 'sc7', requestNumber: 'SC-2026-0007', willLeave: true }],
      })
    },
    'POST /api/v1/inventory/items/supply-mode': (r) => {
      log(r)
      state.made = true
      // CA 6: quem tem purchasing.edit recebe um aviso por solicitação, com quem mudou (texto do MakeNotice do servidor).
      state.notifications.push({ id: 'n1', type: 'purchasing.item_made', title: 'O item Folha do portão passou a Fabricado e saiu da solicitação SC-2026-0007. (alterado por Ana Souza)', link: '/app/compras/solicitacoes/sc7', createdAt: '2026-12-05T13:00:00Z', readAt: null })
      return json(r, { supplyMode: 'Make', changed: 1, unchanged: 0 })
    },
    // OS de origem: BOM, liberação e OS dos conjuntos
    ...orderPage(ORDER_ID, { order, bom: bomView, components }),
    'GET /api/v1/engineering/boms/b1/release-preview': (r) => json(r, {
      bomId: 'b1', revision: 0, isRevision: false, previousRevision: null, empty: false, stockConnected: true, reservationsConnected: true, shortageCount: 2, inactiveCount: 0,
      buyShortageCount: 1, makeShortageCount: state.made ? 1 : 0,
      lines: [
        { itemId: LEAF.id, itemCode: LEAF.code, itemName: LEAF.name, stockUnitCode: 'UN', itemActive: true, change: 'Added', previousRequired: 0, required: 2, moreToReserve: 0, toRelease: 0, available: 0, toReserve: 0, shortage: 2, issued: null, issuedWarning: null, supplyMode: state.made ? 'Make' : 'Buy' },
        { itemId: 'it-chapa', itemCode: 'CHP-001', itemName: 'Chapa de aço', stockUnitCode: 'KG', itemActive: true, change: 'Added', previousRequired: 0, required: 18.5, moreToReserve: 0, toRelease: 0, available: 10, toReserve: 10, shortage: 8.5, issued: null, issuedWarning: null, supplyMode: 'Buy' },
      ],
    }),
    'POST /api/v1/engineering/boms/b1/release': (r) => { log(r); state.released = true; return json(r, bom()) },
    // Compras: a solicitação gerada pela falta só tem a chapa (o fabricado vai para "Fabricados em falta").
    'GET /api/v1/purchasing/purchase-requests': (r) => json(r, paged(state.released ? [request] : [])),
    'GET /api/v1/purchasing/projects': (r) => json(r, [{ id: PROJECT_ID, number: 'PRJ-2026-0003', name: 'Aurora Serralheria' }]),
    [`GET /api/v1/production/production-orders/${ORDER_ID}/component-orders/preview`]: (r) => json(r, {
      orderId: ORDER_ID, orderNumber: 'OS-2026-00041', bomReleased: state.released, bomRevision: 0,
      lines: [{ bomLineId: 'bl1', itemId: LEAF.id, itemCode: LEAF.code, itemName: LEAF.name, unitCode: 'UN', required: 2, covered: 0, available: 0, shortage: 2, inComponentOrders: 0, existingOrders: [], suggested: 2, maxQuantity: 2.4, hasStandardStructure: true }],
    }),
    [`POST /api/v1/production/production-orders/${ORDER_ID}/component-orders`]: (r) => {
      log(r)
      state.generated = true
      return json(r, { count: 1, orders: [{ id: COMPONENT_ORDER_ID, number: 'OS-2026-00042', quantity: 2, status: 'Open' }] }, 201)
    },
    // OS do conjunto: ligada à de origem, BOM vazia com a estrutura padrão do conjunto como ação principal (nada liberado sozinho).
    ...orderPage(COMPONENT_ORDER_ID, {
      order: componentOrder,
      components: () => ({ orderId: COMPONENT_ORDER_ID, parentOrderId: ORDER_ID, parentOrderNumber: 'OS-2026-00041', bomReleased: false, fabricatedLines: 0, orders: [], openOrders: 0, depth: 1 }),
      bom: () => ({
        order: bomHeader(COMPONENT_ORDER_ID, 'OS-2026-00042', LEAF, { status: 'Open', quantity: 2, projectItemId: null }), released: null, draft: null, revisions: [],
        standardBom: { id: 'sb1', revision: 0, releasedAt: '2026-12-01T12:00:00Z', lineCount: 3 }, configuration: null,
      }),
    }),
  }
  return { api, calls: list, state }
}
