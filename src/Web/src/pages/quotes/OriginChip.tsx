import { StatusChip } from '@/components/ui/status-chip'
import { Dica } from '@/help/Dica'

export const CONECTA_ORIGIN_DICA = 'Aberto pelo atendimento no Conecta; complete itens e preço'

/** ATD-03b CA 3: chip "Pelo Conecta" (ou "Pelo aplicativo") no pedido de orçamento aberto por aplicativo; nada no orçamento comum. */
export function OriginChip({ origin }: { origin?: string | null }) {
  if (origin !== 'Conecta' && origin !== 'Api') return null
  const conecta = origin === 'Conecta'
  return (
    <span className="inline-flex items-center gap-1">
      <StatusChip tone="info">{conecta ? 'Pelo Conecta' : 'Pelo aplicativo'}</StatusChip>
      <Dica nome="Origem do orçamento" texto={conecta ? CONECTA_ORIGIN_DICA : 'Aberto por um aplicativo conectado; complete itens e preço'} />
    </span>
  )
}
