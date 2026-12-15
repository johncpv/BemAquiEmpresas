import { describe, expect, it } from 'vitest'
import { awaits } from '../../finance/receivables/receivables'
import { emptyMilestone as emptyQuoteMilestone, eventLabel, eventsFor, toInput } from '../../quotes/milestones'
import { emptyMilestone, milestoneInputs, stageDoneWarning } from './amendments'

describe('marco por etapa (EXE-05a)', () => {
  it('"Ao concluir a etapa…" só no serviço; a fabricação continua com os quatro gatilhos', () => {
    expect(eventsFor('Service').map((e) => e.value)).toContain('StageCompleted')
    expect(eventsFor('Fabrication').map((e) => e.value)).toEqual(['Signature', 'FabricationDone', 'Delivered', 'TechnicalAcceptance'])
  })

  it('rótulo com a letra e o nome, e o chip do título', () => {
    expect(eventLabel('StageCompleted', 'Service', 'K', 'Kickoff')).toBe('Ao concluir a etapa K — Kickoff')
    expect(eventLabel('StageCompleted', 'Service', 'K')).toBe('Ao concluir a etapa K')
    expect(awaits({ status: 'Planned', triggerEvent: 'StageCompleted', triggerStageCode: 'K' })).toBe('Aguarda: conclusão da etapa K')
    expect(awaits({ status: 'Planned', triggerEvent: 'Delivered' })).toBe('Aguarda: entrega')
  })

  it('a letra só vai no gatilho de etapa', () => {
    expect(toInput({ ...emptyQuoteMilestone(), triggerEvent: 'StageCompleted', stageCode: 'K' }).triggerStageCode).toBe('K')
    expect(toInput({ ...emptyQuoteMilestone(), triggerEvent: 'Delivered', stageCode: 'K' }).triggerStageCode).toBeNull()
    expect(milestoneInputs([{ ...emptyMilestone(), triggerEvent: 'StageCompleted', stageCode: 'T' }])[0].triggerStageCode).toBe('T')
  })

  it('aditivo numa etapa já concluída avisa que a parcela nasce valendo (CA 12)', () => {
    const stages = [{ code: 'K', name: 'Kickoff', role: 'Execution' as const, completedOn: '2026-11-20' }, { code: 'T', name: 'Treinamento', role: 'Execution' as const, completedOn: null }]
    expect(stageDoneWarning({ ...emptyMilestone(), triggerEvent: 'StageCompleted', stageCode: 'K' }, stages)).toBe('A etapa K já foi concluída em 20/11/2026: esta parcela nasce valendo para cobrança.')
    expect(stageDoneWarning({ ...emptyMilestone(), triggerEvent: 'StageCompleted', stageCode: 'T' }, stages)).toBeNull()
  })
})
