import type { MilestoneStageOption, MilestoneTrigger, TriggerEvent } from '@/api/generated/model'
import { inputClass } from '@/components/form/form-utils'
import { DateInput, PercentInput } from '@/components/form/inputs'
import type { RowsColumn } from '@/components/form/rows-editor'
import { Money } from '@/components/ui/money'
import { cn } from '@/lib/utils'
import { eventsFor, executionStages, type MilestoneDraft } from './milestones'

/**
 * Colunas do editor de marcos (CA 1 e 2): descrição, %, valor ao lado, gatilho e quando (data ou evento + prazo). O "Quando" tem
 * largura mínima para mostrar o evento inteiro ("Assinatura do contrato", "Fabricação concluída") com o prazo ao lado; numa tela
 * estreita a grade rola dentro do próprio editor.
 */
/** `kind`: tipo do orçamento pelos itens (EXE-01b CA 15); no serviço, o gatilho "Fabricação concluída" não é oferecido. */
/** EXE-05a: `stages` são as etapas de referência; com "Ao concluir a etapa…", a etapa de Execução vai num seletor ao lado do evento. */
export function milestoneColumns(values: number[], kind?: string | null, stages?: MilestoneStageOption[] | null): RowsColumn<MilestoneDraft>[] {
  const execution = executionStages(stages)
  return [
    { label: 'Descrição', width: 'minmax(8rem, 1fr)', render: (r, i, set) => <input aria-label={`Descrição do marco ${i + 1}`} value={r.description} maxLength={120} onChange={(e) => set({ description: e.target.value })} className={inputClass} /> },
    { label: '%', width: '7rem', render: (r, i, set) => <PercentInput aria-label={`Percentual do marco ${i + 1}`} scale={4} value={r.percent} onChange={(v) => set({ percent: v })} /> },
    { label: 'Valor', width: '8rem', render: (_r, i) => <Money value={values[i] ?? 0} /> },
    { label: 'Gatilho', width: '7rem', render: (r, i, set) => <select aria-label={`Gatilho do marco ${i + 1}`} value={r.trigger} onChange={(e) => set({ trigger: e.target.value as MilestoneTrigger })} className={inputClass}><option value="Event">Evento</option><option value="Date">Data</option></select> },
    { label: 'Quando', width: 'minmax(19.5rem, 2fr)', render: (r, i, set) => (r.trigger === 'Date'
      ? <DateInput aria-label={`Data do marco ${i + 1}`} value={r.dueDate} onChange={(v) => set({ dueDate: v })} />
      : (
        <span className="flex gap-1">
          <select aria-label={`Evento do marco ${i + 1}`} value={r.triggerEvent} onChange={(e) => set({ triggerEvent: e.target.value as NonNullable<TriggerEvent>, stageCode: e.target.value === 'StageCompleted' ? r.stageCode || execution[0]?.code || '' : '' })} className={cn(inputClass, 'min-w-0 flex-1')}>{eventsFor(kind, r.triggerEvent).map((ev) => <option key={ev.value} value={ev.value}>{ev.label}</option>)}</select>
          {r.triggerEvent === 'StageCompleted' ? (
            <select aria-label={`Etapa do marco ${i + 1}`} value={r.stageCode} onChange={(e) => set({ stageCode: e.target.value })} className={cn(inputClass, 'min-w-0 flex-1')}>
              <option value="">{execution.length ? 'Escolha a etapa' : 'Sem etapas de Execução'}</option>
              {execution.map((s) => <option key={s.code} value={s.code}>{s.code} — {s.name}</option>)}
            </select>
          ) : null}
          <input aria-label={`Prazo após o evento do marco ${i + 1}`} inputMode="numeric" maxLength={4} value={r.days} onChange={(e) => set({ days: e.target.value.replace(/\D/g, '') })} className={cn(inputClass, 'w-16 shrink-0 tabular-nums')} />
        </span>
      )) },
  ]
}
