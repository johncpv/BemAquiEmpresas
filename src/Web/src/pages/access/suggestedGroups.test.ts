import { describe, expect, it } from 'vitest'
import { findSuggestedGroup, suggestedModules } from './suggestedGroups'

describe('Grupo sugerido Expedição (MKT-00o CA 2 e 14)', () => {
  it('vira a matriz do grupo, com ship e sem o dado do comprador', () => {
    const group = findSuggestedGroup('expedicao')!
    expect(group.name).toBe('Expedição')
    expect(group.permissions).not.toContain('marketplaces.view_buyer_data')
    expect(suggestedModules(group)).toContainEqual({ moduleCode: 'marketplaces', enabled: true, actions: ['view', 'ship'] })
    expect(findSuggestedGroup('outro')).toBeUndefined()
  })
})
