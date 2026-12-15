import { Copy } from 'lucide-react'
import { useState } from 'react'
import { notifyError } from '@/components/ui/messages'
import { copyHint } from './links'

/**
 * "Copiar o código para o SKU do anúncio" (MKT-00e2 CA 19, U-15): ação só de tela. Copia o código do produto e explica onde colar; nada é gravado no canal nem
 * no cadastro. A próxima importação sugere o vínculo sozinha pelo SKU igual.
 */
export function CopyCodeAction({ code, channelName }: { code: string; channelName?: string | null }) {
  const [copied, setCopied] = useState(false)
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(code)
      setCopied(true)
    } catch {
      notifyError('Não foi possível copiar. Selecione o código e copie à mão.')
    }
  }
  return (
    <div className="space-y-1">
      <button type="button" onClick={() => void copy()} className="inline-flex min-h-11 items-center gap-1.5 rounded-md border border-border bg-card px-3 py-2 text-sm font-semibold">
        <Copy aria-hidden="true" className="size-4" />Copiar o código para o SKU do anúncio
      </button>
      <p role="status" className="text-xs text-muted-foreground">{copied ? <>Código <b className="tabular-nums">{code}</b> copiado. {copyHint(channelName)}</> : null}</p>
    </div>
  )
}
