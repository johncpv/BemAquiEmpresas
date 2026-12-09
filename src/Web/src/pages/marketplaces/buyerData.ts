/**
 * Textos e regras da tela do dado do comprador (MKT-00o CA 4 a 6 e 14). O mascaramento é da API; aqui só o que a tela diz e o resumo do que muda antes de
 * "Salvar endereço".
 */
export const PROTECTED_FULL = 'Dado protegido. Peça acesso a quem administra o grupo Proprietário'
export const PROTECTED_SR = 'dado protegido'
export const PROTECTED_DICA =
  'O nome, o documento e o endereço do comprador do canal são dado pessoal. Só quem tem a ação "Ver dados do comprador" vê o dado inteiro, e cada visualização fica registrada.'
export const READ_LOGGED = 'Cada visualização fica registrada'
export const BUYER_ERROR = 'Não foi possível carregar o comprador'
export const DELIVERY_ERROR = 'Não foi possível carregar a entrega'
export const NO_ADDRESS = 'O canal não informou o endereço'
export const ASK_ACCESS = 'Pedir a quem tem acesso'
export const ASK_ACCESS_TEXT = 'Peça a quem administra o grupo Proprietário para incluir você num grupo com "Ver dados do comprador" ou com "Imprimir etiqueta e corrigir o endereço de entrega".'
export const RETENTION_LABEL = 'Prazo para eliminar os dados do comprador (dias)'
export const NEXT_ACCESS = 'Ver quem tem acesso ao dado do comprador'
export const NEXT_GROUP = 'Criar o grupo Expedição'

export const purgedText = (date: string) => `Dados do comprador eliminados em ${date}`

export type AddressFields = {
  recipient: string
  zip: string
  street: string
  number: string
  complement: string
  district: string
  city: string
  state: string
}

export const ADDRESS_LABELS: Record<keyof AddressFields, string> = {
  recipient: 'Destinatário',
  zip: 'CEP',
  street: 'Logradouro',
  number: 'Número',
  complement: 'Complemento',
  district: 'Bairro',
  city: 'Cidade',
  state: 'UF',
}

/** O resumo do que muda (CA 5): só os campos alterados, "antes → depois"; vazio quando nada mudou. */
export function addressChanges(before: AddressFields, after: AddressFields): string[] {
  return (Object.keys(ADDRESS_LABELS) as (keyof AddressFields)[])
    .filter((k) => before[k].trim() !== after[k].trim())
    .map((k) => `${ADDRESS_LABELS[k]}: ${before[k].trim() || '—'} → ${after[k].trim() || '—'}`)
}

/** Faixa do prazo (CA 6): a mesma do servidor, para avisar antes de enviar. */
export function retentionError(days: number, min: number, max: number): string | null {
  return Number.isInteger(days) && days >= min && days <= max ? null : `Informe de ${min} a ${max} dias.`
}
