import type { QueryClient } from '@tanstack/react-query'
import { getDownloadRfqRequestPdfUrl, getGetRfqQueryKey, getGetRfqTermsQueryKey } from '@/api/generated/bemaqui'
import type { RfqDetail, RfqSupplierView } from '@/api/generated/model'
import { ApiError, apiDownload } from '@/api/http'
import { rfqRequestFileName } from './rfqs'

/**
 * Baixa o pedido de cotação de um fornecedor (EXP-03 CA 1); devolve a mensagem de erro do servidor (409 da cotação fechada, 404) ou null. O primeiro
 * PDF congela as condições da cotação (COM-10b, revisão de segurança M2): a cotação e a aba Termos são recarregadas.
 */
export async function downloadRfqRequest(rfq: Pick<RfqDetail, 'id' | 'number'>, supplier: Pick<RfqSupplierView, 'id' | 'partyName'>, client?: QueryClient): Promise<string | null> {
  try {
    await apiDownload(getDownloadRfqRequestPdfUrl(rfq.id, supplier.id), rfqRequestFileName(rfq.number, supplier.partyName))
    await Promise.all([
      client?.invalidateQueries({ queryKey: getGetRfqQueryKey(rfq.id) }),
      client?.invalidateQueries({ queryKey: getGetRfqTermsQueryKey(rfq.id) }),
    ])
    return null
  } catch (e) {
    return e instanceof ApiError ? e.message : 'Não foi possível gerar o PDF. Verifique a conexão e tente de novo.'
  }
}

/** O mapa comparativo sai da cotação aberta com ao menos uma resposta, da concluída e da cancelada (EXP-03 CA 2). */
export const canDownloadComparison = (rfq: Pick<RfqDetail, 'status' | 'suppliers'>) => rfq.status !== 'Open' || rfq.suppliers.some((s) => s.responded)
