import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb'
import { describe, expect, it, vi } from 'vitest'
import type { PosHandshake } from '@/api/generated/model'
import { emptyCatalog } from '@/pdv/local-store/catalog-types'
import { DexieLocalStore } from '@/pdv/local-store/dexie-local-store'
import { acquireWriterLock, InMemoryLockManager, writerLockName } from '@/pdv/local-store/writer-lock'
import { PdvSale } from './PdvSale'

/** PDV-02 na tela: caixa fechado (CA 17), leitura no campo de código (CA 1 e 3) e o leitor com o foco em outro campo (CA 4). */
async function openStore() {
  const lock = await acquireWriterLock(writerLockName('tela'), new InMemoryLockManager())
  const store = await DexieLocalStore.open({ dbName: `tela-${Math.random()}`, lock, indexedDB: new IDBFactory(), IDBKeyRange, attempts: 1 })
  const data = emptyCatalog()
  data.items.push({ id: 'cafe', name: 'Café Pilão 500g', unit: 'UN', sku: null, fractional: false })
  data.barcodes.push({ id: 'b1', code: '7896005800017', itemId: 'cafe' })
  data.prices.push({ id: 'p1', itemId: 'cafe', priceCents: 1_899, tableVersion: 1 })
  data.items.push({ id: 'acucar', name: 'Açúcar União 1kg', unit: 'UN', sku: null, fractional: false })
  data.barcodes.push({ id: 'b2', code: '7891910000197', itemId: 'acucar' })
  data.prices.push({ id: 'p3', itemId: 'acucar', priceCents: 499, tableVersion: 1 })
  // PDV-17: produto sem código de barras, achado pelo código interno do item.
  data.items.push({ id: 'sabao', name: 'Sabão em pó 1kg', unit: 'UN', sku: null, code: 'MB00611', fractional: false })
  data.prices.push({ id: 'p2', itemId: 'sabao', priceCents: 1_250, tableVersion: 1 })
  await store.replaceCatalog({ schemaVersion: 1, cursor: '1', storeId: 'loja', storeName: 'Loja' }, data, '2026-11-18T10:00:00Z')
  return store
}

const handshake = {
  deviceId: 'd1', storeId: 'loja', storeCode: '001', storeName: 'Loja Centro', registerId: 'r1', registerNumber: 1, epoch: 1,
  uiMode: 'Keyboard', salePrefix: '001-01-', serverTime: '2026-11-18T10:00:00Z',
} satisfies PosHandshake

function fastType(target: Element, text: string) {
  for (const key of text) fireEvent.keyDown(target, { key })
  fireEvent.keyDown(target, { key: 'Enter' })
}

describe('tela de venda (PDV-02)', () => {
  it('sem caixa aberto pede para abrir; aberto, lança pelo código e avisa o código que não existe', async () => {
    const store = await openStore()
    render(<PdvSale store={store} handshake={handshake} online operator={{ id: 'op', name: 'Diego', canCancelItem: false, canCashOut: true, canCashIn: true }} searchCustomers={null} onLeave={() => {}} />)
    expect(await screen.findByRole('heading', { name: 'Abrir caixa' })).toBeTruthy()
    for (const d of ['1', '5', '0', '0', '0']) fireEvent.click(screen.getByRole('button', { name: d }))
    expect(screen.getByLabelText('Fundo de troco').textContent).toMatch(/R\$\s150,00/)
    fireEvent.click(screen.getByRole('button', { name: 'Abrir caixa' }))
    expect(await screen.findByText('Bipe ou busque um produto para começar.')).toBeTruthy()

    const code = screen.getByLabelText('Código, quantidade (3*código) ou nome')
    fireEvent.change(code, { target: { value: '3*7896005800017' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    expect(await screen.findByText('Café Pilão 500g')).toBeTruthy()
    expect(screen.getByLabelText('Total a pagar: R$ 56,97')).toBeTruthy()

    fireEvent.change(code, { target: { value: '7899999999999' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    expect((await screen.findByRole('alert')).textContent).toBe('Produto não encontrado: 7899999999999')
  })

  it('leitura com o foco em outro campo lança o item e não suja o campo', async () => {
    const store = await openStore()
    await store.setMeta('cash.session', { id: 's1', registerId: 'r1', deviceEpoch: 1, openedAt: '2026-11-18T10:00:00Z', operatorId: 'op', operatorName: 'Diego', openingCents: 10_000, salesCount: 0, cashSalesCents: 0, movements: [] })
    render(
      <>
        <input aria-label="Outro campo" defaultValue="abc" />
        <PdvSale store={store} handshake={handshake} online operator={{ id: 'op', name: 'Diego', canCancelItem: false, canCashOut: true, canCashIn: true }} searchCustomers={null} onLeave={() => {}} />
      </>,
    )
    await screen.findByText('Bipe ou busque um produto para começar.')
    const other = screen.getByLabelText<HTMLInputElement>('Outro campo')
    fastType(other, '7896005800017')
    expect(await screen.findByText('Café Pilão 500g')).toBeTruthy()
    expect(other.value).toBe('abc')
    await waitFor(() => expect(screen.getByLabelText('Total a pagar: R$ 18,99')).toBeTruthy())
  })

  it('diminuir a quantidade de um item que não é o último pede motivo e o PIN do supervisor, com os valores antes e depois (CX-04)', async () => {
    const store = await openStore()
    await store.setMeta('cash.session', { id: 's1', registerId: 'r1', deviceEpoch: 1, openedAt: '2026-11-18T10:00:00Z', operatorId: 'op', operatorName: 'Diego', openingCents: 10_000, salesCount: 0, cashSalesCents: 0, movements: [] })
    const approve = vi.fn(async () => ({ approvalId: 'a1', supervisorId: 'sup', supervisorName: 'Sofia' }))
    const supervisor = { list: async () => [{ userId: 'sup', displayName: 'Sofia', actions: ['cancel_item'] }], approve }
    render(<PdvSale store={store} handshake={handshake} online supervisor={supervisor} operator={{ id: 'op', name: 'Diego', canCancelItem: false, canCashOut: true, canCashIn: true }} searchCustomers={null} onLeave={() => {}} />)
    await screen.findByText('Bipe ou busque um produto para começar.')
    const code = screen.getByLabelText('Código, quantidade (3*código) ou nome')
    fireEvent.change(code, { target: { value: '2*7896005800017' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    await screen.findByText('Café Pilão 500g')
    fireEvent.change(code, { target: { value: '7891910000197' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    await screen.findByText('Açúcar União 1kg')
    await waitFor(() => expect(screen.getByLabelText('Total a pagar: R$ 42,97')).toBeTruthy())

    // O café não é mais o último lançamento: diminuir de 2 para 1 pede autorização.
    fireEvent.click(screen.getByText('Café Pilão 500g'))
    fireEvent.keyDown(window, { key: 'F3' })
    const quantity = await screen.findByLabelText('Quantidade')
    fireEvent.change(quantity, { target: { value: '1' } })
    fireEvent.click(screen.getByRole('button', { name: 'Confirmar' }))
    expect(await screen.findByText(/Diminuir um item que não é o último lançado pede autorização/)).toBeTruthy()
    expect(approve).not.toHaveBeenCalled()
    // Sem motivo não chama ninguém.
    fireEvent.click(screen.getByRole('button', { name: 'Chamar supervisor' }))
    expect(await screen.findByText('Escolha o motivo.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Cliente desistiu' }))
    fireEvent.click(screen.getByRole('button', { name: 'Chamar supervisor' }))

    fireEvent.click(await screen.findByRole('button', { name: 'Sofia' }))
    for (const d of '730284') fireEvent.click(screen.getByRole('button', { name: d }))
    fireEvent.click(screen.getByRole('button', { name: 'Aprovar' }))
    await waitFor(() => expect(screen.getByLabelText('Total a pagar: R$ 23,98')).toBeTruthy())
    expect(approve).toHaveBeenCalledWith(expect.objectContaining({ action: 'CancelItem', supervisorId: 'sup', reason: 'Cliente desistiu', beforeAmount: 37.98, afterAmount: 18.99 }))
    expect(await screen.findByText('Quantidade alterada. Aprovado por Sofia.')).toBeTruthy()
  })

  it('código interno: exato lança direto; pedaço sugere e só entra quando o operador escolhe; a leitura do leitor nunca escolhe sugestão (PDV-17)', async () => {
    const store = await openStore()
    await store.setMeta('cash.session', { id: 's1', registerId: 'r1', deviceEpoch: 1, openedAt: '2026-11-18T10:00:00Z', operatorId: 'op', operatorName: 'Diego', openingCents: 10_000, salesCount: 0, cashSalesCents: 0, movements: [] })
    render(<PdvSale store={store} handshake={handshake} online operator={{ id: 'op', name: 'Diego', canCancelItem: false, canCashOut: true, canCashIn: true }} searchCustomers={null} onLeave={() => {}} />)
    await screen.findByText('Bipe ou busque um produto para começar.')
    const code = screen.getByLabelText('Código, quantidade (3*código) ou nome')

    // Exato (minúsculas): sem lista de sugestões, o Enter lança o produto.
    fireEvent.change(code, { target: { value: 'mb00611' } })
    expect(screen.queryByRole('listbox')).toBeNull()
    fireEvent.keyDown(code, { key: 'Enter' })
    await waitFor(() => expect(screen.getByLabelText('Total a pagar: R$ 12,50')).toBeTruthy())

    // Leitor no próprio campo com um pedaço do código: rajada fechada por Enter não escolhe a sugestão.
    fireEvent.change(code, { target: { value: '00611' } })
    expect(screen.getByRole('option', { name: /Sabão em pó 1kg/ })).toBeTruthy()
    const burst = (key: string, timeStamp: number) => {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })
      Object.defineProperty(event, 'timeStamp', { value: timeStamp })
      fireEvent(code, event)
    }
    burst('1', 1_000)
    burst('Enter', 1_010)
    expect((await screen.findByRole('alert')).textContent).toBe('Produto não encontrado: 00611')
    expect(screen.getByLabelText('Total a pagar: R$ 12,50')).toBeTruthy()

    // A pessoa digita o pedaço, vê a sugestão e confirma com Enter (bem depois da última tecla).
    fireEvent.change(code, { target: { value: '00611' } })
    burst('Enter', 5_000)
    await waitFor(() => expect(screen.getByLabelText('Total a pagar: R$ 25,00')).toBeTruthy())

    // Código de barras que não existe (13 dígitos): sem sugestão.
    fireEvent.change(code, { target: { value: '7899999999999' } })
    expect(screen.queryByRole('listbox')).toBeNull()
  })
})
