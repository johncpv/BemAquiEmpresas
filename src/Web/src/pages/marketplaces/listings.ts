import { CircleCheck, CircleX, CirclePause, SearchCheck, type LucideIcon } from 'lucide-react'
import type { StatusTone } from '@/components/ui/status-chip'

/** Textos da tela de anúncios (MKT-00e1). Diz-se Anúncio, Variação, "Abrir no {canal}" e "Importar anúncios": nunca "listing", "item" nem o código do canal. */
export const LISTINGS_ERROR = 'Tente de novo; se continuar, veja a Saúde da integração.'
export const EMPTY_NO_ACCOUNT = 'Conecte uma conta para ver os anúncios.'
export const EMPTY_LISTINGS_TITLE = 'Nenhum anúncio encontrado nesta conta.'
export const EMPTY_LISTINGS_HINT = 'Confira se a conta tem anúncios ativos no canal.'
export const CREATE_HINT = "Depois de criar, volte aqui: o anúncio aparece na próxima importação ou em 'Importar anúncios de novo'."
export const NO_PHOTO_HINT = 'O sistema não mostra a foto do anúncio: a imagem fica no canal. Use "Abrir no canal" para ver o anúncio inteiro.'

export const LISTING_DICAS = {
  anuncio: 'O que a sua conta já tem publicado no canal. O sistema só importa e mostra: quem cria e edita o anúncio continua sendo você, no canal.',
  novo: 'Anúncio que apareceu numa importação depois da primeira e ainda não foi ligado a um produto.',
  variacao: 'Anúncio com cor, tamanho ou outra opção tem uma linha para cada variação.',
} as const

interface Look { tone: StatusTone; label: string; Icon: LucideIcon }

const LOOKS: Record<string, Look> = {
  Active: { tone: 'ok', label: 'Ativo', Icon: CircleCheck },
  Paused: { tone: 'info', label: 'Pausado', Icon: CirclePause },
  Closed: { tone: 'neutral', label: 'Encerrado', Icon: CircleX },
  UnderReview: { tone: 'warn', label: 'Em revisão', Icon: SearchCheck },
}

/** Situação do anúncio no canal, sempre com ícone e texto (nunca só cor). */
export function listingLook(status: string): Look {
  return LOOKS[status] ?? { tone: 'neutral', label: status, Icon: CircleCheck }
}

/** Nome da situação para o filtro. */
export const STATUS_FILTERS: { value: string; label: string }[] = [
  { value: '', label: 'Todas as situações' },
  { value: 'Active', label: 'Ativo' },
  { value: 'Paused', label: 'Pausado' },
  { value: 'Closed', label: 'Encerrado' },
  { value: 'UnderReview', label: 'Em revisão' },
]

/**
 * Endereço de fora só vira link se for https (S-11): o servidor já confere o host do canal; aqui é a segunda barreira. Qualquer outro esquema
 * (http, javascript:, data:) ou texto que não seja endereço vira nulo, e o link não aparece.
 */
export function safeChannelUrl(url: string | null | undefined): string | null {
  if (!url) return null
  try {
    const parsed = new URL(url)
    return parsed.protocol === 'https:' && !parsed.username && !parsed.password ? parsed.toString() : null
  } catch {
    return null
  }
}

export const PAGE_SIZE = 20

export const NO_FILTERS = { q: '', novos: false, status: '', page: 1 }

/** Variação em texto, só com os valores dos atributos ("Azul · M", MKT-01c CA 19); sem atributos, o código da variação no canal. */
export function variationLabel(v: { attributes: { name: string; value: string }[]; externalId: string }): string {
  return v.attributes.map((a) => a.value).filter((value) => value.length > 0).join(' · ') || v.externalId
}

/** Próximo passo depois de uma importação (MKT-01c CA 20): "Ver sugestões" quando há sugestão, senão "Ver anúncios sem vínculo"; nada a fazer, nulo. */
export function nextAfterImport(counts: { suggested: number; unlinked: number }): { tab: 'suggested' | 'unlinked'; label: string } | null {
  if (counts.suggested > 0) return { tab: 'suggested', label: 'Ver sugestões' }
  if (counts.unlinked > 0) return { tab: 'unlinked', label: 'Ver anúncios sem vínculo' }
  return null
}
