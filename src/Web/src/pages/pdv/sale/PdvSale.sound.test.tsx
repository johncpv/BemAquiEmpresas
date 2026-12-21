import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { PosHandshake } from '@/api/generated/model'
import { emptyCatalog } from '@/pdv/local-store/catalog-types'
import { DexieLocalStore } from '@/pdv/local-store/dexie-local-store'
import { acquireWriterLock, InMemoryLockManager, writerLockName } from '@/pdv/local-store/writer-lock'
import { SETTINGS_META } from '@/pdv/sale/sale-register'
import { PdvSale } from './PdvSale'

const sound = vi.hoisted(() => ({ beepOk: vi.fn(), beepError: vi.fn(), setSoundEnabled: vi.fn() }))
vi.mock('@/pdv/sale/beep', () => sound)

/** PDV-16 CA 1 e 2 na tela: bip a cada item lançado, som de erro quando não entra, e o liga-desliga do som em Ajustes do caixa. */
async function openStore() {
  const lock = await acquireWriterLock(writerLockName('som'), new InMemoryLockManager())
  const store = await DexieLocalStore.open({ dbName: `som-${Math.random()}`, lock, indexedDB: new IDBFactory(), IDBKeyRange, attempts: 1 })
  const data = emptyCatalog()
  data.items.push({ id: 'cafe', name: 'Café Pilão 500g', unit: 'UN', sku: null, fractional: false })
  data.barcodes.push({ id: 'b1', code: '7896005800017', itemId: 'cafe' })
  data.prices.push({ id: 'p1', itemId: 'cafe', priceCents: 1_899, tableVersion: 1 })
  await store.replaceCatalog({ schemaVersion: 1, cursor: '1', storeId: 'loja', storeName: 'Loja' }, data, '2026-11-18T10:00:00Z')
  await store.setMeta('cash.session', { id: 's1', registerId: 'r1', deviceEpoch: 1, openedAt: '2026-11-18T10:00:00Z', operatorId: 'op', operatorName: 'Diego', openingCents: 10_000, salesCount: 0, cashSalesCents: 0, movements: [] })
  return store
}

const handshake = {
  deviceId: 'd1', storeId: 'loja', storeCode: '001', storeName: 'Loja Centro', registerId: 'r1', registerNumber: 1, epoch: 1,
  uiMode: 'Keyboard', salePrefix: '001-01-', serverTime: '2026-11-18T10:00:00Z',
} satisfies PosHandshake

const operator = { id: 'op', name: 'Diego', canCancelItem: false, canCashOut: true, canCashIn: true }

describe('som do caixa na tela de venda (PDV-16)', () => {
  beforeEach(() => { vi.clearAllMocks() })

  it('bipa a cada item lançado e toca o som de erro quando o código não existe', async () => {
    const store = await openStore()
    render(<PdvSale store={store} handshake={handshake} online operator={operator} searchCustomers={null} onLeave={() => {}} />)
    const code = await screen.findByLabelText('Código, quantidade (3*código) ou nome')

    fireEvent.change(code, { target: { value: '7896005800017' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    await screen.findByText('Café Pilão 500g')
    expect(sound.beepOk).toHaveBeenCalledTimes(1)
    expect(sound.beepError).not.toHaveBeenCalled()

    fireEvent.change(code, { target: { value: '7896005800017' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    await waitFor(() => expect(sound.beepOk).toHaveBeenCalledTimes(2))

    fireEvent.change(code, { target: { value: '7899999999999' } })
    fireEvent.keyDown(code, { key: 'Enter' })
    await screen.findByRole('alert')
    expect(sound.beepError).toHaveBeenCalledTimes(1)
    expect(sound.beepOk).toHaveBeenCalledTimes(2)
  })

  it('Ajustes do caixa desliga o som e a escolha fica guardada no aparelho', async () => {
    const store = await openStore()
    render(<PdvSale store={store} handshake={handshake} online operator={operator} searchCustomers={null} onLeave={() => {}} />)
    await screen.findByLabelText('Código, quantidade (3*código) ou nome')
    expect(sound.setSoundEnabled).toHaveBeenLastCalledWith(true)

    fireEvent.click(screen.getByRole('button', { name: 'Ajustes do caixa' }))
    const off = await screen.findByRole('button', { name: 'Desligado' })
    fireEvent.click(off)
    await waitFor(() => expect(sound.setSoundEnabled).toHaveBeenLastCalledWith(false))
    await waitFor(async () => expect((await store.getMeta<{ sound?: boolean }>(SETTINGS_META))?.sound).toBe(false))
    expect(screen.getByRole('button', { name: 'Desligado' }).getAttribute('aria-pressed')).toBe('true')
  })
})
