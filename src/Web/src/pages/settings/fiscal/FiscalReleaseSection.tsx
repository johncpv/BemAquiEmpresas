import { useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { getGetFiscalProductionReleaseQueryKey, requestFiscalProductionRelease, useGetFiscalProductionRelease } from '@/api/generated/bemaqui'
import { ReleaseBlock, type ReleaseTexts } from '@/pages/settings/integrations/ReleaseBlock'

const DICA = 'Enquanto a emissão com valor fiscal não é liberada pelo BemAqui, as notas saem só em homologação, sem valor fiscal. Quem pede é o Proprietário; quem aprova é o BemAqui, que recebe junto o PDF "Baixar para a contadora" do momento do pedido.'

/**
 * Bloco "Emissão com valor fiscal" de Configurações → Fiscal (LIB-02 CA 1 a 3; ADR 0064): situação, pré-condições fiscais de agora e o pedido do Proprietário.
 * Liberada e ainda em homologação, o próximo passo é o diálogo "Ligar a emissão com valor fiscal" desta tela (onTurnOn).
 */
export function FiscalReleaseSection({ production, canEdit, onTurnOn, stamp }: { production: boolean; canEdit: boolean; onTurnOn: () => void; stamp?: string }) {
  const client = useQueryClient()
  // A situação depende das conferências e da configuração: relê quando a tela muda (stamp).
  const view = useGetFiscalProductionRelease()
  const { refetch } = view
  useEffect(() => { void refetch() }, [stamp, refetch])
  const texts: ReleaseTexts = {
    title: 'Emissão com valor fiscal',
    dica: DICA,
    verb: 'Pedir liberação da emissão com valor fiscal',
    dialog: 'O BemAqui confere a evidência (emitente, certificado, conferências e regras fiscais, sem nenhum segredo) e o PDF para a contadora deste momento, e responde no sino e por e-mail.',
    loadError: 'Não foi possível carregar a situação da emissão com valor fiscal.',
    pending: () => 'O BemAqui confere a evidência e o PDF para a contadora e responde no sino e por e-mail.',
    released: production ? (
      <p className="text-sm text-muted-foreground">As notas desta empresa têm valor fiscal.</p>
    ) : (
      <div className="space-y-2">
        <p className="text-sm text-muted-foreground">Liberada pelo BemAqui. Falta ligar o ambiente Produção: até lá, as notas saem em homologação.</p>
        {canEdit ? (
          <button type="button" onClick={onTurnOn} className="min-h-11 rounded-md bg-primary px-3 text-sm font-semibold text-primary-foreground">Ligar a emissão com valor fiscal</button>
        ) : <p className="text-sm text-muted-foreground">Quem liga é quem edita Configurações.</p>}
      </div>
    ),
  }

  return (
    <ReleaseBlock
      query={view}
      texts={texts}
      onRequest={async () => {
        const next = await requestFiscalProductionRelease({ acknowledged: true })
        client.setQueryData(getGetFiscalProductionReleaseQueryKey(), next)
      }}
    />
  )
}
