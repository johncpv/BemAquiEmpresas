import type { SimRouting } from '@/api/generated/model'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { ROUTING_DICAS } from './routing-dicas'
import { hoursText, simulatedHours } from './routing'
import { WhyButton } from './Why'

/** Rótulos das pendências (iguais aos do resultado), sem importar o resultado para não criar ciclo. */
const PENDING_LABEL: Record<string, string> = { Consult: 'Fora das regras', ToDefine: 'Valor não cadastrado', Error: 'Erro de cálculo' }

/**
 * Seção Roteiro do Simular (CFG-06 CA 4): por etapa com regra, se entra ou não, as horas calculadas (ou as do roteiro) e o "Por quê?". O total soma só
 * as horas calculadas das etapas que entram; as etapas sem regra seguem o roteiro e não aparecem aqui.
 */
export function SimulationRouting({ routing, onGoRule }: { routing: SimRouting | null | undefined; onGoRule: (kind: string, id: string | null) => void }) {
  if (!routing || routing.steps.length === 0) return null
  const total = simulatedHours(routing)
  return (
    <section aria-labelledby="sim-roteiro" className="space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 id="sim-roteiro" className="text-sm font-semibold">Roteiro{routing.referenceLabel ? ` (referência: ${routing.referenceLabel})` : ''}<Dica nome="Quando entra" texto={ROUTING_DICAS.quandoEntra} /></h3>
        {total !== null ? <span className="tabular-nums text-muted-foreground">Horas calculadas: {hoursText(total)} h</span> : null}
      </div>
      <ul className="space-y-1">
        {routing.steps.map((s) => (
          <li key={s.ruleId} className="flex flex-wrap items-center gap-2">
            <b className="tabular-nums">{s.code}</b>
            <span>{s.stepLabel ?? `Etapa ${s.code}`}</span>
            {s.pending !== 'None' ? <StatusChip tone={s.pending === 'Error' ? 'crit' : 'warn'}>{PENDING_LABEL[s.pending] ?? s.pending}</StatusChip> : s.included === false ? <StatusChip tone="neutral">Sai</StatusChip> : <StatusChip tone="ok">Entra</StatusChip>}
            {s.included !== false ? <span className="tabular-nums">{s.hours != null && s.pending === 'None' ? `${hoursText(s.hours)} h` : 'horas do roteiro'}</span> : null}
            {s.reason ? <span className="text-xs text-muted-foreground">{s.reason}</span> : null}
            {s.why ? <WhyButton why={{ [s.why.id]: s.why }} ids={[s.why.id]} /> : null}
            {s.pending === 'Error' ? <button type="button" className="rounded-md border border-border bg-card px-2 py-0.5 text-xs font-semibold" onClick={() => onGoRule('routing', s.ruleId)}>Ver a regra</button> : null}
          </li>
        ))}
      </ul>
    </section>
  )
}
