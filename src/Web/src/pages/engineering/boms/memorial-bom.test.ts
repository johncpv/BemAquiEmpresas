import { describe, expect, it } from 'vitest'
import type { BomConfigurationOffer, ContractSnapshot, SnapshotConfiguration } from '@/api/generated/model'
import { bomLinkLabel, createdFrom, memorialAction, memorialActions, originText, soldDiffers, soldMemorial, specSideBySide } from './memorial-bom'

const offer: BomConfigurationOffer = {
  configurationId: 'c2', rootId: 'r1', number: 'CFG-2026-0007', revision: 2, validatedHash: 'h2', validatedByName: 'Ana', validatedAt: '2026-12-03T15:00:00Z',
  productItemId: 'p', productCode: 'PA-01', productName: 'Portão', productMismatch: false, commercialChanged: false, lineCount: 3, overLimit: false, maxLines: 200, excluded: [],
}
const sold = (over: Partial<SnapshotConfiguration> = {}): SnapshotConfiguration => ({
  rootId: 'r1', number: 'CFG-2026-0007', revision: 2, configuratorRevision: 1, resultHash: 'x', validatedHash: 'h2', validated: true, validatedByName: 'Ana',
  validatedAt: null, professionalRegister: null, responsibilityNotice: null, specification: [], ...over,
})
const state = { hasDraft: false, hasReleased: false, closed: false, canCreate: true, canEdit: true }

describe('BOM da OS pelo memorial (CFG-04a)', () => {
  it('rótulos da ação e da origem (CA 5, 6, 19)', () => {
    expect(memorialAction(offer)).toBe('Criar pelo memorial CFG-2026-0007 (rev. 2)')
    expect(createdFrom(offer)).toBe('Criada do memorial CFG-2026-0007, rev. 2')
    expect(originText({ configurationId: 'c2', number: 'CFG-2026-0007', revision: 2, validatedByName: 'Ana', validatedAt: '2026-12-03T15:00:00Z' }))
      .toBe('Do memorial CFG-2026-0007, rev. 2, validado por Ana em 03/12/2026')
    expect(originText({ configurationId: 'c2', number: 'CFG-2026-0007', revision: 2, validatedByName: null, validatedAt: null })).toBe('Do memorial CFG-2026-0007, rev. 2')
  })

  it('vendido × vigente: aviso só quando raiz, revisão ou hash diferem (CA 12)', () => {
    expect(soldDiffers(offer, sold())).toBeNull()
    expect(soldDiffers(offer, null)).toBeNull()
    expect(soldDiffers(offer, sold({ revision: 1 }))).toBe('O memorial validado é diferente do que foi vendido (vendido: rev. 1; vigente: rev. 2)')
    expect(soldDiffers(offer, sold({ validatedHash: 'h1' }))).not.toBeNull()
    expect(soldDiffers(offer, sold({ rootId: 'r0' }))).not.toBeNull()
  })

  it('o vendido é o item do contrato de mesma sequência do item do projeto', () => {
    const snapshot = { items: [{ sequence: 1, configuration: null }, { sequence: 2, configuration: sold() }] } as unknown as ContractSnapshot
    expect(soldMemorial(snapshot, 2)?.rootId).toBe('r1')
    expect(soldMemorial(snapshot, 1)).toBeNull()
    expect(soldMemorial(snapshot, undefined)).toBeNull()
  })

  it('lado a lado marca o que mudou e inclui o que é novo', () => {
    expect(specSideBySide([{ label: 'Largura', value: '1000', unit: 'mm' }, { label: 'Cor', value: 'Preto' }], [{ label: 'Largura', value: '1500', unit: 'mm' }, { label: 'Cor', value: 'Preto' }, { label: 'Trava', value: 'Sim' }]))
      .toEqual([
        { label: 'Largura', before: '1000 mm', after: '1500 mm', changed: true },
        { label: 'Cor', before: 'Preto', after: 'Preto', changed: false },
        { label: 'Trava', before: '—', after: 'Sim', changed: true },
      ])
  })

  it('ações: criar sem BOM, copiar no rascunho; nada com OS encerrada, sem memorial ou acima do teto (CA 5, 9, 17)', () => {
    expect(memorialActions(offer, state)).toEqual({ create: true, copy: false })
    expect(memorialActions(offer, { ...state, hasDraft: true })).toEqual({ create: false, copy: true })
    expect(memorialActions(offer, { ...state, hasReleased: true })).toEqual({ create: false, copy: false })
    expect(memorialActions(offer, { ...state, closed: true })).toEqual({ create: false, copy: false })
    expect(memorialActions(null, state)).toEqual({ create: false, copy: false })
    expect(memorialActions({ ...offer, overLimit: true }, state)).toEqual({ create: false, copy: false })
    expect(memorialActions(offer, { ...state, canCreate: false, hasDraft: true, canEdit: false })).toEqual({ create: false, copy: false })
  })

  it('atalho do memorial para a BOM da OS (CA 20)', () => {
    expect(bomLinkLabel({ orderNumber: 'OS-1', situation: 'None', revision: null, copiedFromConfigurationId: null }, 'c2')).toBe('Criar a BOM da OS OS-1')
    expect(bomLinkLabel({ orderNumber: 'OS-1', situation: 'Released', revision: 1, copiedFromConfigurationId: 'c2' }, 'c2')).toBe('BOM da OS OS-1 (rev. 1, liberada, deste memorial)')
    expect(bomLinkLabel({ orderNumber: 'OS-1', situation: 'Draft', revision: 0, copiedFromConfigurationId: null }, 'c2')).toBe('BOM da OS OS-1 (rev. 0, em rascunho)')
  })
})
