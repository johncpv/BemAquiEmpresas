import { Download } from 'lucide-react'
import { useState } from 'react'
import { getDownloadIntegrationRoadmapPdfUrl } from '@/api/generated/bemaqui'
import { ApiError, apiDownload } from '@/api/http'
import { businessToday, hasRoadmap } from './overview'

const small = 'inline-flex min-h-11 items-center justify-center gap-1.5 rounded-md border border-border bg-card px-3 py-1.5 text-sm font-semibold disabled:opacity-60'

/**
 * "Baixar roteiro" (ITG-06): o PDF do checklist (passos, Marque/Não marque, situação de hoje e a data) para repassar ao gerente do banco, à contadora ou ao
 * financeiro. Quem vê o cartão baixa (a mesma leitura da Central); no Inter, um por conta (<paramref name="accountId"/>). O arquivo não traz segredo.
 */
export function RoadmapDownload({ integration, accountId }: { integration: string; accountId?: string | null }) {
  const [state, setState] = useState<'idle' | 'loading' | 'error'>('idle')
  const [message, setMessage] = useState('')
  if (!hasRoadmap(integration)) return null
  const download = async () => {
    setState('loading')
    try {
      // Revisão de segurança da ITG-06 (B3): o nome do servidor (com o apelido da conta, sanitizado); o daqui só se o cabeçalho não vier.
      await apiDownload(getDownloadIntegrationRoadmapPdfUrl(integration, accountId ? { subjectId: accountId } : undefined), `roteiro-${integration}-${businessToday()}.pdf`, {
        serverFileName: true,
      })
      setState('idle')
    } catch (error) {
      setMessage(error instanceof ApiError && error.message ? error.message : 'O roteiro não foi gerado. Verifique a conexão e tente de novo.')
      setState('error')
    }
  }

  return (
    <div className="space-y-1 pt-1">
      <button type="button" className={small} disabled={state === 'loading'} aria-busy={state === 'loading'} onClick={() => void download()}>
        <Download aria-hidden="true" className="size-4" />
        {state === 'loading' ? 'Gerando o roteiro…' : 'Baixar roteiro'}
      </button>
      {state === 'error' ? (
        <p role="alert" className="text-xs text-crit">
          {message}
        </p>
      ) : null}
    </div>
  )
}
