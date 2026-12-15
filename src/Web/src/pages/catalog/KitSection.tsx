import { useQueryClient } from '@tanstack/react-query'
import { Plus, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { getGetProductKitQueryKey, saveProductKit, searchKitComponents, useGetProductKit } from '@/api/generated/bemaqui'
import type { KitView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Combobox } from '@/components/form/combobox'
import { FormError } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { Dica } from '@/help/Dica'
import { notifySuccess } from '@/components/ui/messages'
import { NextSteps } from '@/components/ui/next-steps'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { useCan } from '@/pages/use-can'
import { formatMoney } from '@/lib/format'
import { formatKitQuantity, KIT_DICAS, kitDraftError, parseKitQuantity, type KitDraftLine } from './kit'

/**
 * Seção "Kit" do produto (CAT-09): o produto vendido como conjunto dos componentes. Mostra os componentes, o disponível do kit e o componente que
 * limita (com inventory.view), o custo (com catalog.view_cost) e o editor (com catalog.edit). A venda baixa os componentes; o preço vem da tabela.
 */
export function KitSection({ productId, onSaved, onCheckPrice }: { productId: string; onSaved: () => void; onCheckPrice: () => void }) {
  const query = useGetProductKit(productId)
  const client = useQueryClient()
  const canEdit = useCan('catalog.edit')
  const [editing, setEditing] = useState<KitDraftLine[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)

  if (query.isPending) return <section aria-label="Kit" className="space-y-2"><Skeleton className="h-6 w-32" /><Skeleton className="h-24" /></section>
  if (query.isError || !query.data) {
    return (
      <section aria-labelledby="kit-titulo" className="space-y-2">
        <h2 id="kit-titulo" className="text-base font-semibold">Kit</h2>
        <ErrorState title="Não foi possível carregar o kit." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
      </section>
    )
  }

  const kit = query.data
  const start = () => {
    setError(null)
    setSaved(false)
    setEditing(kit.isKit ? kit.components.map((c) => ({ itemId: c.itemId, label: `${c.itemCode} · ${c.itemName}`, quantity: String(c.quantity).replace('.', ',') })) : [{ itemId: '', label: '', quantity: '1' }])
  }

  const save = async (lines: KitDraftLine[] | null) => {
    const problem = lines ? kitDraftError(lines) : null
    if (problem) { setError(problem); return }
    try {
      const view: KitView = await saveProductKit(productId, {
        isKit: lines !== null,
        components: (lines ?? []).map((l) => ({ itemId: l.itemId, quantity: parseKitQuantity(l.quantity)! })),
        version: kit.version,
      })
      client.setQueryData(getGetProductKitQueryKey(productId), view)
      setEditing(null)
      setError(null)
      setSaved(view.isKit)
      notifySuccess(view.isKit ? 'Kit salvo' : 'Kit desligado')
      onSaved()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar o kit.')
    }
  }

  return (
    <section id="kit" aria-labelledby="kit-titulo" className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <h2 id="kit-titulo" className="text-base font-semibold">Kit</h2>
        <Dica texto={KIT_DICAS.kit} />
        {kit.isKit ? <StatusChip tone="info">Kit com {kit.components.length} componentes</StatusChip> : null}
      </div>

      {saved ? <NextSteps steps={[{ label: 'Conferir o preço na tabela', onSelect: onCheckPrice }]} onDismiss={() => setSaved(false)} /> : null}

      {editing ? (
        <KitEditor lines={editing} onChange={setEditing} error={error} onSave={() => void save(editing)} onCancel={() => { setEditing(null); setError(null) }}
          onTurnOff={kit.isKit ? () => void save(null) : undefined} />
      ) : !kit.isKit ? (
        <div className="space-y-2 rounded-md border border-dashed border-border p-4 text-sm">
          <p>Este produto não é um kit.</p>
          {kit.cannotBeKitReason ? <p className="text-muted-foreground">{kit.cannotBeKitReason}</p> : (
            <p className="text-muted-foreground">Um kit vende vários itens juntos (ex.: motor, controles e instalação) com um preço só, e baixa o estoque de cada componente.</p>
          )}
          {canEdit && !kit.cannotBeKitReason ? (
            <button type="button" onClick={start} className="min-h-11 rounded-md border border-border px-3 py-2 font-semibold">Transformar em kit</button>
          ) : null}
        </div>
      ) : (
        <div className="space-y-3">
          {kit.available != null ? (
            <p className="text-sm">
              <span className="inline-flex items-center gap-1 font-semibold">Disponível: <span className="tabular-nums">{formatKitQuantity(kit.available)}</span> kits<Dica texto={KIT_DICAS.disponivel} /></span>
              {kit.limitingItemName ? <span className="text-muted-foreground"> · limitado por {kit.limitingItemName}</span> : null}
            </p>
          ) : null}
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead className="text-left text-muted-foreground">
                <tr><th className="py-1 pr-2 font-medium">Componente</th><th className="py-1 pr-2 text-right font-medium">Qtd. por kit</th>
                  {kit.available != null ? <th className="py-1 pr-2 text-right font-medium">Disponível</th> : null}
                  {kit.cost != null ? <th className="py-1 text-right font-medium">Custo médio</th> : null}</tr>
              </thead>
              <tbody>
                {kit.components.map((c) => (
                  <tr key={c.itemId} className="border-t border-border">
                    <td className="py-2 pr-2">{c.itemCode} · {c.itemName}{c.stock ? null : <span className="ml-1 text-xs text-muted-foreground">(serviço, não baixa estoque)</span>}</td>
                    <td className="py-2 pr-2 text-right tabular-nums">{formatKitQuantity(c.quantity)} {c.unitCode}</td>
                    {kit.available != null ? <td className="py-2 pr-2 text-right tabular-nums">{c.available != null ? formatKitQuantity(c.available) : '—'}</td> : null}
                    {kit.cost != null ? <td className="py-2 text-right tabular-nums">{c.unitCost != null ? formatMoney(c.unitCost) : '—'}</td> : null}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {kit.cost != null ? <p className="text-sm">Custo do kit (soma dos componentes): <span className="font-semibold tabular-nums">{formatMoney(kit.cost)}</span></p> : null}
          {canEdit ? <button type="button" onClick={start} className="min-h-11 rounded-md border border-border px-3 py-2 text-sm font-semibold">Editar componentes</button> : null}
        </div>
      )}
    </section>
  )
}

function KitEditor({ lines, onChange, error, onSave, onCancel, onTurnOff }: {
  lines: KitDraftLine[]; onChange: (lines: KitDraftLine[]) => void; error: string | null; onSave: () => void; onCancel: () => void; onTurnOff?: () => void
}) {
  const set = (index: number, patch: Partial<KitDraftLine>) => onChange(lines.map((l, i) => (i === index ? { ...l, ...patch } : l)))
  return (
    <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); onSave() }} noValidate>
      <FormError message={error ?? undefined} />
      <ul className="space-y-2">
        {lines.map((line, index) => (
          <li key={index} className="flex flex-wrap items-end gap-2">
            <div className="min-w-0 flex-1 basis-56">
              <Combobox queryKey={['kit-components']} aria-label={`Componente ${index + 1}`} placeholder="Buscar item pelo código ou nome"
                selected={line.itemId ? { id: line.itemId, label: line.label } : null}
                search={async (q) => (await searchKitComponents({ q })).map((i) => ({ id: i.id, label: `${i.code} · ${i.name}`, hint: i.type === 'Service' ? 'Serviço' : i.unitCode }))}
                onChange={(o) => set(index, { itemId: o?.id ?? '', label: o?.label ?? '' })} />
            </div>
            <label className="flex w-28 flex-col text-xs text-muted-foreground">Qtd. por kit
              <input value={line.quantity} inputMode="decimal" onChange={(e) => set(index, { quantity: e.target.value })} className={inputClass} aria-label={`Quantidade do componente ${index + 1}`} />
            </label>
            <button type="button" onClick={() => onChange(lines.filter((_, i) => i !== index))} className="grid size-11 place-items-center rounded-md border border-border" aria-label={`Remover componente ${index + 1}`}>
              <Trash2 aria-hidden="true" className="size-4" />
            </button>
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap gap-2">
        <button type="button" onClick={() => onChange([...lines, { itemId: '', label: '', quantity: '1' }])} className="inline-flex min-h-11 items-center gap-1 rounded-md border border-border px-3 py-2 text-sm font-semibold">
          <Plus aria-hidden="true" className="size-4" />Adicionar componente
        </button>
        <button type="submit" className="min-h-11 rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar kit</button>
        <button type="button" onClick={onCancel} className="min-h-11 rounded-md border border-border px-3 py-2 text-sm font-semibold">Cancelar</button>
        {onTurnOff ? <button type="button" onClick={onTurnOff} className="min-h-11 rounded-md border border-border px-3 py-2 text-sm font-semibold text-crit-ink">Deixar de ser kit</button> : null}
      </div>
    </form>
  )
}
