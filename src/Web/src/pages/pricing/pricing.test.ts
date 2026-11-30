import { describe, expect, it } from 'vitest'
import type { PricingPolicyView } from '@/api/generated/model'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { draftOf, firstConfigurationNote, formatPct, inputOf, variableOf } from './pricing'

const pricing = (setupPending: boolean): PermissionModule => ({ code: 'pricing', name: 'Precificação', area: 'Comercial', released: true, enabled: true, actions: ['view', 'edit'], setupPending })

describe('Precificação aguardando configuração (PRC-01 CA 2, ADR 0055 §2)', () => {
  it('fica fora do menu e da busca, mas a rota conhece o módulo liberado', () => {
    const nav = buildNavigation([pricing(true)])
    expect(nav.areas.flatMap((a) => a.modules).some((m) => m.code === 'pricing')).toBe(false)
    const module = nav.all.find((m) => m.code === 'pricing')!
    expect(module.locked).toBe(false)
    expect(module.path).toBe('/app/precificacao')
  })

  it('configurada, aparece no Comercial com a aba Política de preço', () => {
    const nav = buildNavigation([pricing(false)])
    const module = nav.areas.find((a) => a.key === 'Comercial')!.modules.find((m) => m.code === 'pricing')!
    expect(module.tabs.map((t) => t.slug)).toEqual(['politica', 'revisar'])
  })
})

describe('formulário da política (PRC-01 CA 7)', () => {
  const view: PricingPolicyView = {
    configured: true, costBasis: 'AverageCost', mode: 'Margin', defaultPct: 40, taxPct: 6, commissionPct: 3, expensesPct: 1, rounding: 'Cent', minMarginPct: null,
    costAlertPct: 5, version: 12, id: null, configuredAt: null, example: { cost: 100, variablePct: 10, suggestedPrice: 200, contributionMarginPct: 40, minimumPrice: null },
  }

  it('ida e volta sem perder valor; vazio vira 0 nas despesas e null no % e na margem mínima', () => {
    const draft = draftOf(view)
    expect(inputOf(draft, view.version)).toEqual({
      costBasis: 'AverageCost', mode: 'Margin', defaultPct: 40, taxPct: 6, commissionPct: 3, expensesPct: 1, rounding: 'Cent', minMarginPct: null, costAlertPct: 5, version: 12,
    })
    const cleared = inputOf({ ...draft, taxPct: '', defaultPct: null, minMarginPct: ' ' })
    expect(cleared.taxPct).toBe(0)
    expect(cleared.defaultPct).toBeNull()
    expect(cleared.minMarginPct).toBeNull()
    expect(variableOf(draft)).toBe(10)
  })

  it('percentual em pt-BR e o próximo passo da 1ª configuração', () => {
    expect(formatPct(6.5)).toBe('6,5%')
    expect(formatPct(null)).toBe('—')
    expect(firstConfigurationNote(2, ['Bebidas'])).toBe(
      'Precificação já aparece no menu. Próximo passo: as exceções por categoria. 2 margens do Catálogo viraram exceções. Sem categoria do Estoque com o mesmo nome: Bebidas. Crie a exceção à mão.')
  })
})
