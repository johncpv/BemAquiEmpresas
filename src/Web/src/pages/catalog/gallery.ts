/**
 * Regras da galeria de fotos do produto no front (CAT-10b): mover, tornar principal, quantas fotos cabem no envio e os chips. Quem decide é o
 * servidor (teto da galeria, limite de envios por hora, versão da ordem); aqui a tela avisa antes.
 */
import type { ProductPhotoView } from '@/api/generated/model'

export type ChipTone = 'ok' | 'warn' | 'crit' | 'info' | 'neutral'

export const GALLERY_DICAS = {
  principal: 'A principal é a primeira foto da galeria: é a que aparece na lista de produtos, no caixa e como capa do anúncio. Para trocar, use "Tornar principal" ou arraste a foto para o começo.',
  variacao: 'Marque a foto com um valor da grade (Cor = Azul): as variações com esse valor mostram essa foto primeiro e depois as fotos sem marca. Fotos marcadas com outra cor não aparecem nelas.',
}

/** Move a foto `index` uma casa (-1 esquerda, +1 direita); fora da grade, a ordem fica igual. */
export function moveItem<T>(items: readonly T[], index: number, delta: -1 | 1): T[] {
  const target = index + delta
  if (index < 0 || index >= items.length || target < 0 || target >= items.length) return [...items]
  const next = [...items]
  ;[next[index], next[target]] = [next[target], next[index]]
  return next
}

/** A foto escolhida vai para o começo (principal); as outras mantêm a ordem. */
export function makePrincipal<T>(items: readonly T[], item: T): T[] {
  return [item, ...items.filter((i) => i !== item)]
}

export interface UploadPlan {
  send: number
  later: number
  /** Aviso antes de começar, quando nem todas cabem. */
  warning: string | null
}

/**
 * Quantas das fotos escolhidas vão agora (CA 2 e 13): cabem até o teto da galeria e até o limite de envios desta hora (nulo = sem limite). O que
 * passa fica para depois, com o aviso antes de começar.
 */
export function uploadPlan(chosen: number, inGallery: number, maxPhotos: number, uploadsLeft: number | null | undefined): UploadPlan {
  const room = Math.max(0, maxPhotos - inGallery)
  const hour = uploadsLeft == null ? Number.POSITIVE_INFINITY : Math.max(0, uploadsLeft)
  const send = Math.min(chosen, room, hour)
  const later = chosen - send
  if (later === 0) return { send, later, warning: null }
  if (send === 0) {
    return { send, later, warning: room === 0 ? `A galeria aceita até ${maxPhotos} fotos. Exclua uma para enviar outra.` : 'Você já fez muitos envios nesta hora. Tente de novo em alguns minutos.' }
  }
  const reason = room <= hour ? `a galeria aceita até ${maxPhotos} fotos` : 'o limite de envios por hora foi alcançado'
  return { send, later, warning: `Vão ${send} de ${chosen} fotos agora: ${reason}. ${later === 1 ? 'A outra fica' : `As outras ${later} ficam`} para depois.` }
}

export interface Chip {
  tone: ChipTone
  text: string
}

/** Chips de estado da foto, sempre com texto (CA 14). */
export function photoChips(photo: ProductPhotoView): Chip[] {
  const chips: Chip[] = []
  if (photo.isPrincipal) chips.push({ tone: 'info', text: 'Principal' })
  if (photo.pending) chips.push({ tone: 'neutral', text: 'Em verificação' })
  if (photo.tooSmallForChannels) chips.push({ tone: 'warn', text: 'Pequena para os canais (mínimo 500 px)' })
  if (photo.formatNotAcceptedByChannels) chips.push({ tone: 'warn', text: 'Formato não aceito por alguns canais: reenvie pela tela' })
  if (photo.variantAttribute) chips.push({ tone: photo.variantValueMissing ? 'crit' : 'ok', text: `${photo.variantAttribute}: ${photo.variantValue}` })
  if (photo.variantValueMissing) chips.push({ tone: 'crit', text: 'Valor não existe mais na grade' })
  return chips
}

/** Erro por arquivo, com o nome na frente ("praia.heic: tipo não aceito"). */
export function fileError(name: string, message: string) {
  return `${name}: ${message.charAt(0).toLowerCase()}${message.slice(1)}`
}

/** Texto alternativo da miniatura: o nome do produto e a posição. */
export function photoAlt(productName: string, position: number, total: number) {
  return `${productName}, foto ${position + 1} de ${total}`
}
