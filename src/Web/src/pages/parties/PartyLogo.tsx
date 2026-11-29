import { useQuery } from '@tanstack/react-query'
import { getDownloadPartyLogoUrl, removePartyLogo, uploadPartyLogo } from '@/api/generated/bemaqui'
import type { PartyDetail } from '@/api/generated/model'
import { apiBlobUrl } from '@/api/http'
import { FormSection } from '@/components/form/form'
import { ImageUpload } from '@/components/ui/image-upload'
import { notifySuccess } from '@/components/ui/messages'
import { Dica } from '@/help/Dica'
import { cn } from '@/lib/utils'

/** Imagem do logo do terceiro (só a limpa, pela rota do terceiro), como endereço local; o mesmo id nunca muda, então fica em cache na sessão. */
export function usePartyLogo(partyId: string, logoId?: string | null) {
  return useQuery({
    queryKey: ['party-logo', partyId, logoId],
    queryFn: () => apiBlobUrl(getDownloadPartyLogoUrl(partyId, logoId!)),
    enabled: !!logoId,
    staleTime: Infinity,
  })
}

/** Miniatura do logo na lista de terceiros (CAD-07 CA 2): só quando há logo limpo; sem logo, nada (a lista fica como antes). */
export function PartyLogoThumb({ partyId, logoId, className }: { partyId: string; logoId?: string | null; className?: string }) {
  const logo = usePartyLogo(partyId, logoId)
  if (!logoId || logo.isError) return null
  if (!logo.data) return <span aria-hidden="true" className={cn('block size-8 shrink-0 animate-pulse rounded bg-muted', className)} />
  return <img src={logo.data} alt="" className={cn('size-8 shrink-0 rounded border border-border bg-card object-contain p-0.5', className)} />
}

/**
 * Logo do terceiro na aba Dados (CAD-07 CA 1): o componente da UX-01 (ajuste e prévia), trocar e remover com `parties.edit`. Aparece no cabeçalho do
 * orçamento, do contrato e do aditivo (cliente) e do pedido de compra e da cotação (fornecedor).
 */
export function PartyLogo({ party, canEdit, onChanged }: { party: PartyDetail; canEdit: boolean; onChanged: () => Promise<unknown> }) {
  const current = party.logo
  const image = usePartyLogo(party.id, current?.logoId)
  const upload = async (file: File) => {
    const result = await uploadPartyLogo(party.id, { file })
    notifySuccess(result.pending ? 'Logo enviado. Aguardando verificação' : 'Logo salvo')
    await onChanged()
  }
  const remove = async () => {
    await removePartyLogo(party.id)
    await onChanged()
  }
  return (
    <FormSection title="Logo" description="Opcional. Sai no cabeçalho dos documentos feitos para este terceiro, ao lado do logo da sua empresa." grid="none">
      <div className="space-y-2">
        <p className="inline-flex items-center text-xs text-muted-foreground">
          Onde o logo aparece
          <Dica nome="Logo do terceiro" texto="Orçamento, contrato e aditivo (cliente); pedido de compra e pedido de cotação (fornecedor). Nota fiscal e boleto seguem o padrão oficial, sem o logo. No documento aprovado, o logo fica o da aprovação, mesmo que você troque depois." />
        </p>
        <ImageUpload preset="logo" noun="logo" frame="wide" canEdit={canEdit} pending={current?.pending}
          currentUrl={image.data ?? null} currentAlt={`Logo de ${party.legalName}`} loading={!!current?.logoId && image.isPending} loadError={image.isError}
          hint="PNG, JPG, WebP ou SVG, de qualquer tamanho: o sistema corta a margem vazia, reduz e comprime, e mostra a prévia antes de salvar."
          onUpload={upload} onRemove={current?.logoId || current?.pending ? remove : undefined} />
      </div>
    </FormSection>
  )
}
