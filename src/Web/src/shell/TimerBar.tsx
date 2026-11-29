import { useQueryClient } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { Timer } from 'lucide-react'
import { useEffect, useState } from 'react'
import { getGetMyTimeEntriesQueryKey, getGetMyTimerQueryKey, stopMyTimer, useGetMyTimer } from '@/api/generated/bemaqui'
import type { TimerStopView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { notifyError, notifySuccess } from '@/components/ui/messages'
import { durationText } from '@/pages/projects/service/time'
import { clockText, elapsedNow, needsManualFix, TIMER_POLL_MS } from '@/pages/projects/service/my-time'
import { useCan } from '@/pages/use-can'
import { SERVICE_PROFILES } from '@/navigation/modules'
import { useHasProfile } from '@/navigation/navigation-context'

export const MY_HOURS_PATH = '/app/projetos/minhas-horas'

/**
 * Barra do cronômetro no topo de qualquer tela (EXE-04b CA 4): só para quem lança horas no perfil Serviços. O estado é sempre o do servidor
 * (`GET /me/timer` a cada 60 s e quando a tela volta a ficar visível), sem localStorage; o visor só anda entre as consultas. "Parar" manda
 * a Idempotency-Key; passou de 24 h, oferece "Corrigir à mão".
 */
export function TimerBar() {
  const canLog = useCan('projects.log_time')
  const canEdit = useCan('projects.edit')
  const services = useHasProfile(SERVICE_PROFILES)
  if (!services || (!canLog && !canEdit)) return null
  return <TimerBarInner />
}

function TimerBarInner() {
  const client = useQueryClient()
  const query = useGetMyTimer({ query: { refetchInterval: TIMER_POLL_MS, refetchOnWindowFocus: true, retry: false } })
  const idempotency = useIdempotencyKey()
  const [now, setNow] = useState(() => Date.now())
  const [busy, setBusy] = useState(false)
  const [stopped, setStopped] = useState<TimerStopView | null>(null)
  const timer = query.data?.timer ?? null

  useEffect(() => {
    if (!timer) return undefined
    const id = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(id)
  }, [timer])

  const stop = async () => {
    setBusy(true)
    try {
      const result = await stopMyTimer(idempotency.options)
      idempotency.renew()
      if (result.outcome === 'Recorded') notifySuccess(`Cronômetro parado: ${durationText(result.minutes ?? 0)} lançadas.`)
      else if (needsManualFix(result.outcome)) setStopped(result)
      else notifySuccess(result.message ?? 'Cronômetro parado.')
    } catch (e) {
      notifyError(e instanceof ApiError ? e.message : 'Não foi possível parar o cronômetro. Tente de novo.', () => void stop())
    } finally {
      setBusy(false)
      await client.invalidateQueries({ queryKey: getGetMyTimerQueryKey() })
      await client.invalidateQueries({ queryKey: getGetMyTimeEntriesQueryKey() })
    }
  }

  if (stopped) {
    return (
      <div role="alert" className="sticky top-0 z-30 flex flex-wrap items-center gap-3 border-b border-warn bg-warn-soft px-4 py-2 text-sm text-warn-ink">
        <span>{stopped.message}</span>
        <Link to={MY_HOURS_PATH} search={{ lancar: stopped.projectId }} className="font-semibold underline" onClick={() => setStopped(null)}>Corrigir à mão</Link>
        <button type="button" className="ml-auto text-xs underline" onClick={() => setStopped(null)}>Fechar</button>
      </div>
    )
  }

  if (!timer) return null
  const seconds = elapsedNow(timer.elapsedSeconds, query.dataUpdatedAt, now)
  return (
    <div role="status" aria-label="Cronômetro" className="sticky top-0 z-30 flex flex-wrap items-center gap-x-3 gap-y-1 border-b border-border bg-rail px-4 py-2 text-sm text-rail-foreground">
      <Timer aria-hidden="true" className="size-4 text-signal" />
      <span className="font-display text-base font-extrabold tabular-nums text-signal">{clockText(seconds)}</span>
      <span className="min-w-0 truncate">
        Etapa {timer.stageCode} {timer.stageName} · {timer.projectNumber} {timer.projectName}
      </span>
      {timer.warning ? <span className="rounded bg-warn-soft px-2 py-0.5 text-xs font-semibold text-warn-ink">{timer.warning}</span> : null}
      <span className="ml-auto flex items-center gap-3">
        <Link to={MY_HOURS_PATH} className="text-xs underline">Minhas horas</Link>
        <button type="button" disabled={busy} onClick={() => void stop()} className="min-h-9 rounded-md bg-primary px-3 py-1 text-sm font-semibold text-primary-foreground disabled:opacity-60">
          {busy ? 'Parando…' : 'Parar'}
        </button>
      </span>
    </div>
  )
}
