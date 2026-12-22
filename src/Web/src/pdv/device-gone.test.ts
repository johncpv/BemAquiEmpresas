import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/api/http'
import { deviceGoneOf, handshakeRefusal, onDeviceGone, reportDeviceError } from './device-gone'

const refused = (status: number, code: string) => new ApiError(status, { detail: 'recusado', code })

/**
 * 22/12 (teste do John na vitrine do supermercado): depois da restauração das 3h, o servidor não conhecia mais o aparelho, e o caixa seguia com o turno
 * velho. Bloqueado, trocado ou desconhecido do servidor depois de já ter sido caixa: "Este aparelho não está mais ligado a este caixa." e o registro.
 */
describe('aparelho que não é mais o caixa ativo', () => {
  it('reconhece bloqueado, trocado e desconhecido do servidor; o resto não', () => {
    expect(deviceGoneOf(refused(401, 'device_revoked'))).toBe('revoked')
    // O aperto de mão responde 403 ao aparelho bloqueado ou vencido (PosSyncService).
    expect(deviceGoneOf(refused(403, 'device_revoked'))).toBe('revoked')
    expect(deviceGoneOf(refused(403, 'device_replaced'))).toBe('replaced')
    expect(deviceGoneOf(refused(401, 'device_not_registered'))).toBe('unregistered')
    expect(deviceGoneOf(refused(401, 'device_clock_skew'))).toBeNull()
    expect(deviceGoneOf(refused(403, 'forbidden'))).toBeNull()
    expect(deviceGoneOf(refused(0, 'offline'))).toBeNull()
    expect(deviceGoneOf(new Error('rede'))).toBeNull()
  })

  it('no aperto de mão, pede o novo registro quando o aparelho já foi caixa aqui; o aparelho novo continua "ainda não é um caixa"', () => {
    // O caso da vitrine: o banco foi restaurado e o servidor não conhece mais o aparelho, que tem o aperto de mão guardado.
    expect(handshakeRefusal(refused(401, 'device_not_registered'), true)).toBe('blocked')
    expect(handshakeRefusal(refused(401, 'device_not_registered'), false)).toBe('unregistered')
    // Trocado por outro aparelho no mesmo caixa: antes caía no erro genérico "Não foi possível conferir o aparelho.".
    expect(handshakeRefusal(refused(403, 'device_replaced'), false)).toBe('blocked')
    expect(handshakeRefusal(refused(403, 'device_revoked'), false)).toBe('blocked')
    expect(handshakeRefusal(refused(500, 'internal'), true)).toBeNull()
  })

  it('a sincronização em segundo plano avisa a tela do caixa só nos erros do aparelho', () => {
    const listener = vi.fn()
    const off = onDeviceGone(listener)
    expect(reportDeviceError(refused(403, 'device_replaced'))).toBe(true)
    expect(reportDeviceError(refused(0, 'offline'))).toBe(false)
    expect(listener).toHaveBeenCalledTimes(1)
    expect(listener).toHaveBeenCalledWith('replaced')
    off()
    expect(reportDeviceError(refused(401, 'device_revoked'))).toBe(true)
    expect(listener).toHaveBeenCalledTimes(1)
  })
})
