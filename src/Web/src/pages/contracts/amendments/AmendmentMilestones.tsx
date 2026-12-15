import { inputClass } from '@/components/form/form-utils'
import { DateInput, PercentInput } from '@/components/form/inputs'
import type { MilestoneStageOption } from '@/api/generated/model'
import { Money } from '@/components/ui/money'
import { Dica } from '@/help/Dica'
import { eventLabel, executionStages, STAGE_DICA, STAGE_EVENT } from '../../quotes/milestones'
import { emptyMilestone, milestoneAmounts, type MilestoneDraft, stageDoneWarning } from './amendments'

const EVENTS = [{ value: 'Signature', label: 'Assinatura' }, { value: 'FabricationDone', label: 'Fabricação concluída' }, { value: 'Delivered', label: 'Entrega' }, { value: 'TechnicalAcceptance', label: 'Aceite técnico' }]

/**
 * Marcos do acréscimo (COM-07 CA 3): somam 100%; o valor de cada um sai pelo maior resto, como no servidor. O gatilho tem
 * largura mínima para mostrar o evento inteiro ("Fabricação concluída"); abaixo de 1024 px os campos vão em duas colunas.
 */
/**
 * EXE-01b CA 15: no contrato de serviço, "Fabricação concluída" não é oferecido em marco novo e o aceite aparece como "Aceite do cliente".
 * EXE-05a: "Ao concluir a etapa…" só no serviço.
 */
function eventsOf(kind: string | null | undefined, current: string | null | undefined) {
  if (kind !== 'Service') return current === 'StageCompleted' ? [...EVENTS, STAGE_EVENT] : EVENTS
  return [...EVENTS.filter((e) => e.value !== 'FabricationDone' || current === 'FabricationDone').map((e) => (e.value === 'Signature' ? e : { ...e, label: eventLabel(e.value, kind) })), STAGE_EVENT]
}

export function AmendmentMilestones({ value, rows, onChange, kind, stages }: { value: number; rows: MilestoneDraft[]; onChange: (rows: MilestoneDraft[]) => void; kind?: string | null; stages?: MilestoneStageOption[] | null }) {
  const execution = executionStages(stages)
  const amounts = milestoneAmounts(value, rows.map((r) => Number(r.percent ?? 0)))
  const sum = rows.reduce((a, r) => a + Number(r.percent ?? 0), 0)
  const set = (i: number, patch: Partial<MilestoneDraft>) => onChange(rows.map((r, k) => (k === i ? { ...r, ...patch } : r)))
  return (
    <div className="space-y-2">
      {rows.map((r, i) => (
        <div key={i} className="grid gap-2 rounded-md border border-border bg-card p-3 sm:grid-cols-2 lg:grid-cols-[minmax(8rem,2fr)_minmax(6.5rem,1fr)_minmax(13rem,1.4fr)_minmax(8rem,1fr)_auto]" aria-label={`Marco ${i + 1}`}>
          <input aria-label={`Descrição do marco ${i + 1}`} value={r.description} maxLength={120} onChange={(e) => set(i, { description: e.target.value })} className={inputClass} placeholder="Descrição" />
          <PercentInput aria-label={`Percentual do marco ${i + 1}`} value={r.percent} onChange={(percent) => set(i, { percent })} />
          <select aria-label={`Gatilho do marco ${i + 1}`} value={r.trigger === 'Date' ? 'Date' : r.triggerEvent} onChange={(e) => set(i, e.target.value === 'Date' ? { trigger: 'Date' } : { trigger: 'Event', triggerEvent: e.target.value, stageCode: e.target.value === 'StageCompleted' ? r.stageCode || execution[0]?.code || '' : '' })} className={inputClass}>
            <option value="Date">Data</option>
            {eventsOf(kind, r.trigger === 'Event' ? r.triggerEvent : null).map((ev) => <option key={ev.value} value={ev.value}>{ev.label}</option>)}
          </select>
          {r.trigger === 'Date'
            ? <DateInput aria-label={`Data do marco ${i + 1}`} value={r.dueDate} onChange={(dueDate) => set(i, { dueDate })} />
            : <input aria-label={`Dias após o evento do marco ${i + 1}`} inputMode="numeric" value={r.days} onChange={(e) => set(i, { days: e.target.value.replace(/\D/g, '') })} className={inputClass} placeholder="Dias após" />}
          <span className="flex items-center gap-2"><Money value={amounts[i] ?? 0} />{rows.length > 1 ? <button type="button" onClick={() => onChange(rows.filter((_, k) => k !== i))} className="text-xs font-semibold text-crit-ink">Remover</button> : null}</span>
          {r.trigger === 'Event' && r.triggerEvent === 'StageCompleted' ? (
            <span className="flex items-center gap-1 sm:col-span-2 lg:col-span-5">
              <select aria-label={`Etapa do marco ${i + 1}`} value={r.stageCode ?? ''} onChange={(e) => set(i, { stageCode: e.target.value })} className={inputClass}>
                <option value="">{execution.length ? 'Escolha a etapa' : 'Sem etapas de Execução'}</option>
                {execution.map((s) => <option key={s.code} value={s.code}>{s.code} — {s.name}</option>)}
              </select>
              <Dica nome="Ao concluir a etapa" texto={STAGE_DICA} />
            </span>
          ) : null}
          {stageDoneWarning(r, stages) ? <p role="status" className="rounded-md border border-l-4 border-warn-soft border-l-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink sm:col-span-2 lg:col-span-5">{stageDoneWarning(r, stages)}</p> : null}
        </div>
      ))}
      <p className="flex flex-wrap items-center justify-between gap-2 text-sm">
        <button type="button" onClick={() => onChange([...rows, emptyMilestone()])} className="rounded-md border border-border px-3 py-1.5 font-semibold">Adicionar marco</button>
        <span className={sum === 100 ? 'tabular-nums' : 'tabular-nums text-crit-ink'}>Soma {sum.toLocaleString('pt-BR', { maximumFractionDigits: 4 })}%</span>
      </p>
    </div>
  )
}

