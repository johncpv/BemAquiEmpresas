import { describe, expect, it } from 'vitest'
import { chosenPlanModules, planOptions, profileChoices, profilesWithSegments, toggleProfile, uncoveredModules, type ProfileOption } from './profile-rules'

const catalog: ProfileOption[] = [
  { code: 'factory', name: 'Fábrica', modules: [{ code: 'finance', name: 'Financeiro' }, { code: 'production', name: 'Produção' }], segments: [] },
  { code: 'retail', name: 'Comércio', modules: [{ code: 'finance', name: 'Financeiro' }, { code: 'kiosk', name: 'Painel da TV' }], segments: [{ code: 'counter', name: 'Balcão' }, { code: 'bakery', name: 'Padaria' }] },
  { code: 'services', name: 'Prestação de serviços', modules: [{ code: 'quotes', name: 'Orçamentos' }], segments: [{ code: 'workshop', name: 'Oficina' }] },
  { code: 'ecommerce', name: 'E-commerce', modules: [{ code: 'finance', name: 'Financeiro' }], segments: [] },
]

describe('passos de perfil e segmento do provisionamento (PERF-02)', () => {
  it('Comércio entra com Balcão escolhido e o passo Segmento mostra só os perfis marcados que têm segmento', () => {
    const [selected, segments] = toggleProfile(['factory'], { factory: null }, 'retail')
    expect(selected).toEqual(['factory', 'retail'])
    expect(segments.retail).toBe('counter')
    expect(profilesWithSegments(catalog, selected).map((p) => p.code)).toEqual(['retail'])
    expect(profilesWithSegments(catalog, ['factory', 'ecommerce'])).toEqual([])

    const [without, rest] = toggleProfile(selected, segments, 'retail')
    expect(without).toEqual(['factory'])
    expect(rest).not.toHaveProperty('retail')
    expect(profileChoices(['retail', 'services'], { retail: 'bakery', services: null })).toEqual([{ code: 'retail', segment: 'bakery' }, { code: 'services', segment: null }])
  })

  it('avisa os módulos dos perfis marcados que o plano não cobre, sem repetir', () => {
    expect(uncoveredModules(catalog, ['factory', 'retail'], ['finance'])).toEqual(['Produção', 'Painel da TV'])
    expect(uncoveredModules(catalog, ['ecommerce'], ['finance'])).toEqual([])
    expect(uncoveredModules(catalog, ['factory'], undefined)).toEqual([])
  })
})

describe('plano do provisionamento', () => {
  it('com só o Sandbox no catálogo, oferece Padrão (Piloto, todos os módulos) primeiro e o Sandbox', () => {
    expect(planOptions(['Sandbox'])).toEqual([
      { value: '', label: 'Padrão (Piloto, todos os módulos)' },
      { value: 'Sandbox', label: 'Sandbox' },
    ])
  })

  it('com 0 planos ou com 2 ou mais, Padrão continua primeiro', () => {
    expect(planOptions([])).toEqual([{ value: '', label: 'Padrão (Piloto, todos os módulos)' }])
    expect(planOptions(['Piloto', 'Sandbox']).map((o) => o.value)).toEqual(['', 'Piloto', 'Sandbox'])
    expect(planOptions(['Piloto', 'Sandbox'])[0].label).toBe('Padrão (Piloto)')
  })

  it('Padrão sem o Piloto no catálogo não avisa nada; o Sandbox escolhido de propósito avisa o que não cobre', () => {
    const plans = [{ name: 'Sandbox', modules: ['finance'] }]
    const padrao = chosenPlanModules('', plans)
    expect(padrao.name).toBe('Piloto')
    expect(uncoveredModules(catalog, ['factory'], padrao.modules)).toEqual([])
    const sandbox = chosenPlanModules('Sandbox', plans)
    expect(uncoveredModules(catalog, ['factory'], sandbox.modules)).toEqual(['Produção'])
  })
})
