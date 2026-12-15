import * as Dialog from '@radix-ui/react-dialog'
import { useState } from 'react'
import { useGetConfigurationValidationPreview, validateConfiguration } from '@/api/generated/bemaqui'
import type { ConfigurationIssue, ConfigurationView } from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { Dica } from '@/help/Dica'
import { CONFIGURATOR_DICAS } from './dicas'
import { btn, btnPrimary, input } from './fields'
import { focusProblem } from './memorial'
import { AMENDMENT_ACK } from './memorial-revision'

/**
 * "Validar memorial" (CA 23 a 31): a prévia mostra os ajustes, as medidas estimadas, os alertas, o teto da lista da OS, o registro profissional, o aviso de
 * responsabilidade e a declaração. O 2FA é pedido pelo próprio cliente da API (a recusa repete a chamada depois do código); a observação nunca se perde.
 * Lista mudou (409): "Ver o que mudou" recarrega sem apagar a observação; pendência (409): "Ir ao primeiro problema".
 */
export function ValidateDialog({ view, onClose, refresh }: { view: ConfigurationView; onClose: () => void; refresh: () => Promise<void> }) {
  const preview = useGetConfigurationValidationPreview(view.id!, { query: { gcTime: 0 } })
  const [notes, setNotes] = useState('')
  const [agreed, setAgreed] = useState(false)
  const [amendmentAck, setAmendmentAck] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<{ message: string; code?: string; issues?: ConfigurationIssue[] } | null>(null)
  const p = preview.data
  const issues = error?.issues ?? p?.issues ?? []
  const canValidate = !!p && p.canValidate && issues.length === 0 && agreed && (!p.amendmentWarning || amendmentAck) && notes.length <= 500 && !busy

  const validate = async () => {
    setBusy(true); setError(null)
    try {
      await validateConfiguration(view.id!, { version: view.version, notes: notes.trim() || null })
      await refresh()
      notifySuccess('Validado')
      onClose()
    } catch (e) {
      if (e instanceof ApiError) {
        const list = Array.isArray(e.data.issues) ? (e.data.issues as ConfigurationIssue[]) : undefined
        setError({ message: e.message, code: e.code, issues: list })
      } else setError({ message: 'Não foi possível validar. Tente de novo.' })
    } finally {
      setBusy(false)
    }
  }
  const seeChanges = async () => { await refresh(); await preview.refetch(); setError(null) }
  const goToProblem = () => { onClose(); focusProblem(issues) }

  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o) onClose() }}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-foreground/30" />
        <Dialog.Content className="fixed left-1/2 top-1/2 z-50 flex max-h-[calc(100dvh-32px)] w-[min(640px,calc(100vw-32px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-md border border-border bg-popover text-popover-foreground shadow-lg max-sm:inset-0 max-sm:max-h-none max-sm:w-full max-sm:translate-x-0 max-sm:translate-y-0 max-sm:rounded-none">
          <div className="flex-1 space-y-4 overflow-y-auto p-5 text-sm">
            <Dialog.Title className="text-base font-semibold">Validar {view.number}{view.revision > 0 ? ` rev. ${view.revision}` : ''}<Dica nome="Validar" texto={CONFIGURATOR_DICAS.validar} /></Dialog.Title>
            <Dialog.Description className="text-muted-foreground">Depois de validado, o memorial não muda mais. Para mudar, use "Revisar memorial".</Dialog.Description>
            {preview.isPending ? <div className="space-y-2"><Skeleton className="h-6" /><Skeleton className="h-24" /></div> : null}
            {preview.isError ? <ErrorState title="Não foi possível preparar a validação." message={preview.error instanceof Error ? preview.error.message : undefined} onRetry={() => void preview.refetch()} /> : null}
            {p ? (
              <>
                {issues.length > 0 ? (
                  <div role="alert" className="space-y-1 rounded-md border border-crit bg-crit-soft px-3 py-2 text-crit-ink">
                    <p className="font-semibold">Falta resolver antes de validar:</p>
                    <ul className="list-disc pl-5">{issues.map((i, n) => <li key={`${i.kind}-${n}`}>{i.title}</li>)}</ul>
                    <button type="button" className={btn} onClick={goToProblem}>Ir ao primeiro problema</button>
                  </div>
                ) : null}
                <Block title="Ajustes manuais" empty="Nenhum ajuste: a lista é a que o configurador calculou." items={p.adjustments} />
                {p.estimatedLabels.length > 0 ? <p className="rounded-md border border-warn bg-warn-soft px-3 py-2 text-warn-ink">Medidas estimadas (ninguém informou): {p.estimatedLabels.join(', ')}.</p> : null}
                {p.alerts.length > 0 ? <Block title="Alertas" items={p.alerts} /> : null}
                {p.lineCount > p.bomMaxLines ? <p className="rounded-md border border-warn bg-warn-soft px-3 py-2 text-warn-ink">A lista tem {p.lineCount} linhas. A lista de materiais da OS aceita até {p.bomMaxLines}: a Engenharia vai precisar dividir.</p> : null}
                {p.amendmentWarning ? (
                  <label className="flex items-start gap-2 rounded-md border border-warn bg-warn-soft px-3 py-2 text-warn-ink">
                    <input type="checkbox" checked={amendmentAck} onChange={(e) => setAmendmentAck(e.target.checked)} className="mt-1" />
                    <span><b>Esta mudança altera o que foi vendido.</b> {AMENDMENT_ACK}. O contrato não muda sozinho: o aditivo é criado e aprovado à parte.</span>
                  </label>
                ) : null}
                <p><b>Registro profissional:</b> {p.responsibleRegister ?? 'Sem registro profissional no cadastro. O memorial será validado sem registro.'}</p>
                <div className="rounded-md border border-border bg-muted px-3 py-2"><p className="font-semibold">Aviso de responsabilidade</p><p className="whitespace-pre-line">{p.responsibilityNotice}</p></div>
                <label className="flex items-start gap-2"><input type="checkbox" checked={agreed} onChange={(e) => setAgreed(e.target.checked)} className="mt-1" /><span>{p.declaration}</span></label>
                <label className="block space-y-1"><span className="font-medium">Observação (opcional)</span>
                  <textarea className={input} rows={3} maxLength={500} value={notes} onChange={(e) => setNotes(e.target.value)} />
                </label>
              </>
            ) : null}
            <div role="status" aria-live="polite">
              {busy ? 'Validando…' : null}
              {error && !error.issues ? (
                <div role="alert" className="space-y-2 rounded-md border border-crit bg-crit-soft px-3 py-2 text-crit-ink">
                  <p>{error.message}</p>
                  {error.code === 'concurrency_conflict' ? <button type="button" className={btn} onClick={() => void seeChanges()}>Ver o que mudou</button> : null}
                </div>
              ) : null}
            </div>
          </div>
          <div className="flex justify-end gap-2 border-t border-border p-3">
            <Dialog.Close className={btn}>Fechar</Dialog.Close>
            <button type="button" className={btnPrimary} disabled={!canValidate} onClick={() => void validate()}>Validar memorial</button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}

function Block({ title, items, empty }: { title: string; items: readonly string[]; empty?: string }) {
  return (
    <div>
      <p className="font-semibold">{title}</p>
      {items.length === 0 ? <p className="text-muted-foreground">{empty}</p> : <ul className="list-disc pl-5">{items.map((t) => <li key={t}>{t}</li>)}</ul>}
    </div>
  )
}
