import { type ReactNode, useCallback, useEffect, useMemo, useState, useSyncExternalStore } from 'react'
import { onUpdatePending, UPDATE_PENDING_MESSAGE } from '@/pdv/app-update'
import { createCatalogSource } from '@/pdv/catalog-source'
import type { LocalStore, PendingSummary } from '@/pdv/local-store/local-store'
import { PdvContext, type PdvContextValue } from '@/pdv/pdv-context'
import { statusView } from '@/pdv/status-bar'
import { reportDeviceError } from '@/pdv/device-gone'
import { uploadDeviceEvents, uploadIssue as issueOf } from '@/pdv/sync/device-upload'
import { ensurePersistence, INSTALL_BY_MENU_HINT, PERSIST_DENIED_MESSAGE } from '@/pdv/storage-persistence'
import { canInstall, dismissInstallNotice, installNoticeDismissed, onInstallChange, promptInstall } from '@/pdv/install-prompt'
import { PdvHelp } from './PdvHelp'
import { PdvStatusBar } from './PdvStatusBar'
import { useOnline } from '@/pdv/use-online'
import { CLOCK_META, type OfflineClock, windowState, type WindowState } from '@/pdv/offline/offline-window'
import { windowHoursOf } from '@/pdv/offline/offline-access'

const POLL_MS = 15_000
/** OFF-02: a fila de saída sobe ao abrir, quando a rede volta e a cada 20 s (local-first: a venda nunca espera a rede). */
const UPLOAD_MS = 20_000

/**
 * Casca do app do caixa: a faixa de estado fixa no topo (CA 13), o aviso de atualização que espera a troca de turno (CA 3), o aviso de
 * armazenamento não persistente (CA 5) e a ajuda. Dá o `LocalStore` para as telas pelo `PdvContext`.
 */
export function PdvShell({ store, children }: { store: LocalStore; children: ReactNode }) {
  const online = useOnline()
  const [pending, setPending] = useState<PendingSummary>({ count: 0, oldestAt: null })
  const [tick, setTick] = useState(0)
  const [now, setNow] = useState(() => new Date())
  const [helpOpen, setHelpOpen] = useState(false)
  const [updatePending, setUpdatePending] = useState(false)
  const [persistDenied, setPersistDenied] = useState(false)
  // PDV-16 CA 5: "Agora não" esconde o aviso até o dia seguinte; instalar confere o armazenamento de novo.
  const [noticeDismissed, setNoticeDismissed] = useState(() => installNoticeDismissed())
  const installable = useSyncExternalStore(onInstallChange, canInstall, () => false)
  const install = useCallback(async () => {
    if ((await promptInstall()) !== 'accepted') return
    const status = await ensurePersistence(store).catch(() => 'denied' as const)
    setPersistDenied(status === 'denied')
  }, [store])
  const [uploadIssue, setUploadIssue] = useState<string | null>(null)
  const [syncWindow, setSyncWindow] = useState<WindowState | null>(null)

  const refreshStatus = useCallback(() => { setNow(new Date()); setTick((t) => t + 1) }, [])

  useEffect(() => {
    let alive = true
    void store.pendingSummary().then((p) => { if (alive) setPending(p) }).catch(() => { /* a faixa fica com o último valor */ })
    return () => { alive = false }
  }, [store, tick, online])

  // OFF-03 CA 9, 10 e 14: a janela sem sincronizar, contada do último horário do servidor guardado no aparelho.
  useEffect(() => {
    let alive = true
    void store.getMeta<OfflineClock>(CLOCK_META).then((clock) => { if (alive) setSyncWindow(windowState(clock, windowHoursOf(store), new Date())) }).catch(() => undefined)
    return () => { alive = false }
  }, [store, tick, online])

  useEffect(() => {
    const timer = setInterval(refreshStatus, POLL_MS)
    return () => clearInterval(timer)
  }, [refreshStatus])

  useEffect(() => {
    if (!online) return
    let running = false
    const run = async () => {
      if (running) return
      running = true
      try {
        const result = await uploadDeviceEvents(store)
        setUploadIssue(null)
        if (result && result.sent > 0) refreshStatus()
      } catch (e) {
        setUploadIssue(issueOf(e))
        // Aparelho bloqueado, trocado ou desconhecido do servidor: a tela do caixa pede o novo registro (a fila continua guardada).
        reportDeviceError(e)
      } finally {
        running = false
      }
    }
    const first = setTimeout(() => void run(), 1_000)
    const timer = setInterval(() => void run(), UPLOAD_MS)
    return () => {
      clearTimeout(first)
      clearInterval(timer)
    }
  }, [online, store, refreshStatus])

  useEffect(() => onUpdatePending(setUpdatePending), [])

  useEffect(() => {
    let alive = true
    void ensurePersistence(store).then((s) => { if (alive) setPersistDenied(s === 'denied') }).catch(() => { /* sem a API: nada a avisar */ })
    return () => { alive = false }
  }, [store])

  const catalog = store.catalogState()
  const view = statusView({ online, pendingCount: pending.count, oldestPendingAt: pending.oldestAt, lastSyncAt: catalog?.syncedAt ?? null, offlineWindowDays: catalog?.offlineWindowDays ?? null, now, uploadIssue, syncWindow })

  const value = useMemo<PdvContextValue>(() => ({ store, createCatalogSource, openHelp: () => setHelpOpen(true), refreshStatus }), [store, refreshStatus])

  return (
    <PdvContext.Provider value={value}>
      <PdvStatusBar view={view} />
      {updatePending ? <p role="status" className="border-b border-info bg-info-soft px-4 py-2 text-info-ink text-center text-[16px] font-semibold">{UPDATE_PENDING_MESSAGE}</p> : null}
      {persistDenied && !noticeDismissed ? (
        <div role="status" aria-label="Instalar o caixa" className="flex flex-wrap items-center justify-center gap-x-3 gap-y-1 border-b border-warn bg-warn-soft px-4 py-1.5 text-[15px] text-warn-ink">
          <span>{PERSIST_DENIED_MESSAGE}{installable ? '' : ` ${INSTALL_BY_MENU_HINT}`}</span>
          {installable ? <button type="button" onClick={() => void install()} className="min-h-[40px] rounded-md border border-warn px-3 font-semibold underline">Instalar</button> : null}
          <button type="button" onClick={() => { dismissInstallNotice(); setNoticeDismissed(true) }} className="min-h-[40px] rounded-md px-3 font-semibold underline">Agora não</button>
        </div>
      ) : null}
      {children}
      <PdvHelp open={helpOpen} onOpenChange={setHelpOpen} />
    </PdvContext.Provider>
  )
}
