import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './lib/zod'
import { installPreloadErrorListener } from './lib/chunk-reload'
import './styles/tokens.css'
import './index.css'
import { AppProviders } from './api/AppProviders'
import { App } from './App'

installPreloadErrorListener()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <AppProviders>
      <App />
    </AppProviders>
  </StrictMode>,
)
