import { IDBFactory, IDBKeyRange } from 'fake-indexeddb'
import { describe, expect, it } from 'vitest'
import { loadCashSession, openCashSession, RETIRED_SESSIONS_META } from '@/pdv/cash/cash-session'
import { emptyCatalog } from '@/pdv/local-store/catalog-types'
import { DexieLocalStore } from '@/pdv/local-store/dexie-local-store'
import { CHAIN_META } from '@/pdv/local-store/local-store'
import { acquireWriterLock, InMemoryLockManager, writerLockName } from '@/pdv/local-store/writer-lock'
import { sealPending } from '@/pdv/sync/event-upload'
import { startNewRegistration } from './new-registration'

async function openStore() {
  const lock = await acquireWriterLock(writerLockName('caixa'), new InMemoryLockManager())
  const store = await DexieLocalStore.open({ dbName: `caixa-${Math.random()}`, lock, indexedDB: new IDBFactory(), IDBKeyRange, attempts: 1 })
  await store.replaceCatalog({ schemaVersion: 1, cursor: '1', storeId: 'loja', storeName: 'Loja' }, emptyCatalog(), '2026-12-20T10:00:00Z')
  return store
}

const caio = { id: 'caio', name: 'Caio Amostra' }

/**
 * 22/12, vitrine do supermercado: em 20/12 o aparelho abriu o turno do Caio no caixa 01, época 3. A restauração das 3h refez o banco (o caixa voltou à
 * época 2) e o aparelho foi registrado de novo: id novo, e a época de novo 3. O caixa seguia com "Este caixa já está aberto por Caio Amostra desde
 * 20/12 às 11:47", e as vendas novas continuavam a cadeia do registro anterior.
 */
describe('registro novo do aparelho', () => {
  it('tira o turno e a cadeia do registro anterior, mesmo com o mesmo caixa e a mesma época, sem apagar a fila', async () => {
    const store = await openStore()
    const old = await openCashSession(store, { operator: caio, openingCents: 10_000, registerId: 'r1', deviceEpoch: 3 })
    await sealPending(store, { deviceId: 'd-antigo', registerId: 'r1', deviceEpoch: 3 })
    expect(await store.getMeta(CHAIN_META)).toMatchObject({ deviceEpoch: 3, seq: 1 })

    expect(await startNewRegistration(store, 'd-antigo', 'd-antigo')).toBe(false)
    expect(await startNewRegistration(store, undefined, 'd-antigo')).toBe(false)
    expect((await loadCashSession(store))?.id).toBe(old.id)

    expect(await startNewRegistration(store, 'd-antigo', 'd-novo')).toBe(true)
    expect(await loadCashSession(store)).toBeNull()
    expect(await store.getMeta<{ id: string }[]>(RETIRED_SESSIONS_META)).toEqual([expect.objectContaining({ id: old.id })])
    // A abertura do turno antigo continua na fila, com o selo do registro anterior.
    expect((await store.pendingSummary()).count).toBe(1)
    expect((await store.outbox())[0].seal).toMatchObject({ deviceId: 'd-antigo', seq: 1 })

    // O turno novo sela a partir do 1 com o aparelho novo, em vez de continuar a cadeia do anterior.
    await openCashSession(store, { operator: { id: 'marta', name: 'Marta Exemplo' }, openingCents: 5_000, registerId: 'r1', deviceEpoch: 3 })
    await sealPending(store, { deviceId: 'd-novo', registerId: 'r1', deviceEpoch: 3 })
    expect((await store.outbox())[1].seal).toMatchObject({ deviceId: 'd-novo', seq: 1, prevHash: null })
  })

  it('a cadeia recomeça pelo id do aparelho, mesmo se a subida do registro anterior selar depois da troca (corrida com o PdvShell)', async () => {
    const store = await openStore()
    await openCashSession(store, { operator: caio, openingCents: 10_000, registerId: 'r1', deviceEpoch: 3 })
    await startNewRegistration(store, 'd-antigo', 'd-novo')
    // Uma rodada de subida que já tinha lido o aperto de mão antigo sela depois do reset, com o aparelho antigo.
    await sealPending(store, { deviceId: 'd-antigo', registerId: 'r1', deviceEpoch: 3 })
    expect(await store.getMeta(CHAIN_META)).toMatchObject({ deviceId: 'd-antigo', seq: 1 })
    await openCashSession(store, { operator: { id: 'marta', name: 'Marta Exemplo' }, openingCents: 5_000, registerId: 'r1', deviceEpoch: 3 })
    await sealPending(store, { deviceId: 'd-novo', registerId: 'r1', deviceEpoch: 3 })
    expect((await store.outbox()).at(-1)!.seal).toMatchObject({ deviceId: 'd-novo', seq: 1, prevHash: null })
  })
})
