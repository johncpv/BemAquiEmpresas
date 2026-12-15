import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import {
  createBrand, deleteBrand, getListBrandsQueryKey, inactivateBrand, reactivateBrand, renameBrand, useListBrands,
} from '@/api/generated/bemaqui'
import type { BrandView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Field, FormError, FormGrid } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Can } from '@/pages/ModuleGate'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import { BRAND_MAX, brandError, cleanBrand, NO_BRANDS } from './sale-data'

/**
 * Catálogo → Marcas (CAT-10a, P6-09): lista simples por empresa. Criar, renomear (auditado; os canais recebem a mudança) e desativar com
 * catalog.edit; excluir só sem produto, com catalog.delete. Desativada some da escolha nova e continua nos produtos.
 */
export function BrandsPage() {
  const query = useListBrands({ includeInactive: true })
  const client = useQueryClient()
  const [editing, setEditing] = useState<{ brand: BrandView | null } | null>(null)
  const refresh = () => void client.invalidateQueries({ queryKey: getListBrandsQueryKey() })
  const newButton = <Can perm="catalog.edit"><button type="button" onClick={() => setEditing({ brand: null })} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Nova marca</button></Can>
  const all = query.data ?? []

  return (
    <>
      <PageHeading title="Catálogo: Marcas" description="As marcas dos produtos, para os anúncios dos canais, a loja própria e os relatórios." actions={newButton} />
      {query.isPending ? <Skeleton className="h-64" /> : query.isError ? (
        <ErrorState title="Não foi possível carregar as marcas." message="Confira a conexão e tente de novo." onRetry={() => query.refetch()} />
      ) : all.length === 0 ? (
        <EmptyState title={NO_BRANDS} description="No produto, digite o nome no campo Marca e clique em Criar a marca. Ou cadastre aqui." action={newButton} />
      ) : (
        <div className="overflow-x-auto rounded-md border border-border">
          <table className="w-full text-sm">
            <thead className="bg-muted text-left"><tr><th className="px-3 py-2">Marca</th><th className="px-3 py-2 text-right">Produtos</th><th className="px-3 py-2">Situação</th></tr></thead>
            <tbody>
              {all.map((b) => (
                <tr key={b.id} className="border-t border-border">
                  <td className="px-3 py-2"><button type="button" onClick={() => setEditing({ brand: b })} className="font-semibold text-primary hover:underline">{b.name}</button></td>
                  <td className="px-3 py-2 text-right tabular-nums">{b.productCount}</td>
                  <td className="px-3 py-2"><StatusChip tone={b.isActive ? 'ok' : 'neutral'}>{b.isActive ? 'Ativa' : 'Inativa'}</StatusChip></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {editing ? <BrandPanel brand={editing.brand} onClose={() => setEditing(null)} onSaved={() => { refresh(); setEditing(null) }} /> : null}
    </>
  )
}

function BrandPanel({ brand, onClose, onSaved }: { brand: BrandView | null; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(brand?.name ?? '')
  const [error, setError] = useState<string | null>(null)
  const canWrite = useCan('catalog.edit')
  const dirty = name !== (brand?.name ?? '')

  const save = async () => {
    const invalid = brandError(name)
    if (invalid) { setError(invalid); return false }
    try {
      if (brand) await renameBrand(brand.id, { name: cleanBrand(name) })
      else await createBrand({ name: cleanBrand(name) })
      notifySuccess(brand ? 'Marca renomeada' : 'Marca criada')
      onSaved()
      return true
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'Não foi possível salvar a marca.')
      return false
    }
  }

  const actions = brand ? (
    <span className="mr-auto flex flex-wrap gap-2">
      <Can perm="catalog.edit">
        {brand.isActive ? (
          <ConfirmDialog verb="Desativar" done="Marca desativada" title={`Desativar a marca ${brand.name}?`} description="Ela some da escolha nos produtos e continua nos produtos que já a usam."
            onConfirm={async () => { await inactivateBrand(brand.id); onSaved() }} trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Desativar</button>} />
        ) : <button type="button" onClick={async () => { await reactivateBrand(brand.id); notifySuccess('Marca reativada'); onSaved() }} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Reativar</button>}
      </Can>
      <Can perm="catalog.delete">
        <ConfirmDialog verb="Excluir" done="Marca excluída" destructive title={`Excluir a marca ${brand.name}?`} description="Só dá para excluir marca sem produtos."
          onConfirm={async () => { await deleteBrand(brand.id); onSaved() }}
          recovery={{ verb: 'Desativar', done: 'Marca desativada', when: (code) => code === 'brand_in_use', onSelect: async () => { await inactivateBrand(brand.id); onSaved() } }}
          trigger={<button type="button" className="rounded-md border border-border px-3 py-2 text-sm font-semibold text-crit-ink">Excluir</button>} />
      </Can>
    </span>
  ) : null

  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={brand ? brand.name : 'Nova marca'} dirty={dirty && canWrite} onSave={save}
      footer={(
        <>
          {actions}
          <button type="button" onClick={onClose} className="rounded-md border border-border px-3 py-2 text-sm font-semibold">Voltar</button>
          {canWrite ? <button type="button" onClick={() => void save()} className="rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground">Salvar marca</button> : null}
        </>
      )}>
      <fieldset disabled={!canWrite} className="space-y-3">
        <FormError message={error ?? undefined} />
        <FormGrid>
          <Field label="Nome" required size="lg" hint={brand && brand.productCount > 0 ? `Renomear muda o nome nos ${brand.productCount} produtos da marca.` : 'Maiúsculas, acentos e espaços não contam: FERRAX e Ferrax são a mesma marca.'}>
            {(p) => <input {...p} value={name} maxLength={BRAND_MAX} onChange={(e) => setName(e.target.value)} className={inputClass} />}
          </Field>
        </FormGrid>
      </fieldset>
    </SidePanel>
  )
}
