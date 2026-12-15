import { render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { DemoBanner } from '@/components/ui/demo-banner'
import { DEMO_BANNER_TITLE } from '@/lib/demo'
import { SandboxChip } from './SandboxChip'
import { TENANT_KIND_OPTIONS } from './sandbox-rules'

describe('ambientes de demonstração (DEMO-02)', () => {
  afterEach(() => { document.title = '' })

  it('a faixa aparece na vitrine e no laboratório, com o papel, sem botão de fechar, e o título ganha "[DEMO] " (CA 12)', () => {
    document.title = 'Início'
    const { rerender } = render(<DemoBanner role="showcase" />)
    const banner = screen.getByRole('status')
    expect(banner.textContent).toContain(DEMO_BANNER_TITLE)
    expect(banner.textContent).toContain('Vitrine: volta ao estado inicial às 3h')
    expect(screen.queryByRole('button')).toBeNull()
    expect(document.title).toBe('[DEMO] Início')

    rerender(<DemoBanner role="lab" />)
    expect(screen.getByRole('status').textContent).toContain('Laboratório: os dados ficam guardados')

    rerender(<DemoBanner role={null} />)
    expect(screen.queryByRole('status')).toBeNull()
    expect(document.title).toBe('Início')
  })

  it('a lista da Plataforma filtra Demonstração e marca vitrine, laboratório e modelo com o ramo (pedido do PO de 15/12)', () => {
    expect(TENANT_KIND_OPTIONS.map((o) => o.label)).toContain('Demonstração')
    const { rerender } = render(<SandboxChip tenant={{ kind: 'Demo', demoRole: 'Showcase', demoBranch: 'industria' }} />)
    expect(screen.getByText('Vitrine · Indústria')).toBeTruthy()
    rerender(<SandboxChip tenant={{ kind: 'Demo', demoRole: 'Model', demoBranch: 'lanchonete' }} />)
    expect(screen.getByText('Modelo · Lanchonete')).toBeTruthy()
    rerender(<SandboxChip tenant={{ kind: 'Live' }} />)
    expect(screen.queryByText(/Vitrine|Modelo|Laboratório/)).toBeNull()
  })
})
