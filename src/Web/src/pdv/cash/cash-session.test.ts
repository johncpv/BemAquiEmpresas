import { IDBFactory, IDBKeyRange } from 'fake-indexeddb'
import { describe, expect, it } from 'vitest'
import { emptyCatalog } from '@/pdv/local-store/catalog-types'
import { DexieLocalStore } from '@/pdv/local-store/dexie-local-store'
import { acquireWriterLock, InMemoryLockManager, writerLockName } from '@/pdv/local-store/writer-lock'
import {
  adoptReopenedSession, cashAlert, cashBlocked, cashKeptCents, checkMovement, confirmCashCount, drawerCents, lastOpeningCents, loadCashSession, openCashSession,
  endShiftBySupervisor, foreignOpenSession, openedByOtherMessage, since, startCashCount,
  recordMovement, recordSaleInSession, RETIRED_SESSIONS_META, retireStaleSession,
} from './cash-session'

/** CX-01 no aparelho: abertura, sangria e suprimento gravados com o evento na fila; alerta e teto (CA 7 e 8); a validação nunca revela o saldo (CA 4). */
async function openStore() {
  const lock = await acquireWriterLock(writerLockName('caixa'), new InMemoryLockManager())
  const store = await DexieLocalStore.open({ dbName: `caixa-${Math.random()}`, lock, indexedDB: new IDBFactory(), IDBKeyRange, attempts: 1 })
  await store.replaceCatalog({ schemaVersion: 1, cursor: '1', storeId: 'loja', storeName: 'Loja' }, emptyCatalog(), '2026-11-18T10:00:00Z')
  return store
}

const ana = { id: 'ana', name: 'Ana' }
// Hora local do aparelho (o CI roda em UTC): a mensagem mostra a hora do relógio da loja.
const at = (hhmm: string) => {
  const [h, m] = hhmm.split(':').map(Number)
  return new Date(2026, 10, 18, h, m)
}

describe('sessão de caixa no aparelho (CX-01)', () => {
  it('abre com o fundo de troco, grava o evento junto e guarda o fundo como padrão da próxima (CA 1)', async () => {
    const store = await openStore()
    expect(await loadCashSession(store)).toBeNull()
    const session = await openCashSession(store, { operator: ana, openingCents: 15_000, registerId: 'r1', deviceEpoch: 2 }, at('08:02'))
    expect(session.operatorId).toBe('ana')
    expect(session.movements).toHaveLength(1)
    expect((await loadCashSession(store))?.id).toBe(session.id)
    expect(await lastOpeningCents(store)).toBe(15_000)
    expect((await store.pendingSummary()).count).toBe(1)
    await expect(openCashSession(store, { operator: ana, openingCents: 0, registerId: 'r1', deviceEpoch: 2 })).rejects.toThrow('O caixa já está aberto.')
    expect((await store.pendingSummary()).count).toBe(1)
  })

  it('outro operador vê quem abriu e desde quando (CA 2); o marcador provisório da PDV-02 não vale como turno', async () => {
    const store = await openStore()
    await store.setMeta('cash.session', { openedAt: '2026-11-18T10:00:00Z', operatorId: 'ana' })
    expect(await loadCashSession(store)).toBeNull()
    const session = await openCashSession(store, { operator: ana, openingCents: 0, registerId: 'r1', deviceEpoch: 1 }, at('08:02'))
    expect(openedByOtherMessage(session, 'rui', at('17:30'))).toBe('Este caixa já está aberto por Ana desde 08:02.')
    // PDV-18: turno que ficou aberto de um dia para o outro mostra também o dia.
    expect(since(at('08:02').toISOString(), new Date(2026, 10, 19, 7, 0))).toBe('18/11 às 08:02')
    expect(openedByOtherMessage(session, 'ana')).toBeNull()
  })

  it('PDV-18: o supervisor encerra o turno de outro operador; o evento leva a aprovação e a contagem, e o caixa fica livre para abrir', async () => {
    const store = await openStore()
    const session = await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 2 }, at('08:02'))
    const cash = new Set(['cash'])
    const input = {
      shift: { id: session.id }, operator: { id: 'rui', name: 'Rui' }, supervisorId: 'sara', approvalId: 'ap1', reason: 'Operador foi embora sem fechar',
      lines: [{ methodId: 'cash', countedCents: 31_200, denominations: null }], keptCents: 10_000, cashMethodIds: cash,
    }
    await expect(endShiftBySupervisor(store, { ...input, keptCents: 40_000 })).rejects.toThrow('O fundo que fica não pode passar do dinheiro contado.')
    expect((await loadCashSession(store))?.id).toBe(session.id)

    expect(await endShiftBySupervisor(store, input, at('17:30'))).toEqual({ depositCents: 21_200, keptCents: 10_000 })
    expect(await loadCashSession(store)).toBeNull()
    expect(await lastOpeningCents(store)).toBe(10_000)
    const sent = (await store.outbox()).map((e) => e.payload as Record<string, unknown>).find((p) => p.type === 'CashSessionEndedBySupervisor')
    expect(sent).toMatchObject({ sessionId: session.id, operatorId: 'rui', authorizedBy: 'sara', approvalId: 'ap1', reason: 'Operador foi embora sem fechar', keptCents: 10_000 })
    expect(sent?.lines).toEqual([{ methodId: 'cash', countedCents: 31_200, denominations: null }])
    // O operador seguinte abre o turno dele.
    expect((await openCashSession(store, { operator: { id: 'rui', name: 'Rui' }, openingCents: 10_000, registerId: 'r1', deviceEpoch: 2 })).operatorId).toBe('rui')
  })

  it('PDV-18: o turno aberto no servidor por um aparelho anterior bloqueia; o desta época, o já encerrado e o já retomado não', async () => {
    const store = await openStore()
    const open = { id: 's-antigo', operatorId: 'caio', operatorName: 'Caio', openedAt: '2026-11-18T11:47:00Z', deviceEpoch: 3 }
    expect(await foreignOpenSession(store, null, 4)).toBeNull()
    expect(await foreignOpenSession(store, open, 3)).toBeNull()
    expect(await foreignOpenSession(store, open, 4)).toEqual({ id: 's-antigo', operatorName: 'Caio', openedAt: open.openedAt, local: false })
    await endShiftBySupervisor(store, {
      shift: { id: 's-antigo' }, operator: ana, supervisorId: 'sara', approvalId: 'ap1', reason: 'Aparelho do caixa foi trocado', lines: [{ methodId: null, countedCents: 0, denominations: null }],
      keptCents: 0, cashMethodIds: new Set(),
    })
    // O aperto de mão guardado ainda diz que o turno está aberto: não bloqueia de novo.
    expect(await foreignOpenSession(store, open, 4)).toBeNull()
  })

  it('sangria e suprimento exigem valor e motivo, e nunca recusam por passar do dinheiro calculado (CA 4 e 5)', async () => {
    expect(checkMovement(0, 'Banco')).toEqual({ ok: false, field: 'amount', message: 'Informe um valor maior que zero.' })
    expect(checkMovement(null, 'Banco').ok).toBe(false)
    expect(checkMovement(1_000, '   ')).toEqual({ ok: false, field: 'reason', message: 'Informe o motivo.' })
    expect(checkMovement(1_000, 'x'.repeat(201)).ok).toBe(false)
    expect(checkMovement(1_000, '  Depósito  ')).toEqual({ ok: true, amountCents: 1_000, reason: 'Depósito' })

    const store = await openStore()
    await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 1 })
    // Acima do calculado (R$ 100,00): aceita, marcada, sem mensagem nenhuma sobre o saldo.
    const drop = await recordMovement(store, { kind: 'CashOut', amountCents: 50_000, reason: 'Depósito no banco', operator: ana })
    expect(drop.movement.aboveExpected).toBe(true)
    const supply = await recordMovement(store, { kind: 'CashIn', amountCents: 5_000, reason: 'Troco', operator: ana })
    expect(supply.movement.aboveExpected).toBe(false)
    expect(supply.session.movements.map((m) => m.kind)).toEqual(['Opening', 'CashOut', 'CashIn'])
    expect(supply.session.movements.every((m) => m.operatorId === 'ana')).toBe(true)
    expect((await store.pendingSummary()).count).toBe(3)
    await expect(recordMovement(store, { kind: 'CashOut', amountCents: 100, reason: '', operator: ana })).rejects.toThrow('Informe o motivo.')
    expect((await store.pendingSummary()).count).toBe(3)
  })

  it('conta a venda e o dinheiro que fica na gaveta; avisa acima do limite (CA 7) e bloqueia o Dinheiro acima do teto (CA 8)', async () => {
    const store = await openStore()
    await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 1 })
    const tenders = [
      { status: 'Captured' as const, methodType: 'Cash', amountCents: 90_000 },
      { status: 'Captured' as const, methodType: 'Credit', amountCents: 50_000 },
      { status: 'Failed' as const, methodType: 'Cash', amountCents: 70_000 },
    ]
    expect(cashKeptCents(tenders)).toBe(90_000)
    const session = (await recordSaleInSession(store, tenders))!
    expect(session.salesCount).toBe(1)
    expect(drawerCents(session)).toBe(100_000)

    const limits = { alertCents: 100_000, ceilingCents: 150_000 }
    expect(cashAlert(session, limits)).toBeNull()
    const more = (await recordSaleInSession(store, [{ status: 'Captured', methodType: 'Cash', amountCents: 40_000 }]))!
    expect(cashAlert(more, limits)).toBe('Dinheiro em caixa acima de R$ 1.000,00. Faça uma sangria.')
    expect(cashBlocked(more, limits)).toBeNull()
    expect(cashAlert(more, { alertCents: null, ceilingCents: null })).toBeNull()

    const full = (await recordSaleInSession(store, [{ status: 'Captured', methodType: 'Cash', amountCents: 10_001 }]))!
    expect(cashBlocked(full, limits)).toBe('Dinheiro em caixa acima de R$ 1.500,00. Faça uma sangria para receber em dinheiro.')
    const after = await recordMovement(store, { kind: 'CashOut', amountCents: 100_000, reason: 'Cofre', operator: ana })
    expect(cashBlocked(after.session, limits)).toBeNull()
    expect(cashAlert(after.session, limits)).toBeNull()
  })

  it('fechar caixa (CX-02): o turno entra em contagem uma vez e o aparelho apaga o dinheiro calculado (conferência cega, CA 1 e 3)', async () => {
    const store = await openStore()
    await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 1 })
    await recordSaleInSession(store, [{ status: 'Captured', methodType: 'Cash', amountCents: 25_000 }])
    const counting = await startCashCount(store, ana)
    expect(counting.counting).toBe(true)
    expect(counting.cashSalesCents).toBe(0)
    expect((await loadCashSession(store))?.cashSalesCents).toBe(0)
    await startCashCount(store, ana)
    const events = (await store.outbox()).map((e) => (e.payload as { type: string }).type)
    expect(events.filter((t) => t === 'CashCountStarted')).toHaveLength(1)
  })

  it('confirmar a contagem grava o contado e o recolhimento, sem esperado, e encerra o turno (CA 2, 4 e 12)', async () => {
    const store = await openStore()
    await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 1 })
    await recordSaleInSession(store, [{ status: 'Captured', methodType: 'Cash', amountCents: 25_000 }])
    await startCashCount(store, ana)
    const cashIds = new Set(['dinheiro'])
    const lines = [{ methodId: 'dinheiro', countedCents: 35_300 }, { methodId: 'debito', countedCents: 4_000 }]
    await expect(confirmCashCount(store, { operator: ana, lines, keptCents: 40_000, cashMethodIds: cashIds })).rejects.toThrow('O fundo que fica não pode passar do dinheiro contado.')
    const result = await confirmCashCount(store, { operator: ana, lines, keptCents: 10_000, cashMethodIds: cashIds })
    expect(result.depositCents).toBe(25_300)
    expect(await loadCashSession(store)).toBeNull()
    expect(await lastOpeningCents(store)).toBe(10_000)
    const counted = (await store.outbox()).map((e) => e.payload as Record<string, unknown>).find((p) => p.type === 'CashCounted')!
    expect(counted).toMatchObject({ keptCents: 10_000, salesCount: 1 })
    expect(Object.keys(counted).sort()).toEqual(['at', 'countId', 'depositMovementId', 'keptCents', 'lines', 'operatorId', 'salesCount', 'sessionId', 'type'])
    expect(JSON.stringify(counted)).not.toMatch(/expected|difference/i)
  })

  it('retoma a sessão reaberta na retaguarda uma vez só (CA 10)', async () => {
    const store = await openStore()
    const opened = await openCashSession(store, { operator: ana, openingCents: 10_000, registerId: 'r1', deviceEpoch: 1 })
    await startCashCount(store, ana)
    await confirmCashCount(store, { operator: ana, lines: [{ methodId: null, countedCents: 10_000 }], keptCents: 10_000, cashMethodIds: new Set() })
    const reopened = { id: opened.id, operatorId: 'ana', openedAt: opened.openedAt, openingCents: 10_000, reopenCount: 0 }
    expect(await adoptReopenedSession(store, reopened, 'Ana')).toBeNull()
    const back = await adoptReopenedSession(store, { ...reopened, reopenCount: 1 }, 'Ana')
    expect(back?.id).toBe(opened.id)
    expect((await loadCashSession(store))?.reopenCount).toBe(1)
  })

  it('o turno de um registro anterior do aparelho sai do caixa sem perder a fila: o caixa refeito abre normal (vitrine restaurada, 22/12)', async () => {
    const store = await openStore()
    // 20/12: o Caio abriu o turno com o aparelho na época 3 do caixa r1; a vitrine foi restaurada e o aparelho, registrado de novo, está na época 4.
    const old = await openCashSession(store, { operator: { id: 'caio', name: 'Caio Amostra' }, openingCents: 10_000, registerId: 'r1', deviceEpoch: 3 })
    await recordMovement(store, { kind: 'CashOut', amountCents: 2_000, reason: 'Depósito', operator: { id: 'caio', name: 'Caio Amostra' } })
    expect(await retireStaleSession(store, { registerId: 'r1', epoch: 3 })).toBeNull()
    expect((await loadCashSession(store))?.id).toBe(old.id)

    const retired = await retireStaleSession(store, { registerId: 'r1', epoch: 4 })
    expect(retired?.id).toBe(old.id)
    expect(await loadCashSession(store)).toBeNull()
    // A abertura e a sangria continuam na fila de saída e sobem (o servidor guarda o que não for deste aparelho em quarentena).
    expect((await store.pendingSummary()).count).toBe(2)
    expect(await store.getMeta<{ id: string }[]>(RETIRED_SESSIONS_META)).toEqual([expect.objectContaining({ id: old.id, operatorName: 'Caio Amostra' })])
    // O operador de agora abre o turno dele.
    expect((await openCashSession(store, { operator: ana, openingCents: 5_000, registerId: 'r1', deviceEpoch: 4 })).operatorId).toBe('ana')
    expect(await retireStaleSession(store, { registerId: 'r1', epoch: 4 })).toBeNull()
    // Outro caixa também é outro registro.
    expect((await retireStaleSession(store, { registerId: 'r2', epoch: 4 }))?.operatorId).toBe('ana')
  })

  it('o turno retomado da retaguarda (sem caixa nem época) é deste registro e fica', async () => {
    const store = await openStore()
    const reopened = { id: 's-reaberto', operatorId: 'ana', openedAt: '2026-11-18T10:00:00Z', openingCents: 10_000, reopenCount: 1 }
    expect((await adoptReopenedSession(store, reopened, 'Ana'))?.id).toBe('s-reaberto')
    expect(await retireStaleSession(store, { registerId: 'r1', epoch: 9 })).toBeNull()
    expect((await loadCashSession(store))?.id).toBe('s-reaberto')
  })
})
