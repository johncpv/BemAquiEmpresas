import { useQueryClient } from '@tanstack/react-query'
import { useNavigate } from '@tanstack/react-router'
import { createPartnerApp, getListPartnerAppsQueryKey, useGetPartnerAppOptions } from '@/api/generated/bemaqui'
import { notifySuccess } from '@/components/ui/messages'
import { ErrorState, Skeleton } from '@/components/ui/states'
import { PageHeading } from '@/shell/PageHeading'
import { PartnerAppForm } from './PartnerAppForm'

/** Novo aplicativo (INT-11 CA 5): nasce em Rascunho, sem credencial e sem empresa; abre o detalhe com o próximo passo "Liberar para teste". */
export function NewPartnerAppPage() {
  const options = useGetPartnerAppOptions()
  const navigate = useNavigate()
  const client = useQueryClient()
  return (
    <>
      <PageHeading title="Novo aplicativo" description="Cadastre o aplicativo do parceiro. Ele nasce em Rascunho e só conecta depois de homologado e liberado para a empresa." />
      {options.isPending ? <Skeleton className="h-96" /> : options.isError ? <ErrorState title="Não foi possível carregar os escopos." onRetry={() => options.refetch()} /> : (
        <PartnerAppForm options={options.data} submitLabel="Criar aplicativo" busyLabel="Criando…"
          onSubmit={async (input) => {
            const app = await createPartnerApp(input)
            notifySuccess('Aplicativo criado')
            await client.invalidateQueries({ queryKey: getListPartnerAppsQueryKey() })
            void navigate({ to: '/plataforma/aplicativos-parceiros/$clientId', params: { clientId: app.clientId } })
          }} />
      )}
    </>
  )
}
