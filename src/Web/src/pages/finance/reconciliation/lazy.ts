import { lazy } from 'react'

// BNK-05b: carregada sob demanda (o bundle principal está no limite do precache do PWA).
export const ReconciliationPage = lazy(() => import('./ReconciliationPage').then((m) => ({ default: m.ReconciliationPage })))
