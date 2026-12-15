import { useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { getGetBankProductionReleaseQueryKey, requestBankProductionRelease, useGetBankProductionRelease } from '@/api/generated/bemaqui'
import { ReleaseBlock, type ReleaseTexts } from './ReleaseBlock'

const TEXTS: ReleaseTexts = {
  title: 'Cobrança real',
  dica: 'Enquanto a cobrança real não é liberada pelo BemAqui, a conexão pode ser testada, mas boleto, webhook e extrato ficam bloqueados. Quem pede é o Proprietário; quem aprova é o BemAqui. A liberação vale para a empresa inteira.',
  verb: 'Pedir liberação da cobrança real',
  dialog: 'O BemAqui confere a evidência desta conta (sem nenhum segredo) e responde no sino e por e-mail.',
  loadError: 'Não foi possível carregar a situação da cobrança real.',
  pending: (r) => `O BemAqui confere a evidência e responde no sino e por e-mail${r.pendingSubjectName ? ` (conta ${r.pendingSubjectName})` : ''}.`,
  released: <p className="text-sm text-muted-foreground">Os boletos desta empresa são cobrança de verdade. Emitir, registrar o webhook e importar o extrato estão liberados.</p>,
}

/** Bloco "Cobrança real" da conta do Inter (LIB-01 CA 1, 2, 3, 6 e 7; ADR 0064). */
export function BankReleaseSection({ bankAccountId, stamp, className }: { bankAccountId: string; stamp?: string | null; className?: string }) {
  const client = useQueryClient()
  const params = { bankAccountId }
  const view = useGetBankProductionRelease(params)
  const { refetch } = view
  // Testar conexão ou trocar credenciais muda as pré-condições (e pode derrubar o pedido): relê a situação.
  useEffect(() => { void refetch() }, [stamp, refetch])

  return (
    <ReleaseBlock
      query={view}
      texts={TEXTS}
      className={className}
      onRequest={async () => {
        const next = await requestBankProductionRelease({ bankAccountId, acknowledged: true })
        client.setQueryData(getGetBankProductionReleaseQueryKey(params), next)
      }}
    />
  )
}
