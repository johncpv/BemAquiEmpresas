import { useListConfiguratorEngineChecks, rerunConfiguratorEngineCheck } from '@/api/generated/bemaqui'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { btn } from './fields'
import { plural } from './configurator'

/**
 * "Conferência da atualização" (CFG-02c CA 14 e 15): quando a atualização do sistema mudou o cálculo de casos de teste da revisão liberada, o relatório aparece
 * aqui, com os casos que falharam e "Rodar de novo". Não recalcula memorial e não altera a revisão; sem falha, não aparece.
 */
export function EngineCheckNote({ configuratorId, canEdit }: { configuratorId: string; canEdit: boolean }) {
  const query = useListConfiguratorEngineChecks(configuratorId)
  const latest = query.data?.[0]
  if (query.isError) {
    return (
      <section role="alert" className="space-y-2 rounded-md border border-crit bg-crit-soft px-3 py-2 text-sm text-crit-ink">
        <h3 className="font-semibold">Conferência da atualização</h3>
        <p>Não foi possível carregar o relatório da conferência. Tente de novo; se continuar, avise o suporte.</p>
        <button type="button" className={btn} onClick={() => void query.refetch()}>Tentar de novo</button>
      </section>
    )
  }

  if (!latest || latest.failed === 0) return null
  return (
    <section aria-labelledby="conferencia-titulo" className="space-y-2 rounded-md border border-warn bg-warn-soft px-3 py-2 text-sm text-warn-ink">
      <h3 id="conferencia-titulo" className="font-semibold">Conferência da atualização</h3>
      <p>A conferência encontrou diferença em {latest.failed === 1 ? '1 caso de teste' : `${latest.failed} casos de teste`} (revisão {latest.revision}). Nada foi alterado na revisão nem nos memoriais já gravados.</p>
      <ul className="list-disc pl-5">
        {latest.failures.map((f) => <li key={f.scenarioId}>{f.name}{f.message ? `: ${f.message}` : ` · ${plural(f.differentRows, 'linha diferente', 'linhas diferentes')}${f.productDiffers ? ' · produto diferente' : ''}`}</li>)}
      </ul>
      {canEdit ? (
        <ConfirmDialog verb="Rodar de novo" done="Conferência refeita" title="Rodar de novo a conferência?" description="Os casos de teste da revisão liberada são calculados outra vez e o relatório é trocado."
          trigger={<button type="button" className={btn}>Rodar de novo</button>}
          onConfirm={async () => {
            await rerunConfiguratorEngineCheck(configuratorId)
            await query.refetch()
          }} />
      ) : null}
    </section>
  )
}
