import { describe, expect, it } from 'vitest'
import {
  ALL_OR_NONE, brandError, brandKey, cleanDescription, contactMessage, conversionHint, detectContacts, emptyPackage, isUnrealistic, packageSummary, readDays,
  readPackage, readyToPublish, toGrams,
} from './sale-data'

describe('dados de venda do produto (CAT-10a)', () => {
  it('marca: a chave ignora maiúsculas, acentos e espaços; de 1 a 60 caracteres (CA 2)', () => {
    expect(brandKey('  Ferráx   Ferramentas ')).toBe(brandKey('FERRAX ferramentas'))
    expect(brandError('')).toBeDefined()
    expect(brandError('x'.repeat(61))).toBeDefined()
    expect(brandError('Ferrax')).toBeUndefined()
  })

  it('kg vira gramas inteiros, com a conversão à vista (CA 5)', () => {
    expect(toGrams('1,25', 'kg')).toBe(1250)
    expect(toGrams('1250', 'g')).toBe(1250)
    expect(conversionHint('1,25', 'kg')).toBe('1,25 kg = 1.250 g')
    expect(conversionHint('1250', 'g')).toBeNull()
  })

  it('as quatro medidas ou nenhuma, dentro das faixas (CA 5)', () => {
    expect(readPackage(emptyPackage)).toEqual({ values: null })
    expect(readPackage({ ...emptyPackage, weight: '500' }).error).toEqual({ field: 'height', message: ALL_OR_NONE })
    expect(readPackage({ weight: '500', unit: 'g', height: '10', width: '', length: '20' }).error?.field).toBe('width')
    expect(readPackage({ weight: '500', unit: 'g', height: '10,25', width: '5', length: '20' }).error?.field).toBe('height')
    expect(readPackage({ weight: '0', unit: 'g', height: '10', width: '5', length: '20' }).error?.field).toBe('weight')
    expect(readPackage({ weight: '1,25', unit: 'kg', height: '15', width: '20', length: '30' }).values).toEqual({ weightG: 1250, heightCm: 15, widthCm: 20, lengthCm: 30 })
  })

  it('avisa embalagem irreal sem bloquear (CA 9)', () => {
    expect(isUnrealistic({ weightG: 31_000, heightCm: 0.5, widthCm: 50, lengthCm: 50 })).toBe(true)
    expect(isUnrealistic({ weightG: 25_000, heightCm: 10, widthCm: 10, lengthCm: 10 })).toBe(true)
    expect(isUnrealistic({ weightG: 1250, heightCm: 15, widthCm: 20, lengthCm: 30 })).toBe(false)
    expect(isUnrealistic(null)).toBe(false)
  })

  it('prazo de 0 a 365 dias inteiros; vazio é não informado (CA 8)', () => {
    expect(readDays('')).toEqual({ value: null })
    expect(readDays('0')).toEqual({ value: 0 })
    expect(readDays('366').error).toBeDefined()
  })

  it('resumo do bloco recolhido (CA 14 e 15)', () => {
    expect(packageSummary(null, null)).toBe('Não informada')
    expect(packageSummary({ weightG: 1250, heightCm: 15, widthCm: 20, lengthCm: 30 }, 2)).toBe('1.250 g · 30 × 20 × 15 cm · pronto em 2 dias')
  })

  it('descrição: controle fora, quebra de linha fica, pontas cortadas (CA 10)', () => {
    expect(cleanDescription('  Linha 1\r\nLinha\u0007 2\t \n ')).toBe('Linha 1\nLinha 2')
    expect(cleanDescription('   ')).toBeNull()
  })

  it('acha telefone, e-mail e link (CA 11)', () => {
    expect(detectContacts('Ligue (11) 98765-4321')).toEqual(['phone'])
    expect(detectContacts('vendas@loja.com.br')).toEqual(['email'])
    expect(detectContacts('Veja www.loja.com.br')).toEqual(['link'])
    expect(detectContacts('Caixa 30 x 20 x 15 cm, 1250 g')).toEqual([])
    expect(contactMessage('A descrição', 'phone')).toBe('A descrição tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar.')
  })

  it('pronto para publicar só com tudo preenchido (CA 15)', () => {
    const full = { brandId: null, brandNone: true, effectivePackage: {}, effectiveManufacturingDays: 0, saleDescription: 'Panela' }
    expect(readyToPublish(full)).toBe(true)
    expect(readyToPublish({ ...full, brandNone: false })).toBe(false)
    expect(readyToPublish({ ...full, effectiveManufacturingDays: null })).toBe(false)
  })
})
