import { render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { SandboxBanner } from '@/components/ui/sandbox-banner'
import { isSandboxSkippedEmail, isTestApp, SANDBOX_BANNER_TEXT, SANDBOX_EMAIL_REASON } from '@/lib/sandbox'
import { canReleaseTo, ENVIRONMENTS } from './partner-apps/partner-app-rules'
import { SandboxChip } from './SandboxChip'
import { SANDBOX_HOST_BY_SERVER, sandboxHostPreview, sandboxKey, SANDBOX_KEY_REST, technicalContactMailto } from './sandbox-rules'

describe('empresa de teste (INT-12a)', () => {
  afterEach(() => { document.title = '' })

  it('a faixa aparece só na empresa de teste, sem botão de fechar, e o título da aba ganha "[TESTE] " (CA 18)', async () => {
    document.title = 'Início · BemAqui'
    const { rerender } = render(<SandboxBanner active />)
    expect(screen.getByRole('status').textContent).toBe(SANDBOX_BANNER_TEXT)
    expect(screen.queryByRole('button')).toBeNull()
    expect(document.title).toBe('[TESTE] Início · BemAqui')

    // Tela que troca o título depois: o prefixo volta, sem repetir.
    document.title = 'Clientes · BemAqui'
    await new Promise((r) => setTimeout(r, 0))
    expect(document.title).toBe('[TESTE] Clientes · BemAqui')

    rerender(<SandboxBanner active={false} />)
    expect(screen.queryByRole('status')).toBeNull()
    expect(document.title).toBe('Clientes · BemAqui')
  })

  it('empresa real: sem faixa e o título não muda', () => {
    document.title = 'Início'
    render(<SandboxBanner active={false} />)
    expect(screen.queryByText(SANDBOX_BANNER_TEXT)).toBeNull()
    expect(document.title).toBe('Início')
  })

  it('chip "Teste" só na empresa de teste (CA 7 e 25)', () => {
    const { rerender } = render(<SandboxChip tenant={{ isSandbox: true }} />)
    expect(screen.getByText('Teste')).toBeTruthy()
    rerender(<SandboxChip tenant={{ isSandbox: false }} />)
    expect(screen.queryByText('Teste')).toBeNull()
  })

  it('chave com o prefixo fixo e endereço montado pelo servidor (CA 4 e 5)', () => {
    expect(sandboxKey(' Parceiro-a ')).toBe('sbx-parceiro-a')
    expect(SANDBOX_KEY_REST.test('parceiro-a')).toBe(true)
    expect(SANDBOX_KEY_REST.test('-a')).toBe(false)
    expect(SANDBOX_KEY_REST.test('a'.repeat(28))).toBe(false)
    expect(sandboxHostPreview('parceiro-a')).toBe(SANDBOX_HOST_BY_SERVER)
    expect(sandboxHostPreview('parceiro-a', 'sandbox.exemplo.com.br')).toBe('sbx-parceiro-a.sandbox.exemplo.com.br')
  })

  it('o e-mail ao contato técnico leva o endereço e nenhum segredo', () => {
    const href = decodeURIComponent(technicalContactMailto('dev@exemplo.invalid', 'App X', 'sbx-a.sandbox.exemplo.com.br'))
    expect(href).toMatch(/^mailto:dev@exemplo\.invalid\?/)
    expect(href).toContain('https://sbx-a.sandbox.exemplo.com.br')
    expect(href).not.toMatch(/bqa_|segredo:/i)
  })

  it('credencial por ambiente e liberação por tipo de empresa (CA 25 e 26)', () => {
    expect(ENVIRONMENTS.map((e) => e.scope)).toEqual(['Vale só em empresa de teste.', 'Vale só em empresa real.'])
    expect(canReleaseTo('Testing', true)).toBe(true)
    expect(canReleaseTo('Certifying', false)).toBe(false)
    expect(canReleaseTo('Homologated', false)).toBe(true)
    expect(canReleaseTo('Suspended', true)).toBe(false)
  })

  it('chip "Em teste" e e-mail barrado no registro (CA 14 e 19)', () => {
    expect(isTestApp('Testing') && isTestApp('Certifying')).toBe(true)
    expect(isTestApp('Homologated')).toBe(false)
    expect(isSandboxSkippedEmail('Skipped', SANDBOX_EMAIL_REASON)).toBe(true)
    expect(isSandboxSkippedEmail('Skipped', 'Tenant suspenso')).toBe(false)
  })
})
