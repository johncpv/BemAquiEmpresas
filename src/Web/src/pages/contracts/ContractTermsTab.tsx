import type { TermsBlock } from '@/api/generated/model'
import { TermsBlocks } from '@/components/terms/TermsBlocks'
import { TERMS_DICAS } from '@/components/terms/terms-editor'
import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'

/** Cláusulas do contrato (COM-10a CA 16): congeladas na aprovação, só leitura; mudança só por aditivo. */
export function ContractTermsTab({ blocks }: { blocks: readonly TermsBlock[] }) {
  return (
    <section aria-label="Cláusulas do contrato" className="space-y-3">
      <p className="flex flex-wrap items-center gap-2 text-sm text-muted-foreground">
        <StatusChip tone="info">Congelado na aprovação</StatusChip>
        Mudança só por aditivo.
        <Dica nome="Texto congelado" texto={TERMS_DICAS.congelado} />
      </p>
      <div className="rounded-md border border-border bg-card p-3"><TermsBlocks blocks={blocks} /></div>
    </section>
  )
}
