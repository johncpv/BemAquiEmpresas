import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '../lib/zod'
import '../styles/tokens.css'
import '../index.css'
import { AppProviders } from '@/api/AppProviders'
import { PublicDemoBanner } from '@/components/ui/demo-banner'
import { PublicSandboxBanner } from '@/components/ui/sandbox-banner'
import { registerPdvServiceWorker } from '@/pdv/app-update'
import { initInstallPrompt } from '@/pdv/install-prompt'
import { bootPdv } from './boot'
import { PdvApp } from './PdvApp'

/**
 * Entrada do app do caixa (/pdv/, OFF-01 CA 1): build e service worker próprios, separados do backoffice e do /fab. Abre o armazenamento local
 * uma vez, antes do React, e registra o service worker do /pdv (só no build).
 */
const boot = bootPdv()
registerPdvServiceWorker()
// PDV-16 CA 5: o convite de instalação do navegador fica guardado; só aparece quando alguém toca em "Instalar".
initInstallPrompt()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <AppProviders>
      {/* INT-12a CA 18: faixa da empresa de teste também no caixa. */}
      <PublicSandboxBanner />
      {/* DEMO-02 CA 12: e a do ambiente de demonstração. */}
      <PublicDemoBanner />
      <PdvApp boot={boot} />
    </AppProviders>
  </StrictMode>,
)
