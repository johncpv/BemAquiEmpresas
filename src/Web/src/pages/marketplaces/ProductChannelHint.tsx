import { useGetProductChannelLinks } from '@/api/generated/bemaqui'
import { CopyCodeAction } from './CopyCodeAction'

/**
 * Na tela do produto (MKT-00e2 CA 19, U-15): produto sem anúncio vinculado ganha "Copiar o código para o SKU do anúncio". Só aparece com o módulo de canais
 * liberado e `marketplaces.view` (quem chama confere); é uma ação de tela, e o Catálogo não passa a depender do módulo no servidor.
 */
export function ProductChannelHint({ productId, code }: { productId: string; code: string }) {
  const links = useGetProductChannelLinks(productId)
  if (!links.data || links.data.linkedListings > 0) return null
  return (
    <section aria-labelledby="canais-de-venda-titulo" className="space-y-2">
      <h2 id="canais-de-venda-titulo" className="text-base font-semibold">Canais de venda</h2>
      <p className="text-sm text-muted-foreground">Nenhum anúncio vinculado a este produto.</p>
      <CopyCodeAction code={code} />
    </section>
  )
}
