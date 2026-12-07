import { describe, expect, it } from 'vitest'
import type { PartnerPendingOperationRow } from '@/api/generated/model'
import { batchSummary, MAX_BATCH, rejectError, remainingText, selectable, statusTone } from './partner-pending'

const money = (v: number) => `R$ ${v.toFixed(2)}`

const row = (over: Partial<PartnerPendingOperationRow> = {}): PartnerPendingOperationRow => ({
  id: crypto.randomUUID(), appId: crypto.randomUUID(), clientId: 'app-teste', appName: 'App Teste', receivableId: crypto.randomUUID(), receivableNumber: 'REC-2026-0001',
  externalId: 'fat-1', kind: 'settle', kindLabel: 'Baixa', amount: 100, reason: 'daily_count', reasonText: 'Passou da quantidade de baixas do dia', status: 'pending_approval',
  statusLabel: 'Aguardando aprovação', requestedAt: '2026-12-07T12:00:00Z', decidedAt: null, decidedByName: null, decisionText: null, rejectCode: null, note: null,
  notExecutedCode: null, remainingCount: 0, remainingAmount: 0, ...over,
})

describe('baixas de aplicativos (INT-18)', () => {
  it('a recusa pede o código da lista e o texto interno de até 300 caracteres (CA 9)', () => {
    expect(rejectError('', 'texto')).toBe('Escolha o motivo que vai ao aplicativo.')
    expect(rejectError('qualquer', 'texto')).toBe('Escolha o motivo que vai ao aplicativo.')
    expect(rejectError('duplicate', '   ')).toBe('Escreva o motivo interno da recusa.')
    expect(rejectError('duplicate', 'x'.repeat(301))).toBe('O motivo interno tem no máximo 300 caracteres.')
    expect(rejectError('duplicate', 'Já baixado no extrato')).toBeNull()
  })

  it('o lote só leva as que aguardam, até 100 (CA 8)', () => {
    const rows = [row({ status: 'approved' }), ...Array.from({ length: MAX_BATCH + 5 }, () => row())]
    const ids = selectable(rows)
    expect(ids).toHaveLength(MAX_BATCH)
    expect(ids).not.toContain(rows[0].id)
  })

  it('o resumo do lote conta as aprovadas e lista as que não passaram (CA 8)', () => {
    expect(batchSummary([{ id: 'a', status: 'approved', message: null }]).text).toBe('1 operação aprovada.')
    const mixed = batchSummary([{ id: 'a', status: 'approved', message: null }, { id: 'b', status: 'approved', message: null }, { id: 'c', status: 'not_executed', message: 'O título mudou.' }])
    expect(mixed.text).toBe('2 operações aprovadas; 1 não passou.')
    expect(mixed.failures.map((f) => f.id)).toEqual(['c'])
  })

  it('o que falta do teto e a cor da situação (CA 18)', () => {
    expect(remainingText(row({ remainingCount: 2, remainingAmount: 300 }), money)).toBe('Restam 2 baixas e R$ 300.00 hoje')
    expect(remainingText(row({ remainingCount: 1, remainingAmount: null }), money)).toBe('Restam 1 baixa hoje')
    expect(remainingText(row({ remainingCount: null, remainingAmount: null }), money)).toBeNull()
    expect(statusTone('pending_approval')).toBe('warn')
    expect(statusTone('not_executed')).toBe('crit')
    expect(statusTone('rejected')).toBe('neutral')
  })
})
