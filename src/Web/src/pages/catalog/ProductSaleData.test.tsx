import { fireEvent, render, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { ProductSaleDataView } from '@/api/generated/model'
import { SaleDataBlocks } from './ProductSaleData'
import { saleDraft, saleInput } from './sale-draft'

vi.mock('@/api/generated/bemaqui', () => ({ createBrand: vi.fn(), useListBrands: () => ({ data: [], isPending: false, isError: false, isSuccess: true }) }))
vi.mock('@/pages/use-can', () => ({ useCan: () => true }))

const sale = (patch: Partial<ProductSaleDataView> = {}): ProductSaleDataView => ({
  brandId: null, brandName: null, brandNone: false, package: null, effectivePackage: null, manufacturingDays: null, effectiveManufacturingDays: null,
  saleDescription: null, ...patch,
})

const renderBlocks = (props: Partial<Parameters<typeof SaleDataBlocks>[0]> = {}) => {
  const onChange = vi.fn()
  render(<SaleDataBlocks draft={saleDraft(props.sale ?? sale())} onChange={onChange} sale={sale()} variant={false} kit={false} saleName="Panela" {...props} />)
  return onChange
}

describe('embalagem e descrição de venda (CAT-10a)', () => {
  it('começa recolhida com "Não informada" (CA 14)', () => {
    renderBlocks()
    const block = screen.getByTestId('embalagem') as HTMLDetailsElement
    expect(block.open).toBe(false)
    expect(block.querySelector('summary')?.textContent).toContain('Não informada')
  })

  it('resume a embalagem e o prazo no bloco recolhido (CA 15)', () => {
    const filled = sale({ package: { weightG: 1250, heightCm: 15, widthCm: 20, lengthCm: 30 }, effectivePackage: { weightG: 1250, heightCm: 15, widthCm: 20, lengthCm: 30 }, manufacturingDays: 2, effectiveManufacturingDays: 2 })
    renderBlocks({ draft: saleDraft(filled), sale: filled })
    expect(screen.getByTestId('embalagem').querySelector('summary')?.textContent).toContain('1.250 g · 30 × 20 × 15 cm · pronto em 2 dias')
  })

  it('no kit, explica que a caixa é a do conjunto (CA 7)', () => {
    renderBlocks({ kit: true })
    expect(screen.getByText(/No kit, informe a caixa do conjunto/)).toBeTruthy()
  })

  it('kg mostra a conversão e avisa embalagem irreal sem bloquear (CA 5 e 9)', () => {
    const draft = { ...saleDraft(sale()), pkg: { weight: '25', unit: 'kg' as const, height: '10', width: '10', length: '10' } }
    renderBlocks({ draft })
    expect(screen.getByText('25 kg = 25.000 g')).toBeTruthy()
    expect(screen.getByText('Confira as medidas: a embalagem parece pequena para esse peso.')).toBeTruthy()
    expect(saleInput(draft).input?.packageWeightG).toBe(25000)
  })

  it('falta medida: erro no campo e nada é enviado (CA 5)', () => {
    const draft = { ...saleDraft(sale()), pkg: { weight: '500', unit: 'g' as const, height: '', width: '', length: '' } }
    expect(saleInput(draft).error).toBe('Informe as quatro medidas da embalagem, ou nenhuma.')
  })

  it('variação: descrição do principal sempre como texto, nunca HTML (CA 10)', () => {
    const parent = sale({ saleDescription: '<b>forte</b>\nsegunda linha', effectivePackage: { weightG: 900, heightCm: 10, widthCm: 10, lengthCm: 10 } })
    renderBlocks({ variant: true, sale: parent, draft: saleDraft(sale()) })
    const block = screen.getByTestId('descricao')
    expect(block.textContent).toContain('<b>forte</b>')
    expect(block.querySelector('b')).toBeNull()
    expect(screen.getByTestId('embalagem').querySelector('summary')?.textContent).toContain('Igual ao produto principal')
  })

  it('contador de caracteres e aviso de contato (CA 10 e 11)', () => {
    const onChange = renderBlocks({ draft: { ...saleDraft(sale()), description: 'Ligue (11) 98765-4321' } })
    expect(screen.getByText(/21 de 5.000 caracteres/)).toBeTruthy()
    expect(screen.getByText('A descrição tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar.')).toBeTruthy()
    fireEvent.change(screen.getByLabelText('Descrição de venda'), { target: { value: 'novo' } })
    expect(onChange).toHaveBeenCalled()
  })
})
