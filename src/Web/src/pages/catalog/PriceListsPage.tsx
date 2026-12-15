import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { useState } from 'react'
import {
  addPriceListCustomer, applyPriceListCostPrices, createPriceList, getListPriceListCustomersQueryKey, getListPriceListItemsQueryKey, getListPriceListsQueryKey,
  inactivatePriceList, lookupCatalog, previewPriceListCostPrices, reactivatePriceList, removePriceListCustomer, removePriceListItem, resolveProductPrice,
  searchPriceListCustomers, setPriceListItem, updatePriceList, useGetPriceListOptions, useListChannelAccountsByPriceList, useListPriceListCustomers, useListPriceListItems, useListPriceLists,
} from '@/api/generated/bemaqui'
import type { CostPricePreview, PriceListInput, PriceListView, PriceResolutionView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { Combobox, type ComboOption } from '@/components/form/combobox'
import { Field, FormError, FormGrid } from '@/components/form/form'
import { inputClass } from '@/components/form/form-utils'
import { DateInput, MoneyInput, PercentInput } from '@/components/form/inputs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { notifySuccess } from '@/components/ui/messages'
import { Money } from '@/components/ui/money'
import { NextSteps } from '@/components/ui/next-steps'
import { SidePanel } from '@/components/ui/side-panel'
import { EmptyState, ErrorState, Skeleton } from '@/components/ui/states'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'
import { Can } from '@/pages/ModuleGate'
import { useCan } from '@/pages/use-can'
import { PageHeading } from '@/shell/PageHeading'
import {
  CHANNEL_CHOICES, CHANNEL_LABELS, channelChoices, KIND_LABELS, ORIGIN_LABELS, PRICE_LIST_DICAS, ROUNDING_LABELS, businessToday, ruleLabel, scopeLabel, statusOf, validityLabel,
} from './price-lists'

const button = 'rounded-md border border-border px-3 py-2 text-sm font-semibold'
const primary = 'rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'
const message = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)
/** A2: a geração pelo custo calcula até 500 produtos por página. */
const COST_PAGE_SIZE = 500

/**
 * Catálogo → Tabelas de preço (CAT-03a): a padrão ("Balcão") e as tabelas por canal, cliente e promoção, com regra fixa, derivada de outra ou pelo
 * custo. O painel da tabela traz o formulário, os produtos (preço fixo, exceção, voltar à regra), os clientes e a geração pelo custo. "Qual preço o
 * cliente paga?" mostra a resolução do servidor.
 */
export function PriceListsPage() {
  const query = useListPriceLists()
  const client = useQueryClient()
  const [open, setOpen] = useState<{ list: PriceListView | null } | null>(null)
  const refresh = () => void client.invalidateQueries({ queryKey: getListPriceListsQueryKey() })
  const newButton = <Can perm="catalog.edit_price"><button type="button" onClick={() => setOpen({ list: null })} className={primary}>Nova tabela</button></Can>
  const all = query.data ?? []
  const today = businessToday()

  return (
    <>
      <PageHeading title="Catálogo: Tabelas de preço" description="Preço por canal, por cliente e em promoção, com tabelas que acompanham outra sozinhas." actions={newButton} />
      <p className="mb-3 flex items-center text-sm text-muted-foreground">Qual preço vale em cada venda<Dica nome="Ordem da resolução" texto={PRICE_LIST_DICAS.ordem} /></p>
      {query.isPending ? <Skeleton className="h-48" /> : query.isError ? <ErrorState title="Não foi possível carregar as tabelas de preço." onRetry={() => query.refetch()} /> : (
        <>
          <ul className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
            {all.map((l) => {
              const status = statusOf(l, today)
              return (
                <li key={l.id} className="space-y-1.5 rounded-lg border border-border bg-card p-3">
                  <div className="flex flex-wrap items-center gap-2">
                    <button type="button" onClick={() => setOpen({ list: l })} className="text-left font-semibold text-primary hover:underline">{l.name}</button>
                    <StatusChip tone="info">{KIND_LABELS[l.kind] ?? l.kind}</StatusChip>
                    <StatusChip tone={status.tone}>{status.label}</StatusChip>
                  </div>
                  <p className="text-sm">{scopeLabel(l)}</p>
                  <p className="text-sm text-muted-foreground">{ruleLabel(l)} · {validityLabel(l.validFrom, l.validTo)}</p>
                  <p className="text-xs text-muted-foreground tabular-nums">{l.productCount} produto(s) com preço próprio · versão {l.version}</p>
                </li>
              )
            })}
          </ul>
          {all.length <= 1 ? (
            <EmptyState className="mt-4" title="Só a tabela padrão (Balcão), por enquanto." action={newButton}
              description="Crie uma tabela para um cliente especial, para a Venda direta (orçamento e pedido), para o aplicativo conectado ou uma promoção com data para acabar." />
          ) : null}
          <Simulator />
        </>
      )}
      {open ? (
        <PriceListPanel key={open.list?.id ?? 'new'} list={open.list} lists={all}
          onClose={() => setOpen(null)} onSaved={(saved) => { refresh(); setOpen({ list: saved }) }} />
      ) : null}
    </>
  )
}

type Draft = {
  name: string; kind: string; channel: string; allChannels: boolean; appId: string; validFrom: string; validTo: string; ruleKind: string; baseListId: string
  adjustBy: 'pct' | 'amount'; adjust: string | null; marginPct: string | null; rounding: string
}

function draftOf(list: PriceListView | null, defaultBase: string, rounding: string): Draft {
  return {
    name: list?.name ?? '', kind: list?.kind ?? 'Channel', channel: list?.channel ?? 'DirectSale', allChannels: list?.allChannels ?? false, appId: list?.appId ?? '',
    validFrom: list?.validFrom ?? '', validTo: list?.validTo ?? '', ruleKind: list?.ruleKind ?? 'Fixed', baseListId: list?.baseListId ?? defaultBase,
    adjustBy: list?.adjustAmount != null ? 'amount' : 'pct',
    adjust: list?.adjustPct != null ? String(list.adjustPct) : list?.adjustAmount != null ? String(list.adjustAmount) : null,
    marginPct: list?.marginPct != null ? String(list.marginPct) : null, rounding: list?.rounding ?? rounding,
  }
}

function inputOf(d: Draft): PriceListInput {
  const adjust = d.adjust === null ? null : Number(d.adjust)
  return {
    name: d.name.trim(), kind: d.kind as PriceListInput['kind'], channel: d.kind === 'Customer' || (d.kind === 'Promotion' && d.allChannels) ? null : d.channel as PriceListInput['channel'],
    allChannels: d.kind === 'Promotion' && d.allChannels, appId: d.channel === 'ConnectedApp' && d.appId ? d.appId : null,
    validFrom: d.validFrom || null, validTo: d.validTo || null, ruleKind: d.ruleKind as PriceListInput['ruleKind'],
    baseListId: d.ruleKind === 'BaseList' ? d.baseListId || null : null,
    adjustPct: d.ruleKind === 'BaseList' && d.adjustBy === 'pct' ? adjust : null, adjustAmount: d.ruleKind === 'BaseList' && d.adjustBy === 'amount' ? adjust : null,
    marginPct: d.ruleKind === 'ReferenceCost' && d.marginPct !== null ? Number(d.marginPct) : null, rounding: d.rounding as PriceListInput['rounding'],
  }
}

function PriceListPanel({ list, lists, onClose, onSaved }: { list: PriceListView | null; lists: PriceListView[]; onClose: () => void; onSaved: (l: PriceListView) => void }) {
  const options = useGetPriceListOptions()
  const canWrite = useCan('catalog.edit_price')
  const defaultBase = lists.find((l) => l.isDefault)?.id ?? ''
  const [initial] = useState(() => draftOf(list, defaultBase, 'Cent'))
  const [draft, setDraft] = useState(initial)
  const [error, setError] = useState<string | null>(null)
  const [created, setCreated] = useState(false)
  const dirty = JSON.stringify(draft) !== JSON.stringify(initial)
  const set = (patch: Partial<Draft>) => setDraft({ ...draft, ...patch })
  const bases = (options.data?.baseLists ?? []).filter((b) => b.id !== list?.id)
  const isDefault = list?.isDefault ?? false
  const canChannels = useCan('marketplaces.view')
  const navigate = useNavigate()

  const save = async () => {
    if (!draft.name.trim()) { setError('Informe o nome da tabela.'); return false }
    try {
      const saved = list ? await updatePriceList(list.id, inputOf(draft)) : await createPriceList(inputOf(draft))
      notifySuccess(list ? 'Tabela salva' : 'Tabela criada')
      setCreated(!list)
      onSaved(saved)
      return true
    } catch (e) {
      setError(message(e, 'Não foi possível salvar a tabela.'))
      return false
    }
  }

  const footer = (
    <>
      {list && !isDefault ? (
        <span className="mr-auto">
          <Can perm="catalog.edit_price">
            {list.isActive ? (
              <ConfirmDialog verb="Desativar" done="Tabela desativada" title={`Desativar a tabela ${list.name}?`} description="Ela deixa de valer nas vendas; os documentos já feitos não mudam."
                onConfirm={async () => onSaved(await inactivatePriceList(list.id))} trigger={<button type="button" className={button}>Desativar</button>} />
            ) : <button type="button" className={button} onClick={async () => { try { onSaved(await reactivatePriceList(list.id)); notifySuccess('Tabela reativada') } catch (e) { setError(message(e, 'Não foi possível reativar.')) } }}>Reativar</button>}
          </Can>
        </span>
      ) : null}
      <button type="button" onClick={onClose} className={button}>Voltar</button>
      {canWrite ? <button type="button" onClick={() => void save()} className={primary}>Salvar tabela</button> : null}
    </>
  )

  return (
    <SidePanel open onOpenChange={(o) => { if (!o) onClose() }} title={list ? list.name : 'Nova tabela de preço'} dirty={dirty && canWrite} onSave={save} footer={footer}>
      <div className="space-y-5">
        {created && list ? (
          <NextSteps onDismiss={() => setCreated(false)} steps={[
            { label: list.kind === 'Customer' ? 'Vincular clientes' : 'Adicionar produtos', onSelect: () => document.getElementById(list.kind === 'Customer' ? 'tabela-clientes' : 'tabela-produtos')?.scrollIntoView() },
            ...(list.channel === 'Marketplace' && canChannels ? [{ label: 'Escolher esta tabela na conta', onSelect: () => void navigate({ to: '/app/canais/contas' }) }] : []),
          ]} />
        ) : null}
        {list && canChannels && (list.channel === 'Marketplace' || list.isDefault) ? <UsedBy listId={list.id} /> : null}
        <fieldset disabled={!canWrite} className="space-y-3">
          <FormError message={error ?? undefined} />
          <FormGrid>
            <Field label="Nome" required size="lg">{(p) => <input {...p} value={draft.name} maxLength={80} onChange={(e) => set({ name: e.target.value })} className={inputClass} />}</Field>
            {isDefault ? null : (
              <>
                <Field label="Tipo" size="md" hint={list ? 'O tipo não muda depois de criada.' : undefined}>
                  {(p) => (
                    <select {...p} value={draft.kind} disabled={!!list} onChange={(e) => set({ kind: e.target.value, ...(e.target.value === 'Promotion' && !draft.validFrom ? { validFrom: businessToday() } : {}) })} className={inputClass}>
                      <option value="Channel">Canal</option><option value="Customer">Cliente</option><option value="Promotion">Promoção</option>
                    </select>
                  )}
                </Field>
                {draft.kind === 'Promotion' ? (
                  <Field label="Vale em" size="md">
                    {(p) => <label className="flex items-center gap-2 text-sm"><input {...p} type="checkbox" checked={draft.allChannels} onChange={(e) => set({ allChannels: e.target.checked })} /> Todos os canais</label>}
                  </Field>
                ) : null}
                {draft.kind !== 'Customer' && !(draft.kind === 'Promotion' && draft.allChannels) ? (
                  <Field label="Canal" size="md">
                    {(p) => (
                      <select {...p} value={draft.channel} onChange={(e) => set({ channel: e.target.value })} className={inputClass}>
                        {channelChoices(options.data?.marketplaceAvailable, list?.channel).map((c) => <option key={c} value={c}>{CHANNEL_LABELS[c]}</option>)}
                      </select>
                    )}
                  </Field>
                ) : null}
                {draft.kind !== 'Customer' && draft.channel === 'ConnectedApp' && !draft.allChannels ? (
                  <Field label="Aplicativo" size="md" hint={(options.data?.apps.length ?? 0) === 0 ? 'Nenhum aplicativo conectado ainda.' : undefined}>
                    {(p) => (
                      <select {...p} value={draft.appId} onChange={(e) => set({ appId: e.target.value })} className={inputClass}>
                        <option value="">{draft.kind === 'Promotion' ? 'Todos os aplicativos' : 'Escolha'}</option>
                        {(options.data?.apps ?? []).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                      </select>
                    )}
                  </Field>
                ) : null}
                <Field label="Início" size="sm" required={draft.kind === 'Promotion'}>{(p) => <DateInput {...p} value={draft.validFrom} onChange={(v) => set({ validFrom: v })} />}</Field>
                <Field label="Fim" size="sm" required={draft.kind === 'Promotion'} hint="Inclui o dia.">{(p) => <DateInput {...p} value={draft.validTo} onChange={(v) => set({ validTo: v })} />}</Field>
                <Field label="Regra" size="lg" dica={PRICE_LIST_DICAS.derivada}>
                  {(p) => (
                    <select {...p} value={draft.ruleKind} onChange={(e) => set({ ruleKind: e.target.value })} className={inputClass}>
                      <option value="Fixed">Preço próprio por produto</option>
                      <option value="BaseList">Derivada de outra tabela (± % ou R$)</option>
                      <option value="ReferenceCost">Custo de referência com margem</option>
                    </select>
                  )}
                </Field>
                {draft.ruleKind === 'BaseList' ? (
                  <>
                    <Field label="Tabela base" size="md">
                      {(p) => <select {...p} value={draft.baseListId} onChange={(e) => set({ baseListId: e.target.value })} className={inputClass}>{bases.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}</select>}
                    </Field>
                    <Field label="Ajuste em" size="sm">
                      {(p) => <select {...p} value={draft.adjustBy} onChange={(e) => set({ adjustBy: e.target.value as Draft['adjustBy'] })} className={inputClass}><option value="pct">%</option><option value="amount">R$</option></select>}
                    </Field>
                    <Field label="Acréscimo (+) ou desconto (−)" size="sm" hint="Ex.: −8 para 8% abaixo da base.">
                      {(p) => draft.adjustBy === 'pct' ? <PercentInput {...p} scale={4} value={draft.adjust} onChange={(v) => set({ adjust: v })} /> : <MoneyInput {...p} value={draft.adjust} onChange={(v) => set({ adjust: v })} />}
                    </Field>
                  </>
                ) : null}
                {draft.ruleKind === 'ReferenceCost' ? (
                  <Field label="Margem" size="sm" hint="Margem de contribuição, com os impostos e as despesas da política por dentro.">
                    {(p) => <PercentInput {...p} scale={4} value={draft.marginPct} onChange={(v) => set({ marginPct: v })} />}
                  </Field>
                ) : null}
                {draft.ruleKind !== 'Fixed' ? (
                  <Field label="Arredondamento" size="md">
                    {(p) => <select {...p} value={draft.rounding} onChange={(e) => set({ rounding: e.target.value })} className={inputClass}>{Object.entries(ROUNDING_LABELS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select>}
                  </Field>
                ) : null}
              </>
            )}
          </FormGrid>
        </fieldset>
        {list ? (
          <>
            {list.ruleKind === 'ReferenceCost' && list.isActive ? <CostGeneration list={list} /> : null}
            <ItemsSection list={list} />
            {list.kind === 'Customer' ? <CustomersGate list={list} /> : null}
          </>
        ) : <p className="text-sm text-muted-foreground">Salve a tabela para adicionar produtos{draft.kind === 'Customer' ? ' e clientes' : ''}.</p>}
      </div>
    </SidePanel>
  )
}

function ItemsSection({ list }: { list: PriceListView }) {
  const client = useQueryClient()
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const items = useListPriceListItems(list.id, { q: q || undefined, page, pageSize: 20 })
  const [editing, setEditing] = useState<{ productId: string; price: string | null } | null>(null)
  const [adding, setAdding] = useState<ComboOption | null>(null)
  const [error, setError] = useState<string | null>(null)
  const derived = list.ruleKind !== 'Fixed'
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getListPriceListItemsQueryKey(list.id) })
    await client.invalidateQueries({ queryKey: getListPriceListsQueryKey() })
  }

  const savePrice = async (productId: string, price: string | null) => {
    if (price === null || Number(price) <= 0) { setError('Informe um preço maior que zero.'); return }
    try { await setPriceListItem(list.id, productId, { price: Number(price) }); notifySuccess('Preço salvo'); setEditing(null); setAdding(null); setError(null); await refresh() } catch (e) { setError(message(e, 'Não foi possível salvar o preço.')) }
  }

  const data = items.data
  return (
    <section id="tabela-produtos" aria-labelledby="tabela-produtos-titulo" className="space-y-2">
      <h3 id="tabela-produtos-titulo" className="flex items-center font-semibold">Produtos{derived ? <Dica nome="Exceção" texto={PRICE_LIST_DICAS.excecao} /> : null}</h3>
      <FormError message={error ?? undefined} />
      <input aria-label="Buscar produto na tabela" placeholder="Buscar pelo nome" value={q} onChange={(e) => { setQ(e.target.value); setPage(1) }} className={inputClass} />
      {list.isDefault ? <p className="text-sm text-muted-foreground">O preço da tabela padrão é alterado na ficha de cada produto.</p> : (
        <Can perm="catalog.edit_price">
          <div className="flex flex-wrap items-end gap-2">
            <div className="min-w-56 flex-1">
              <Combobox aria-label="Adicionar produto" placeholder="Adicionar produto" queryKey={['price-list-add-product', list.id]} value={adding?.id ?? null} selected={adding}
                search={async (term) => (await lookupCatalog({ q: term })).map((h) => ({ id: h.productId, label: h.description, hint: h.price != null ? `Padrão R$ ${h.price.toFixed(2).replace('.', ',')}` : undefined }))}
                onChange={(o) => { setAdding(o); setEditing(o ? { productId: o.id, price: null } : null) }} />
            </div>
            {adding && editing ? (
              <>
                <MoneyInput aria-label={`Preço de ${adding.label}`} value={editing.price} onChange={(v) => setEditing({ ...editing, price: v })} className="w-36" />
                <button type="button" className={primary} onClick={() => void savePrice(adding.id, editing.price)}>Salvar preço</button>
              </>
            ) : null}
          </div>
        </Can>
      )}
      {items.isPending ? <Skeleton className="h-24" /> : items.isError ? <ErrorState title="Não foi possível carregar os produtos da tabela." onRetry={() => items.refetch()} /> : !data || data.items.length === 0 ? (
        <EmptyState title={q ? 'Nenhum produto com esse nome.' : 'Nenhum produto com preço nesta tabela.'}
          description={list.ruleKind === 'ReferenceCost' ? 'Use "Gerar preços pelo custo" para preencher a tabela.' : list.ruleKind === 'BaseList' ? 'Os produtos aparecem aqui quando têm preço na tabela base.' : 'Adicione produtos com o preço desta tabela.'} />
      ) : (
        <ul className="divide-y divide-border rounded-md border border-border">
          {data.items.map((i) => (
            <li key={i.productId} className="flex flex-wrap items-center gap-2 px-3 py-2 text-sm">
              <span className="min-w-40 flex-1">{i.description}{i.isActive ? null : <StatusChip tone="neutral" className="ml-2">Inativo</StatusChip>}</span>
              {i.isException ? <StatusChip tone="info">Exceção</StatusChip> : null}
              {i.basePrice != null ? <span className="text-xs text-muted-foreground">Base <Money value={i.basePrice} /></span> : null}
              {editing?.productId === i.productId && !adding ? (
                <span className="flex items-center gap-2">
                  <MoneyInput aria-label={`Preço de ${i.description}`} value={editing.price} onChange={(v) => setEditing({ ...editing, price: v })} className="w-32" />
                  <button type="button" className={primary} onClick={() => void savePrice(i.productId, editing.price)}>Salvar preço</button>
                  <button type="button" className={button} onClick={() => setEditing(null)}>Cancelar</button>
                </span>
              ) : (
                <>
                  <b className="tabular-nums">{i.price != null ? <Money value={i.price} /> : 'Sem preço'}</b>
                  {list.isDefault ? null : (
                    <Can perm="catalog.edit_price">
                      <button type="button" className="font-semibold text-primary hover:underline" onClick={() => { setAdding(null); setEditing({ productId: i.productId, price: i.price != null ? String(i.price) : null }) }}>
                        {derived && !i.hasOwnPrice ? 'Preço fixo' : 'Alterar'}
                      </button>
                      {i.hasOwnPrice ? (
                        <ConfirmDialog verb={derived ? 'Voltar à regra' : 'Tirar da tabela'} done={derived ? 'Voltou à regra' : 'Produto tirado da tabela'}
                          title={derived ? `Voltar ${i.description} à regra?` : `Tirar ${i.description} desta tabela?`}
                          description={derived ? 'O preço volta a ser o da regra da tabela.' : 'Nas vendas, ele passa a usar a próxima tabela da ordem (no fim, a padrão).'}
                          onConfirm={async () => { await removePriceListItem(list.id, i.productId); await refresh() }}
                          trigger={<button type="button" className="font-semibold text-primary hover:underline">{derived ? 'Voltar à regra' : 'Tirar'}</button>} />
                      ) : null}
                    </Can>
                  )}
                </>
              )}
            </li>
          ))}
        </ul>
      )}
      {data && data.total > data.pageSize ? (
        <div className="flex items-center justify-between text-sm">
          <button type="button" className={button} disabled={page <= 1} onClick={() => setPage(page - 1)}>Anterior</button>
          <span className="tabular-nums">Página {page} de {Math.ceil(data.total / data.pageSize)}</span>
          <button type="button" className={button} disabled={page * data.pageSize >= data.total} onClick={() => setPage(page + 1)}>Próxima</button>
        </div>
      ) : null}
    </section>
  )
}

/** Os clientes da tabela mostram nomes de terceiros: exigem também a permissão de ver Terceiros (revisão B2). */
function CustomersGate({ list }: { list: PriceListView }) {
  const canSeeParties = useCan('parties.view')
  return canSeeParties
    ? <CustomersSection list={list} />
    : <p className="text-sm text-muted-foreground">Ver e vincular os clientes desta tabela exige a permissão de ver Terceiros. Fale com o administrador.</p>
}

function CustomersSection({ list }: { list: PriceListView }) {
  const client = useQueryClient()
  const customers = useListPriceListCustomers(list.id)
  const [picked, setPicked] = useState<ComboOption | null>(null)
  const [moving, setMoving] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const refresh = async () => {
    await client.invalidateQueries({ queryKey: getListPriceListCustomersQueryKey(list.id) })
    await client.invalidateQueries({ queryKey: getListPriceListsQueryKey() })
  }

  const link = async (replace: boolean) => {
    if (!picked) return
    try {
      await addPriceListCustomer(list.id, { partyId: picked.id, replace })
      notifySuccess(replace ? 'Cliente movido para esta tabela' : 'Cliente vinculado')
      setPicked(null); setMoving(null); setError(null)
      await refresh()
    } catch (e) {
      if (e instanceof ApiError && e.code === 'customer_has_price_list') { setMoving(e.message); return }
      setError(message(e, 'Não foi possível vincular o cliente.'))
    }
  }

  return (
    <section id="tabela-clientes" aria-labelledby="tabela-clientes-titulo" className="space-y-2">
      <h3 id="tabela-clientes-titulo" className="font-semibold">Clientes</h3>
      <FormError message={error ?? undefined} />
      <Can perm="catalog.edit_price">
        <div className="flex flex-wrap items-end gap-2">
          <div className="min-w-56 flex-1">
            <Combobox aria-label="Vincular cliente" placeholder="Buscar cliente" queryKey={['price-list-customers', list.id]} value={picked?.id ?? null} selected={picked}
              search={async (term) => (await searchPriceListCustomers({ q: term })).map((c) => ({ id: c.partyId, label: c.name }))} onChange={(o) => { setPicked(o); setMoving(null) }} />
          </div>
          <button type="button" className={primary} disabled={!picked} onClick={() => void link(false)}>Vincular cliente</button>
        </div>
        {moving ? (
          <p role="status" className="flex flex-wrap items-center gap-2 text-sm text-warn-ink">{moving}
            <button type="button" className={button} onClick={() => void link(true)}>Mover para esta</button>
          </p>
        ) : null}
      </Can>
      {customers.isPending ? <Skeleton className="h-16" /> : customers.isError ? <ErrorState title="Não foi possível carregar os clientes." onRetry={() => customers.refetch()} /> : (customers.data ?? []).length === 0 ? (
        <EmptyState title="Nenhum cliente nesta tabela." description="Vincule os clientes que compram por estes preços. Cada cliente tem uma tabela só." />
      ) : (
        <ul className="divide-y divide-border rounded-md border border-border">
          {(customers.data ?? []).map((c) => (
            <li key={c.partyId} className="flex items-center gap-2 px-3 py-2 text-sm">
              <span className="flex-1">{c.name}</span>
              <Can perm="catalog.edit_price">
                <ConfirmDialog verb="Desvincular" done="Cliente desvinculado" title={`Desvincular ${c.name}?`} description="Nas próximas vendas, ele passa a pagar o preço do canal ou da padrão."
                  onConfirm={async () => { await removePriceListCustomer(list.id, c.partyId); await refresh() }}
                  trigger={<button type="button" className="font-semibold text-primary hover:underline">Desvincular</button>} />
              </Can>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

function CostGeneration({ list }: { list: PriceListView }) {
  const client = useQueryClient()
  const [preview, setPreview] = useState<CostPricePreview | null>(null)
  const [error, setError] = useState<string | null>(null)
  // A prévia vem em páginas de até 500 produtos; cada confirmação gera a página que a pessoa viu.
  const load = async (page = 1) => {
    setError(null)
    try { setPreview(await previewPriceListCostPrices(list.id, { page, pageSize: COST_PAGE_SIZE })) } catch (e) { setError(message(e, 'Não foi possível calcular a prévia.')) }
  }

  const changes = preview?.rows.filter((r) => r.newPrice != null && r.newPrice !== r.currentPrice) ?? []
  const pages = preview ? Math.max(1, Math.ceil(preview.total / preview.pageSize)) : 1
  return (
    <Can perm="pricing.view">
      <section aria-label="Gerar preços pelo custo" className="space-y-2 rounded-md border border-border p-3">
        <p className="text-sm">A tabela pelo custo não muda sozinha: gere os preços quando quiser atualizar, depois de conferir a prévia.</p>
        <FormError message={error ?? undefined} />
        <ConfirmDialog size="lg" verb="Gerar preços" done="Preços gerados" title={`Gerar os preços de ${list.name} pelo custo?`} onOpen={() => void load()}
          description={preview
            ? `${String(changes.length)} preço(s) mudam${pages > 1 ? ` nesta página (${String(preview.page)} de ${String(pages)}, ${String(preview.total)} produtos)` : ''}. Exceções e produtos sem custo ficam como estão.`
            : 'Calculando a prévia…'}
          impact={preview ? (
            <>
            {pages > 1 ? (
              <div className="mb-2 flex items-center gap-2 text-sm">
                <button type="button" className={button} disabled={preview.page <= 1} onClick={() => void load(preview.page - 1)}>Página anterior</button>
                <button type="button" className={button} disabled={preview.page >= pages} onClick={() => void load(preview.page + 1)}>Próxima página</button>
              </div>
            ) : null}
            <ul className="max-h-64 divide-y divide-border overflow-auto text-sm">
              {preview.rows.map((r) => (
                <li key={r.productId} className="flex flex-wrap items-center gap-2 py-1">
                  <span className="flex-1">{r.description}</span>
                  {r.reason ? <span className="text-xs text-muted-foreground">{r.reason}</span> : (
                    <span className="tabular-nums">{r.currentPrice != null ? <Money value={r.currentPrice} /> : 'sem preço'} → <b><Money value={r.newPrice ?? 0} /></b></span>
                  )}
                </li>
              ))}
            </ul>
            </>
          ) : undefined}
          onConfirm={async () => {
            if (!preview) return
            await applyPriceListCostPrices(list.id, { version: preview.version, lines: changes.map((r) => ({ productId: r.productId, expectedPrice: r.newPrice ?? 0 })) })
            await client.invalidateQueries({ queryKey: getListPriceListItemsQueryKey(list.id) })
          }}
          trigger={<button type="button" className={primary}>Gerar preços pelo custo</button>} />
      </section>
    </Can>
  )
}

/** "Qual preço o cliente paga?" (CA 14): a resolução do servidor para um produto, canal e cliente. */
function Simulator() {
  const [product, setProduct] = useState<ComboOption | null>(null)
  const [customer, setCustomer] = useState<ComboOption | null>(null)
  const [channel, setChannel] = useState('DirectSale')
  const [result, setResult] = useState<PriceResolutionView | null>(null)
  const [error, setError] = useState<string | null>(null)
  const canEditPrice = useCan('catalog.edit_price')
  const canSeeParties = useCan('parties.view')
  const canPickCustomer = canEditPrice && canSeeParties
  const run = async () => {
    if (!product) return
    setError(null)
    try {
      setResult(await resolveProductPrice({ productId: product.id, channel: channel as never, customerId: customer?.id }))
    } catch (e) { setError(message(e, 'Não foi possível consultar o preço.')) }
  }

  return (
    <section aria-labelledby="simular-titulo" className="mt-6 space-y-3 rounded-lg border border-border bg-card p-3">
      <h2 id="simular-titulo" className="flex items-center font-semibold">Qual preço o cliente paga?<Dica nome="Ordem da resolução" texto={PRICE_LIST_DICAS.ordem} /></h2>
      <FormError message={error ?? undefined} />
      <FormGrid>
        <Field label="Produto" size="lg">
          {(p) => <Combobox {...p} placeholder="Buscar produto" queryKey={['price-simulator-product']} value={product?.id ?? null} selected={product}
            search={async (term) => (await lookupCatalog({ q: term })).map((h) => ({ id: h.productId, label: h.description }))} onChange={(o) => { setProduct(o); setResult(null) }} />}
        </Field>
        <Field label="Canal" size="md">
          {(p) => <select {...p} value={channel} onChange={(e) => { setChannel(e.target.value); setResult(null) }} className={inputClass}>{CHANNEL_CHOICES.map((c) => <option key={c} value={c}>{CHANNEL_LABELS[c]}</option>)}</select>}
        </Field>
        {canPickCustomer ? (
          <Field label="Cliente" size="lg" hint="Vazio: sem tabela de cliente.">
            {(p) => <Combobox {...p} placeholder="Buscar cliente" queryKey={['price-simulator-customer']} value={customer?.id ?? null} selected={customer}
              search={async (term) => (await searchPriceListCustomers({ q: term })).map((c) => ({ id: c.partyId, label: c.name }))} onChange={(o) => { setCustomer(o); setResult(null) }} />}
          </Field>
        ) : null}
      </FormGrid>
      <button type="button" className={primary} disabled={!product} onClick={() => void run()}>Consultar preço</button>
      {result ? (
        <p role="status" className="text-sm">
          {result.price != null
            ? <>Paga <b className="tabular-nums"><Money value={result.price} /></b> pela {ORIGIN_LABELS[result.origin ?? 'Default']} “{result.priceListName}” (versão {result.priceListVersion}).</>
            : 'Este produto não tem preço em nenhuma tabela que vale aqui. Defina o preço na ficha do produto.'}
        </p>
      ) : null}
    </section>
  )
}

/** "Usada por: {contas}" (MKT-00h): as contas de canal que publicam o preço desta tabela. Sem a permissão de canais ou com erro, some. */
function UsedBy({ listId }: { listId: string }) {
  const query = useListChannelAccountsByPriceList(listId, { query: { retry: false } })
  if (!query.data || query.data.length === 0) return null
  return (
    <p className="text-sm">
      <span className="text-muted-foreground">Usada por: </span>
      {query.data.map((a) => (a.publishPriceEnabled ? a.name : `${a.name} (envio de preço desligado)`)).join(', ')}
    </p>
  )
}
