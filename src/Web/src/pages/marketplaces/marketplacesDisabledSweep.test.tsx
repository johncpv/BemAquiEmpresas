import { screen, waitFor } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { ModuleGate } from '@/pages/ModuleGate'
import { buildNavigation, type PermissionModule } from '@/navigation/modules'
import { NavigationContext, type NavigationValue } from '@/navigation/navigation-context'
import { router } from '@/router'
import { renderWithRouter } from '@/test-utils'
import { normalizeRoute } from '@/help/resolve'

const DESCRIPTION = 'Canais de venda conecta a sua conta de marketplace, traz os pedidos para o sistema e mantém estoque e preço.'

/** Tenant sem o módulo (todos os de hoje): o módulo vem oculto e não liberado em /me/permissions. */
const off: PermissionModule[] = [
  { code: 'marketplaces', name: 'Canais de venda', area: 'Loja', released: false, enabled: false, actions: [], hidden: true, description: DESCRIPTION },
  { code: 'finance', name: 'Financeiro', area: 'Financeiro', released: true, enabled: true, actions: ['view'] },
]
const navigation: NavigationValue = { ...buildNavigation(off, true), tenantName: 'Empresa A', status: 'ready', isOwner: true, retry: () => undefined, vocabulary: {}, areaLabels: {} }

/**
 * Varredura única "módulo desligado, nada muda" no front (MKT-00a CA 1): uma tabela de casos. Cada história seguinte acrescenta o seu caso.
 */
const CASES: { name: string; check: () => void | Promise<void> }[] = [
  {
    name: 'menu e busca: o módulo não aparece (nem as abas)',
    check: () => {
      const visible = navigation.areas.flatMap((a) => a.modules).map((m) => m.code)
      expect(visible).not.toContain('marketplaces')
      expect(navigation.areas.map((a) => a.key)).not.toContain('Loja')
    },
  },
  {
    name: 'ajuda do menu: o módulo oculto não entra na lista',
    check: () => {
      const listed = navigation.areas.flatMap((a) => a.modules).filter((m) => !m.hidden)
      expect(listed.map((m) => m.code)).toEqual(['finance'])
    },
  },
  {
    name: 'toda tela de /app/canais/* e o cartão das Integrações mostram a tela padrão de não liberado',
    check: async () => {
      const routes = Object.keys(router.routesById).filter((r) => r.startsWith('/app/canais') || r === '/app/configuracoes/integracoes/canais')
      expect(routes.map(normalizeRoute).sort()).toEqual(expect.arrayContaining(['/app/canais/contas', '/app/canais/contas/$id', '/app/canais/contas/retorno', '/app/canais/anuncios/novo', '/app/canais/fichas/$id', '/app/canais/publicar-varios', '/app/canais/inicio', '/app/canais/repasses', '/app/canais/repasses/$id', '/app/canais/resultado', '/app/canais/saude', '/app/canais/visao-geral', '/app/configuracoes/integracoes/canais']))
      renderWithRouter(() => (
        <NavigationContext.Provider value={navigation}>
          <ModuleGate code="marketplaces"><p>conteúdo da tela</p></ModuleGate>
        </NavigationContext.Provider>
      ))
      await waitFor(() => expect(document.body.textContent).not.toBe(''))
      expect(screen.getByText('Funcionalidade não liberada nessa versão do sistema.')).not.toBeNull()
      expect(screen.getByText(DESCRIPTION)).not.toBeNull()
      expect(screen.queryByText('conteúdo da tela')).toBeNull()
    },
  },
]

describe('módulo desligado, nada muda (MKT-00a CA 1)', () => {
  it.each(CASES)('$name', async ({ check }) => { await check() })
})
