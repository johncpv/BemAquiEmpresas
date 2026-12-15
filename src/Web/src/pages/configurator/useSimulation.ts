import { useEffect, useRef, useState } from 'react'
import { simulateConfiguratorRevision } from '@/api/generated/bemaqui'
import type { SimulationView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { DEBOUNCE_MS } from './simulation'

export interface SimError {
  status: number
  code?: string
  message: string
  /** Erro por chave da pergunta (o servidor devolve `inputs.<chave>`). */
  fields: Record<string, string>
}

export interface SimState {
  phase: 'idle' | 'loading' | 'ready' | 'error'
  /** O último resultado bom: continua na tela enquanto recalcula e quando um cálculo falha. */
  view: SimulationView | null
  error: SimError | null
}

const MESSAGES: Record<string, string> = {
  calculation_busy: 'O servidor está ocupado com outros cálculos. Tente de novo em instantes.',
  configurator_simulate_rate_limited: 'Muitas simulações seguidas. Aguarde um instante para simular de novo.',
  calculation_limit_exceeded: 'O cálculo ficou grande demais. Simplifique as regras ou as tabelas.',
}

export function toSimError(error: unknown): SimError {
  if (error instanceof ApiError) {
    const fields: Record<string, string> = {}
    for (const [path, messages] of Object.entries(error.fields)) if (path.startsWith('inputs.')) fields[path.slice('inputs.'.length)] = messages.join(' ')
    return { status: error.status, code: error.code, message: (error.code && MESSAGES[error.code]) || (error.status === 429 ? MESSAGES.configurator_simulate_rate_limited : error.message), fields }
  }
  return { status: 0, message: 'Não foi possível simular. Confira a conexão e tente de novo.', fields: {} }
}

/**
 * Simula a revisão gravada com as respostas dadas (CFG-02b CA 4): espera 400 ms depois da última mudança, mostra "Calculando…" sem apagar o resultado
 * anterior e descarta a resposta que chega fora de ordem. `body` nulo (resposta inválida) não chama o servidor. O corpo leva só as respostas e,
 * quando há um cenário aberto, o id dele (para a diferença para o esperado), nunca o conteúdo do configurador.
 */
export function useSimulation({ configuratorId, revisionId, body, scenarioId, enabled }: {
  configuratorId: string
  revisionId: string
  body: Record<string, number | string | boolean> | null
  scenarioId: string | null
  enabled: boolean
}) {
  const [state, setState] = useState<SimState>({ phase: 'idle', view: null, error: null })
  const [tick, setTick] = useState(0)
  const sequence = useRef(0)
  const first = useRef(true)
  const key = JSON.stringify([body, scenarioId])
  useEffect(() => {
    if (!enabled || !body) return
    const mine = ++sequence.current
    // oxlint-disable-next-line react/set-state-in-effect
    setState((s) => ({ ...s, phase: 'loading', error: null }))
    const wait = first.current ? 0 : DEBOUNCE_MS
    first.current = false
    const timer = window.setTimeout(() => {
      simulateConfiguratorRevision(configuratorId, revisionId, { answers: body, scenarioId })
        .then((view) => { if (mine === sequence.current) setState({ phase: 'ready', view, error: null }) })
        .catch((error: unknown) => { if (mine === sequence.current) setState((s) => ({ phase: 'error', view: s.view, error: toSimError(error) })) })
    }, wait)
    return () => window.clearTimeout(timer)
  }, [enabled, key, tick]) // eslint-disable-line react-hooks/exhaustive-deps
  return { state, retry: () => { first.current = true; setTick((n) => n + 1) } }
}
