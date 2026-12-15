import { ErrorState } from '@/components/ui/states'
import { isChunkLoadError } from '@/lib/chunk-reload'

/** Estado de erro padrão das telas (PERF-01): chunk que sumiu depois de um deploy pede recarregar; outro erro, tentar de novo. */
export function RouteError({ error, reset }: { error: unknown; reset?: () => void }) {
  if (isChunkLoadError(error)) {
    return <ErrorState title="O sistema foi atualizado." message="Recarregue a página para continuar." retryLabel="Recarregar" onRetry={() => location.reload()} />
  }
  return <ErrorState onRetry={reset} />
}
