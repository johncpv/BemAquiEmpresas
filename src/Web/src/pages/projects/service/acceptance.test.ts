import { describe, expect, it } from 'vitest'
import type { ProjectDetail } from '@/api/generated/model'
import { sendStatusText } from './AcceptanceDialogs'
import { acceptanceActions } from './service'

const project = (over: Partial<ProjectDetail> = {}): ProjectDetail => ({
  id: 'p1', number: 'PRJ-2026-0007', name: 'Implantação', status: 'Delivered', partyId: 'c1', partyName: 'Cliente', contractId: 'k1', contractNumber: 'CTR-2026-0007',
  siteAddressId: null, siteAddress: null, promisedDate: null, forecastDate: null, priority: null, managerUserId: null, managerName: null, createdAt: '2026-11-01T00:00:00Z',
  items: [], version: 3, contractStatus: 'Active', executionKind: 'Service', serviceExecution: true, acceptanceRequired: true, deliveredOn: '2026-11-28',
  currentStage: { code: 'A', name: 'Aceite', sequence: 4, total: 4 },
  stage: { letters: ['P', 'I', 'E', 'A', 'C'], index: 2, label: 'Entregue', acceptanceWaived: false }, ...over,
})

const all = () => true

describe('termo de aceite e recusa em "Mais ações" (EXE-06)', () => {
  it('aparecem no entregue sem aceite com o contrato ativo', () => {
    expect(acceptanceActions(project(), all)).toEqual({ term: true, refusal: 'enabled' })
  })

  it('somem com o aceite registrado, fora do entregue ou com o contrato encerrado', () => {
    expect(acceptanceActions(project({ acceptedOn: '2026-11-28' }), all)).toEqual({ term: false, refusal: null })
    expect(acceptanceActions(project({ status: 'InProgress' }), all)).toEqual({ term: false, refusal: null })
    expect(acceptanceActions(project({ contractStatus: 'Completed' }), all)).toEqual({ term: false, refusal: null })
  })

  it('a recusa pede registrar o aceite e aprovar; sem etapas, fica desabilitada com o motivo', () => {
    expect(acceptanceActions(project(), (perm) => perm !== 'projects.approve').refusal).toBeNull()
    expect(acceptanceActions(project(), (perm) => perm !== 'projects.register_acceptance').refusal).toBeNull()
    expect(acceptanceActions(project({ currentStage: null }), all).refusal).toBe('needs_stages')
  })

  it('situação do envio por extenso', () => {
    expect(['Queued', 'Sent', 'Failed', 'Skipped'].map(sendStatusText)).toEqual(['Na fila', 'Enviado', 'Falhou', 'Não enviado'])
  })
})
