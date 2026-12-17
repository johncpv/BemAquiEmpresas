import { lazy } from 'react'

// MKT-00n: telas de Canais de venda carregadas sob demanda (o bundle principal está no limite do precache do PWA, 4 MiB).
export const ChannelAccountPage = lazy(() => import('./ChannelAccountPage').then((m) => ({ default: m.ChannelAccountPage })))
export const ChannelHealthPage = lazy(() => import('./ChannelHealthPage').then((m) => ({ default: m.ChannelHealthPage })))
export const ChannelHeldPage = lazy(() => import('./ChannelHeldPage').then((m) => ({ default: m.ChannelHeldPage })))
export const ChannelListingPage = lazy(() => import('./ChannelListingPage').then((m) => ({ default: m.ChannelListingPage })))
export const ChannelListingsPage = lazy(() => import('./ChannelListingsPage').then((m) => ({ default: m.ChannelListingsPage })))
export const ChannelOrdersPage = lazy(() => import('./ChannelOrdersPage').then((m) => ({ default: m.ChannelOrdersPage })))
export const ChannelPayoutPage = lazy(() => import('./ChannelPayoutPage').then((m) => ({ default: m.ChannelPayoutPage })))
export const ChannelPayoutsPage = lazy(() => import('./ChannelPayoutsPage').then((m) => ({ default: m.ChannelPayoutsPage })))
export const ChannelPendingsPage = lazy(() => import('./ChannelPendingsPage').then((m) => ({ default: m.ChannelPendingsPage })))
export const ChannelResultPage = lazy(() => import('./ChannelResultPage').then((m) => ({ default: m.ChannelResultPage })))
export const ChannelIncidentsPage = lazy(() => import('./ChannelIncidentsPage').then((m) => ({ default: m.ChannelIncidentsPage })))
export const ChannelOrderIncidents = lazy(() => import('./ChannelOrderIncidents').then((m) => ({ default: m.ChannelOrderIncidents })))
// MKT-06a: ficha do anúncio (nova e detalhe).
export const ListingDraftNewPage = lazy(() => import('./ListingDraftNewPage').then((m) => ({ default: m.ListingDraftNewPage })))
export const ListingDraftPage = lazy(() => import('./ListingDraftPage').then((m) => ({ default: m.ListingDraftPage })))
// MKT-06g: publicar vários.
export const ListingBatchPage = lazy(() => import('./ListingBatchPage').then((m) => ({ default: m.ListingBatchPage })))
