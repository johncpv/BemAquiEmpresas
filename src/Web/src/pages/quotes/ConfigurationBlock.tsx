import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { previewQuoteConfigurationUpdate, requestQuoteConfigurationValidation, unlinkQuoteConfiguration, updateQuoteConfiguredItem } from '@/api/generated/bemaqui'
import type { QuoteConfigUpdatePreview, QuoteDetail, QuoteItemConfiguration, QuoteItemView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { useIdempotencyKey } from '@/api/idempotency'
import { Money } from '@/components/ui/money'
import { Tag } from '@/components/ui/tag'
import { Dica } from '@/help/Dica'
import { useCan } from '../use-can'
import { ConfigurePanel } from './ConfigurePanel'
import { configurationChip, QUOTE_CONFIG_DICAS } from './configuration'

interface Props { quote: QuoteDetail; item: QuoteItemView; configuration: QuoteItemConfiguration; editable: boolean; refresh: () => Promise<void> }

/**
 * O memorial do item (CFG-03b CA 20 a 24): chip, número, especificação, "Estimado" e as ações Reconfigurar, Pedir validação, Ver memorial e Desvincular.
 * Quando o memorial mudou depois de aplicado, a faixa "Atualizar o item" mostra o antes e o depois e só muda o item com a confirmação.
 */
export function ConfigurationBlock({ quote, item, configuration, editable, refresh }: Props) {
  const canConfigure = useCan('configurator.configure')
  const canViewMemorial = useCan('configurator.view')
  const [panel, setPanel] = useState(false)
  const [preview, setPreview] = useState<QuoteConfigUpdatePreview | undefined>()
  const [error, setError] = useState<string | undefined>()
  const [done, setDone] = useState<string | undefined>()
  const [confirmUnlink, setConfirmUnlink] = useState(false)
  const idempotency = useIdempotencyKey()
  // I-2: desvincular pede "configurar" do configurador; com o módulo desligado, basta editar o orçamento (é a saída para seguir).
  const canUnlink = canConfigure || configuration.state === 'ModuleOff'
  const chip = configurationChip(configuration)
  const run = async (action: () => Promise<unknown>, message?: string, keepPreview = false) => {
    setError(undefined); setDone(undefined)
    try { await action(); if (!keepPreview) { setPreview(undefined); await refresh() } setDone(message) } catch (e) { setError(e instanceof ApiError ? e.message : 'Não foi possível concluir. Tente de novo.') }
  }

  return (
    <div className="space-y-2 rounded-md border border-border bg-muted/40 p-2 text-xs">
      <div className="flex flex-wrap items-center gap-2">
        <Tag className={chip.tone === 'warn' ? 'border-warn-soft bg-warn-soft text-warn-ink' : chip.tone === 'ok' ? 'border-ok-soft bg-ok-soft text-ok-ink' : undefined}>{chip.label}</Tag>
        <Dica nome={chip.label} texto={configuration.state === 'NeedsEngineering' ? QUOTE_CONFIG_DICAS.depende : configuration.state === 'Reconfigure' ? QUOTE_CONFIG_DICAS.reconfigurar : QUOTE_CONFIG_DICAS.sugestao} />
        <span className="tabular-nums text-muted-foreground">{configuration.number} · revisão {configuration.appliedRevision}</span>
        {configuration.estimatedCount > 0 ? <Tag>Estimado ({configuration.estimatedCount})</Tag> : null}
        {configuration.validationRequested ? <Tag>Validação pedida</Tag> : null}
        {configuration.productOverridden ? <Tag>Produto escolhido por você</Tag> : null}
      </div>
      {configuration.specification.length > 0 ? (
        <p className="flex items-center gap-1 font-semibold">Especificação técnica <Dica nome="Especificação técnica" texto={QUOTE_CONFIG_DICAS.especificacao} /></p>
      ) : null}
      {configuration.specification.length > 0 ? (
        <ul className="flex flex-wrap gap-x-4 gap-y-0.5" aria-label="Especificação do item">
          {configuration.specification.map((s) => <li key={s.label}>{s.label}: <span className="tabular-nums">{s.value}{s.unit ? ` ${s.unit}` : ''}</span>{s.estimated ? ' (estimado)' : ''}</li>)}
        </ul>
      ) : null}
      {configuration.changed ? (
        <div role="status" className="rounded border border-warn-soft bg-warn-soft px-2 py-1 text-warn-ink">
          <p className="font-semibold">O memorial mudou depois de aplicado</p>
          {editable ? (
            preview ? (
              <div className="mt-1 space-y-1">
                <p>Antes: {preview.beforeDescription ?? item.description} · <Money value={preview.beforeUnitPrice} /></p>
                <p>Depois: {preview.after.description}{preview.after.suggestedUnitPrice != null ? <> · <Money value={preview.after.suggestedUnitPrice} /></> : null}{preview.priceKept ? ' (o preço digitado fica)' : ''}</p>
                <button type="button" onClick={() => void run(async () => { await updateQuoteConfiguredItem(quote.id, item.id, { version: quote.version }, idempotency.options); idempotency.renew() }, 'Item atualizado')} className="rounded-md bg-primary px-2 py-1 font-semibold text-primary-foreground">Atualizar o item</button>
              </div>
            ) : <button type="button" onClick={() => void run(async () => setPreview(await previewQuoteConfigurationUpdate(quote.id, item.id)), undefined, true)} className="font-semibold underline">Ver o que muda</button>
          ) : <p>Crie uma revisão do orçamento para usar o memorial atual.</p>}
        </div>
      ) : null}
      <div className="flex flex-wrap items-center gap-3">
        {editable && canConfigure ? <button type="button" onClick={() => setPanel(true)} className="font-semibold text-primary hover:underline">Reconfigurar</button> : null}
        {editable && canConfigure && configuration.state !== 'Validated' && configuration.state !== 'Reconfigure' && !configuration.validationRequested ? <button type="button" onClick={() => void run(() => requestQuoteConfigurationValidation(quote.id, item.id), 'Validação pedida')} className="font-semibold text-primary hover:underline">Pedir validação</button> : null}
        {canViewMemorial ? <Link to="/app/configurador/memoriais" className="font-semibold text-primary hover:underline">Ver memorial</Link> : null}
        {editable && canUnlink && !confirmUnlink ? <button type="button" onClick={() => setConfirmUnlink(true)} className="font-semibold text-muted-foreground hover:underline">Desvincular</button> : null}
      </div>
      {confirmUnlink ? (
        <div role="alertdialog" aria-label="Desvincular o memorial" className="space-y-1 rounded border border-border bg-background px-2 py-1">
          <p>{QUOTE_CONFIG_DICAS.desvincular}</p>
          <div className="flex gap-3">
            <button type="button" onClick={() => void run(async () => { await unlinkQuoteConfiguration(quote.id, item.id, { version: quote.version }, idempotency.options); idempotency.renew(); setConfirmUnlink(false) }, 'Desvinculado')} className="rounded-md bg-primary px-2 py-1 font-semibold text-primary-foreground">Desvincular</button>
            <button type="button" onClick={() => setConfirmUnlink(false)} className="font-semibold text-muted-foreground hover:underline">Cancelar</button>
          </div>
        </div>
      ) : null}
      {error ? <p role="alert" className="text-crit-ink">{error}</p> : null}
      {done ? <p role="status" className="text-ok-ink">{done}</p> : null}
      {panel ? <ConfigurePanel quoteId={quote.id} version={quote.version} item={item} open={panel} onOpenChange={setPanel} onApplied={refresh} /> : null}
    </div>
  )
}
