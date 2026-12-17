/**
 * MKT-06i: textos e regras de tela de adotar anúncio importado. O servidor decide quem pode ser adotado, lê o canal pela fila e cria a ficha; aqui ficam os
 * rótulos, as dicas, a frase do preço e das fotos e o que a tela mostra enquanto a leitura não chega.
 */
export const ADOPT = 'Adotar anúncio'
export const ADOPT_SELECTED = 'Adotar os selecionados'
export const ADOPTED = 'Adotado'
export const BELOW_MINIMUM = 'Abaixo do mínimo'
export const FROM_CHANNEL = 'Do canal'
export const UNDO_ADOPTION = 'Desfazer adoção'
export const ADOPTABLE_FILTER = 'Sem ficha e vinculados'

export const ADOPTION_DICAS = {
  adotar: 'Adotar cria a ficha deste anúncio a partir do que o canal mostra, para você editar o conteúdo por aqui. Nada muda no canal: o anúncio, as vendas, o estoque e o preço continuam como estão.',
  doCanal: 'Valor lido do anúncio no canal na adoção. Você pode mudar na ficha e enviar as alterações.',
  abaixoDoMinimo: 'O preço do sistema para este anúncio está abaixo do mínimo (ou o produto não tem mínimo). A adoção vale, mas o envio de alterações fica bloqueado até corrigir o preço.',
}

/** O que a tela mostra para cada situação da adoção vinda do servidor. */
export function adoptionStateLabel(state: string | null | undefined): string | null {
  switch (state) {
    case 'Waiting': return 'Aguardando aprovação do lote'
    case 'Reading': return 'Lendo o anúncio no canal…'
    case 'Ready': return 'Prévia pronta: confira e confirme'
    case 'Adopted': return 'Anúncio adotado: agora você edita por aqui'
    case 'NotAdopted': return 'Não adotado'
    default: return null
  }
}

/** A leitura ainda não chegou: a tela consulta de novo sozinha. */
export const isReading = (state: string | null | undefined) => state === 'Reading' || state === 'Waiting'

/** "Preço no canal: R$ 90,00 · Pelo sistema: R$ 150,00" (só os que existem). */
export function pricePhrase(channel: number | null | undefined, system: number | null | undefined, format: (v: number) => string): string | null {
  const parts = [
    channel === null || channel === undefined ? null : `Preço no canal: ${format(channel)}`,
    system === null || system === undefined ? null : `Pelo sistema: ${format(system)}`,
  ].filter((p): p is string => p !== null)
  return parts.length > 0 ? parts.join(' · ') : null
}

/** "Foto do canal 1 de 4": as fotos da ficha adotada são as do canal, por referência. */
export function channelPictureLabel(index: number, total: number): string {
  return `Foto do canal ${index + 1} de ${total}`
}

/** "4 fotos do canal" (ou "Sem fotos no canal"). */
export function picturesPhrase(count: number): string {
  if (count === 0) return 'Sem fotos no canal'
  return `${count} ${count === 1 ? 'foto' : 'fotos'} do canal (ficam lá; nenhuma imagem é baixada)`
}
