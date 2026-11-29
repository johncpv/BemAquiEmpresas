import { useQueryClient } from '@tanstack/react-query'
import { getGetCompanyProfileQueryKey, getGetTenantPublicContextQueryKey, uploadCompanyLogo } from '@/api/generated/bemaqui'
import type { CompanyProfileDto } from '@/api/generated/model'
import { ImageUpload } from '@/components/ui/image-upload'
import { notifySuccess } from '@/components/ui/messages'

/**
 * Logo da empresa (CAD-06 CA 5 e 6; UX-01): qualquer PNG, JPG, WebP ou SVG, ajustado no navegador com prévia. O novo fica "Aguardando verificação" até o
 * antivírus liberar; até lá, o anterior continua no topo e no login.
 */
export function CompanyLogo({ profile, canEdit }: { profile: CompanyProfileDto; canEdit: boolean }) {
  const client = useQueryClient()
  const logo = profile.logo

  const upload = async (file: File) => {
    const result = await uploadCompanyLogo({ file })
    notifySuccess(result.pendingNew ? 'Logo enviado. Aguardando verificação' : 'Logo salvo')
    await client.invalidateQueries({ queryKey: getGetCompanyProfileQueryKey() })
    await client.invalidateQueries({ queryKey: getGetTenantPublicContextQueryKey() })
  }

  return (
    <div className="sm:col-span-2">
      <ImageUpload preset="logo" noun="logo" frame="wide" canEdit={canEdit} pending={logo.pendingNew}
        currentUrl={logo.version ? `/api/v1/public/tenant-logo?v=${logo.version}` : null} currentAlt="Logo atual da empresa"
        blockedReason={profile.exists ? undefined : 'Salve os dados da empresa para enviar o logo.'}
        hint="PNG, JPG, WebP ou SVG, de qualquer tamanho: o sistema corta a margem vazia, reduz e comprime, e mostra a prévia antes de salvar. Aparece no topo do sistema, no login e nos documentos."
        onUpload={upload} />
    </div>
  )
}
