import { ItemType, type SupplyMode } from '@/api/generated/model'
import { COMMERCE_PROFILES } from '@/navigation/modules'
import { useHasProfile } from '@/navigation/navigation-context'

export const TYPE_LABELS: Record<ItemType, string> = {
  RawMaterial: 'Matéria-prima', Component: 'Componente', Finished: 'Produto acabado', Consumable: 'Material de consumo', Service: 'Serviço',
  Merchandise: 'Mercadoria para revenda',
}

const ALL_OPTIONS = (Object.keys(TYPE_LABELS) as ItemType[]).map((value) => ({ value, label: TYPE_LABELS[value] }))

/** Tipos da fábrica: "Mercadoria para revenda" (CAT-01) fica de fora para quem não tem perfil de comércio (a Konebras não vê nada novo). */
export const TYPE_OPTIONS = ALL_OPTIONS.filter((o) => o.value !== ItemType.Merchandise)

/** Tipos oferecidos na tela: com Comércio, Serviços ou E-commerce entra a Mercadoria; na fábrica, só no item que já é mercadoria. */
export function useTypeOptions(current?: ItemType | '' | null) {
  const commerce = useHasProfile(COMMERCE_PROFILES)
  return commerce || current === ItemType.Merchandise ? ALL_OPTIONS : TYPE_OPTIONS
}

/** Tipos que exigem NCM quando o item está ativo (CAD-02a CA 7). */
export const requiresNcm = (type: ItemType) => type === ItemType.RawMaterial || type === ItemType.Component || type === ItemType.Finished

/** Lote e série sugeridos pelo tipo (CA 10, R-PRP-1). */
export const suggestedTracking = (type: ItemType) => ({ lot: type === ItemType.RawMaterial, serial: type === ItemType.Finished })

/** Como é suprido sugerido pelo tipo, só em item novo (CFG-05a CA 2): Produto acabado sugere Fabricado; os demais, Comprado. */
export const suggestedSupplyMode = (type: ItemType): SupplyMode => (type === ItemType.Finished ? 'Make' : 'Buy')

export const SUPPLY_LABELS: Record<SupplyMode, string> = { Buy: 'Comprado', Make: 'Fabricado' }

/** Origem da mercadoria (tabela A do CST do ICMS), com a descrição oficial (CA 8). */
export const ORIGINS = [
  'Nacional, exceto as indicadas nos códigos 3, 4, 5 e 8',
  'Estrangeira, importação direta, exceto a indicada no código 6',
  'Estrangeira, adquirida no mercado interno, exceto a indicada no código 7',
  'Nacional, com Conteúdo de Importação superior a 40% e inferior ou igual a 70%',
  'Nacional, produzida conforme os processos produtivos básicos (PPB)',
  'Nacional, com Conteúdo de Importação inferior ou igual a 40%',
  'Estrangeira, importação direta, sem similar nacional, constante em lista da CAMEX e gás natural',
  'Estrangeira, adquirida no mercado interno, sem similar nacional, constante em lista da CAMEX e gás natural',
  'Nacional, com Conteúdo de Importação superior a 70%',
].map((label, code) => ({ code, label: `${code} — ${label}` }))

export const formatNcm = (ncm: string | null | undefined) => (ncm && ncm.length === 8 ? `${ncm.slice(0, 4)}.${ncm.slice(4, 6)}.${ncm.slice(6)}` : ncm ?? '')

export const DICAS = {
  ncm: 'Nomenclatura Comum do Mercosul: o código de 8 dígitos que classifica a mercadoria na nota fiscal. Obrigatório para matéria-prima, componente e produto acabado ativos.',
  cest: 'Código Especificador da Substituição Tributária, de 7 dígitos. Só preencha se a mercadoria estiver sujeita à substituição tributária.',
  origem: 'De onde vem a mercadoria, para o ICMS. Use 0 para item nacional; a contadora confirma os casos de importação.',
  lote: 'Cada entrada recebe um número de lote, e a saída diz de qual lote saiu. Útil para chapas, tintas e insumos com validade.',
  serie: 'Cada unidade tem um número de série próprio. Útil para o elevador e os componentes que têm garantia individual.',
  comoESuprido: 'Comprado: a falta do item vira solicitação de compra. Fabricado: a falta não vai para Compras; aparece em Produção, Fabricados em falta, para o PCP mandar fabricar. Mudar não altera o custo nem o tipo.',
  garantia: 'Meses de garantia dados ao cliente. Vem do padrão do tipo e pode ser trocado no item. Vazio = sem garantia.',
}

/** PDV-17: o código de barras do item na lista e no cadastro: o da unidade e quantos mais há ("7891000100103 e mais 1"); sem código, null. */
export function barcodeSummary(first: string | null | undefined, count: number | null | undefined): string | null {
  if (!first) return null
  const extra = (count ?? 1) - 1
  return extra > 0 ? `${first} e mais ${extra}` : first
}
