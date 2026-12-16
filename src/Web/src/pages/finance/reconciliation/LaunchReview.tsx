import { useQueryClient } from '@tanstack/react-query'
import { getListLaunchesToReviewQueryKey, markLaunchReviewed, useListLaunchesToReview } from '@/api/generated/bemaqui'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Money } from '@/components/ui/money'
import { formatDate } from '@/lib/format'

/**
 * BNK-05a: a fila do aprovador. Lançamentos feitos a partir do extrato acima da alçada de quem lançou (o dinheiro já saiu, então o sistema lançou mesmo assim);
 * "Revisado" tira o lançamento da fila. Só aparece para quem aprova e só quando há o que revisar.
 */
export function LaunchReviewSection() {
  const queryClient = useQueryClient()
  const list = useListLaunchesToReview()
  const items = list.data ?? []
  if (items.length === 0) return null
  return (
    <section aria-label="Lançamentos a revisar" className="space-y-2 rounded-md border-l-4 border-warn-ink bg-card p-3">
      <h2 className="text-sm font-semibold">A revisar <span className="tabular-nums text-muted-foreground">({items.length})</span></h2>
      <p className="text-xs text-muted-foreground">Lançados a partir do extrato acima da alçada de quem lançou. Confira a categoria e o valor e marque como revisado.</p>
      <ul className="space-y-2">
        {items.map((i) => (
          <li key={i.reconciliationId} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border p-2 text-sm">
            <span>{i.description} · <Money value={i.amount} /> · {i.bankAccountName} · {formatDate(i.launchedAt.slice(0, 10))}{i.launchedByName ? ` · por ${i.launchedByName}` : ''}</span>
            <ConfirmDialog verb="Marcar como revisado" done="Revisado" title="Marcar como revisado?" description="O lançamento sai da fila de revisão. Nada muda no financeiro."
              onConfirm={async () => { await markLaunchReviewed(i.reconciliationId); await queryClient.invalidateQueries({ queryKey: getListLaunchesToReviewQueryKey() }) }}
              trigger={<button type="button" className="inline-flex min-h-11 items-center rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">Revisado</button>} />
          </li>
        ))}
      </ul>
    </section>
  )
}
