/**
 * Dados de venda do produto (CAT-10a): as mesmas regras do servidor (BrandRules, PackageRules, SaleDescriptionRules, ContactDetector), para
 * avisar enquanto digita. Quem decide é o servidor; os avisos de contato e de embalagem nunca bloqueiam.
 */

export const BRANDS = '/app/catalogo/marcas'
export const BRAND_NONE = 'Sem marca'
export const BRAND_MAX = 60
export const DESCRIPTION_MAX = 5000
export const DAYS_MAX = 365
export const WEIGHT_MAX_G = 1_000_000
export const ALL_OR_NONE = 'Informe as quatro medidas da embalagem, ou nenhuma.'
export const UNREALISTIC = 'Confira as medidas: a embalagem parece pequena para esse peso.'
export const NO_BRANDS = 'Nenhuma marca cadastrada. Crie a primeira no campo Marca.'

export const SALE_DICAS = {
  embalagem: 'Medidas da caixa em que você despacha, não do produto. Peso bruto com a caixa; os canais e o frete cobram por ela.',
  prazo: 'Dias entre a venda e o produto pronto para despachar (0 = pronto na hora). Cada canal tem o seu teto: no Mercado Livre, até 60 dias.',
  marca: 'Quem fabrica ou assina o produto. "Sem marca" é uma resposta: os canais aceitam assim. Vazio quer dizer "não informada".',
  descricao: 'Texto simples para o comprador, sem formatação. O que você digitar aparece exatamente como texto.',
}

/** Nome de marca limpo (espaços das pontas cortados e os do meio reduzidos a um). */
export const cleanBrand = (name: string) => name.trim().split(/\s+/).filter(Boolean).join(' ')

/** Chave de comparação: minúsculas, sem acento, um espaço entre as palavras. */
export const brandKey = (name: string) => cleanBrand(name).normalize('NFD').replace(/\p{Mn}/gu, '').toLowerCase()

/** Erro do nome da marca, ou undefined quando vale. */
export function brandError(name: string): string | undefined {
  const clean = cleanBrand(name)
  if (clean.length === 0 || clean.length > BRAND_MAX) return `Informe o nome da marca, com até ${BRAND_MAX} caracteres.`
  // eslint-disable-next-line no-control-regex
  return /[\u0000-\u001f\u007f-\u009f]/.test(clean) ? 'O nome da marca tem caracteres inválidos. Digite só letras, números e sinais comuns.' : undefined
}

/** Número digitado em pt-BR ("1,25" ou "1.250,5") ou com ponto decimal ("12.5"); null quando vazio ou não é número. */
export function parseDecimal(text: string): number | null {
  const clean = text.replace(/\s/g, '')
  if (clean === '') return null
  const normalized = clean.includes(',') ? clean.replace(/\./g, '').replace(',', '.') : clean
  if (!/^-?\d+(\.\d+)?$/.test(normalized)) return null
  return Number(normalized)
}

export type WeightUnit = 'g' | 'kg'

/** Peso digitado na unidade escolhida → gramas inteiros (arredondado), ou null. "1,25" kg = 1250 g. */
export function toGrams(text: string, unit: WeightUnit): number | null {
  const value = parseDecimal(text)
  if (value === null) return null
  return Math.round(unit === 'kg' ? value * 1000 : value)
}

const fmt = (n: number, digits = 1) => n.toLocaleString('pt-BR', { maximumFractionDigits: digits })

/** "1,25 kg = 1250 g" para o peso em kg; null em gramas ou vazio. */
export function conversionHint(text: string, unit: WeightUnit): string | null {
  if (unit !== 'kg') return null
  const value = parseDecimal(text)
  const grams = toGrams(text, unit)
  return value === null || grams === null ? null : `${fmt(value, 3)} kg = ${grams.toLocaleString('pt-BR')} g`
}

export type PackageDraft = { weight: string; unit: WeightUnit; height: string; width: string; length: string }
export type PackageValues = { weightG: number; heightCm: number; widthCm: number; lengthCm: number }

export const emptyPackage: PackageDraft = { weight: '', unit: 'g', height: '', width: '', length: '' }

const validSide = (n: number | null) => n !== null && n >= 0.1 && n <= 1000 && Math.round(n * 10) / 10 === n

/**
 * Embalagem do rascunho: null quando os quatro estão vazios; erro com o campo quando falta algum ou sai da faixa. Mesmas regras do servidor
 * (PackageRules): gramas inteiros de 1 a 1.000.000; cm de 0,1 a 1.000 com 1 casa.
 */
export function readPackage(draft: PackageDraft): { values: PackageValues | null; error?: { field: keyof PackageDraft; message: string } } {
  const fields = ['weight', 'height', 'width', 'length'] as const
  const filled = fields.filter((f) => draft[f].trim() !== '')
  if (filled.length === 0) return { values: null }
  const missing = fields.find((f) => draft[f].trim() === '')
  if (missing) return { values: null, error: { field: missing, message: ALL_OR_NONE } }
  const weightG = toGrams(draft.weight, draft.unit)
  if (weightG === null || weightG < 1 || weightG > WEIGHT_MAX_G) return { values: null, error: { field: 'weight', message: 'O peso vai de 1 g a 1.000.000 g (1 tonelada).' } }
  const sides = { height: parseDecimal(draft.height), width: parseDecimal(draft.width), length: parseDecimal(draft.length) }
  for (const f of ['height', 'width', 'length'] as const) {
    if (!validSide(sides[f])) return { values: null, error: { field: f, message: 'Cada medida vai de 0,1 cm a 1.000 cm, com até 1 casa.' } }
  }
  return { values: { weightG, heightCm: sides.height!, widthCm: sides.width!, lengthCm: sides.length! } }
}

/** CA 9: um lado menor que 1 cm com mais de 30 kg, ou densidade acima de 20 g/cm³. Só aviso. */
export function isUnrealistic(p: PackageValues | null): boolean {
  if (!p || p.heightCm <= 0 || p.widthCm <= 0 || p.lengthCm <= 0) return false
  return (Math.min(p.heightCm, p.widthCm, p.lengthCm) < 1 && p.weightG > 30_000) || p.weightG / (p.heightCm * p.widthCm * p.lengthCm) > 20
}

/** Resumo do bloco recolhido: "1250 g · 30 × 20 × 15 cm · pronto em 2 dias"; sem nada, "Não informada". */
export function packageSummary(p: PackageValues | null | undefined, days: number | null | undefined): string {
  const parts: string[] = []
  if (p) parts.push(`${p.weightG.toLocaleString('pt-BR')} g`, `${fmt(p.lengthCm)} × ${fmt(p.widthCm)} × ${fmt(p.heightCm)} cm`)
  if (days !== null && days !== undefined) parts.push(days === 0 ? 'pronto na hora' : `pronto em ${days} ${days === 1 ? 'dia' : 'dias'}`)
  return parts.length === 0 ? 'Não informada' : parts.join(' · ')
}

/** Prazo de fabricação digitado: dias inteiros de 0 a 365; vazio = não informado. */
export function readDays(text: string): { value: number | null; error?: string } {
  if (text.trim() === '') return { value: null }
  const n = Number(text)
  return Number.isInteger(n) && n >= 0 && n <= DAYS_MAX ? { value: n } : { value: null, error: `O prazo de fabricação vai de 0 a ${DAYS_MAX} dias.` }
}

/** CA 10: a mesma limpeza do servidor (controle fora, menos a quebra de linha; pontas cortadas); vazio vira null. */
export function cleanDescription(text: string): string | null {
  // eslint-disable-next-line no-control-regex
  const clean = text.replace(/\r\n?/g, '\n').replace(/[\u0000-\u0009\u000b-\u001f\u007f-\u009f]/g, '').trim()
  return clean === '' ? null : clean
}

export type ContactKind = 'phone' | 'email' | 'link'

const PHONE = /(?<![\d,.])(?:\+?55[\s.-]?)?(?:\(?0?\d{2,3}\)?[\s.-]?)?9?\d{4}[\s.-]?\d{4}(?![\d,.])/
const EMAIL = /[\w.+-]+@[\w-]+(?:\.[\w-]+)+/g
const LINK = /(?:https?:\/\/|www\.)\S+|\b[\w-]+\.(?:com|net|org|shop|store|site|online|app|br)(?:\.br)?\b/i

/** CA 11: telefone, e-mail ou link no texto (o domínio do e-mail não conta como link). */
export function detectContacts(text: string | null | undefined): ContactKind[] {
  if (!text || !text.trim()) return []
  const found: ContactKind[] = []
  if (PHONE.test(text)) found.push('phone')
  if (new RegExp(EMAIL.source).test(text)) found.push('email')
  if (LINK.test(text.replace(EMAIL, ' '))) found.push('link')
  return found
}

const NOUN: Record<ContactKind, string> = { phone: 'um telefone', email: 'um e-mail', link: 'um link' }

/** "A descrição tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar." */
export const contactMessage = (subject: string, kind: ContactKind) =>
  `${subject} tem ${NOUN[kind]}. Os canais costumam moderar anúncio com contato: tire se for publicar.`

export const contactWarnings = (subject: string, text: string | null | undefined) => detectContacts(text).map((k) => contactMessage(subject, k))

/** Tudo preenchido para publicar (CA 15): marca (ou "Sem marca"), embalagem, prazo e descrição. */
export const readyToPublish = (sale: { brandId?: string | null; brandNone: boolean; effectivePackage?: unknown; effectiveManufacturingDays?: number | null; saleDescription?: string | null } | null | undefined) =>
  !!sale && (!!sale.brandId || sale.brandNone) && !!sale.effectivePackage && sale.effectiveManufacturingDays != null && !!sale.saleDescription
