import { Link } from '@tanstack/react-router'
import { useGetProductChannelLinks, useListChannelAccounts } from '@/api/generated/bemaqui'
import { useCan } from '@/pages/use-can'
import { CopyCodeAction } from './CopyCodeAction'

const primary = 'inline-flex min-h-11 items-center rounded-md bg-primary px-3 py-2 text-sm font-semibold text-primary-foreground'

/**
 * Na tela do produto (MKT-00e2 CA 19, U-15): produto sem anúncio vinculado ganha "Copiar o código para o SKU do anúncio". Com uma conta conectada que publica
 * pelo sistema e `marketplaces.edit`, ganha também "Publicar este produto" (MKT-06a CA 3 e 15), que abre a ficha nova; com anúncio já vinculado, a ficha nova
 * avisa e pergunta (CA 5). Variação sozinha não publica (`allowPublish` falso). Só aparece com o módulo de canais liberado e `marketplaces.view` (quem chama
 * confere); é uma ação de tela, e o Catálogo não passa a depender do módulo no servidor.
 */
export function ProductChannelHint({ productId, code, allowPublish = true }: { productId: string; code: string; allowPublish?: boolean }) {
  const links = useGetProductChannelLinks(productId)
  const accounts = useListChannelAccounts()
  const canEdit = useCan('marketplaces.edit')
  const publisher = allowPublish && canEdit ? accounts.data?.find((a) => a.canPublish && a.status === 'Connected') : undefined
  if (!links.data) return null
  const unlinked = links.data.linkedListings === 0
  if (!unlinked && !publisher) return null
  return (
    <section aria-labelledby="canais-de-venda-titulo" className="space-y-2">
      <h2 id="canais-de-venda-titulo" className="text-base font-semibold">Canais de venda</h2>
      {unlinked ? <p className="text-sm text-muted-foreground">Nenhum anúncio vinculado a este produto.</p> : null}
      <div className="flex flex-wrap items-center gap-2">
        {publisher ? <Link to="/app/canais/anuncios/novo" search={{ produto: productId, conta: publisher.id } as never} className={primary}>Publicar este produto</Link> : null}
        {unlinked ? <CopyCodeAction code={code} /> : null}
      </div>
    </section>
  )
}
