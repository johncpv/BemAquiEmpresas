import type { StatusTone } from '@/components/ui/status-chip'

/** Situação da conta na lista e no detalhe (BNK-01a, Telas e estados). */
export const SITUATIONS: Record<string, { label: string; tone: StatusTone }> = {
  NotConnected: { label: 'Não conectada', tone: 'neutral' },
  Sandbox: { label: 'Sandbox', tone: 'info' },
  Production: { label: 'Produção', tone: 'ok' },
  ExpiringSoon: { label: 'Certificado vence em breve', tone: 'warn' },
  Expired: { label: 'Certificado vencido', tone: 'crit' },
}

export const situationOf = (code: string) => SITUATIONS[code] ?? { label: code, tone: 'neutral' as const }

export const ENVIRONMENTS = [
  { value: 'Sandbox', label: 'Sandbox (teste)' },
  { value: 'Production', label: 'Produção' },
] as const

/** ITG-01: a cobrança real depende da liberação do BemAqui; o texto diz como pedir (até a LIB-01 virar botão). */
export const PRODUCTION_NOT_ALLOWED = 'A cobrança real desta empresa ainda não foi liberada pelo BemAqui.'
export const PRODUCTION_HOW_TO_ASK = 'Para pedir a liberação, fale com o suporte do BemAqui.'
export const PRODUCTION_RELEASED = 'Cobrança real liberada pelo BemAqui para esta empresa.'

/** ITG-01 CA 4: ambiente que o formulário abre: o já gravado; senão Produção (só a empresa de teste começa no Sandbox). */
export const initialEnvironment = (saved: string | null | undefined, sandboxTenant: boolean) => saved || (sandboxTenant ? 'Sandbox' : 'Production')

/** ITG-01 CA 3: pré-condições do "Ativar aviso de pagamento", a liberação ao lado da conexão testada. */
export const noticePreconditions = (tested: boolean, productionAllowed: boolean) => [
  { ok: tested, text: 'Conexão com o Inter testada e funcionando.' },
  { ok: productionAllowed, text: productionAllowed ? PRODUCTION_RELEASED : `${PRODUCTION_NOT_ALLOWED} ${PRODUCTION_HOW_TO_ASK}` },
]

export const environmentLabel = (value: string | null | undefined) => (value === 'Production' ? 'Produção' : 'Sandbox (teste)')

const SCOPE_LABELS: Record<string, string> = {
  'boleto-cobranca.read': 'Cobrança (consultar boletos)',
  'boleto-cobranca.write': 'Cobrança (emitir e cancelar boletos)',
  'extrato.read': 'Extrato (consultar saldo e extrato)',
  'webhook.read': 'Webhook (consultar)',
  'webhook.write': 'Webhook (cadastrar)',
}

export const scopeLabel = (scope: string) => SCOPE_LABELS[scope] ?? scope

/** Textos das dicas (story, "Ajuda"). */
export const HINTS = {
  environment: 'Produção é o Inter de verdade: a cobrança real só começa depois que o BemAqui libera a empresa. Sandbox é o ambiente de teste do Inter, só para quem tem credencial de teste: nenhum boleto é cobrança real.',
  certificate: 'O Inter gera o certificado junto com a integração: os arquivos .crt e .key, ou um .pfx com senha. Ele vale por um ano e fica guardado cifrado.',
  scopes: 'Só cobrança, extrato e webhook. Credencial que paga é recusada.',
  clientSecret: 'Gerado no Internet Banking do Inter, em Soluções para sua empresa → Nova integração.',
} as const

/** Padrão 6 da Fase 4 (integração assíncrona): Enviado, Aguardando, Demorando depois de 30 s, Confirmado ou Recusado. */
export type TestPhase = 'idle' | 'sent' | 'waiting' | 'slow' | 'confirmed' | 'refused'

export const SLOW_AFTER_MS = 30_000
export const WAITING_AFTER_MS = 1_500

export const TEST_PHASE_TEXT: Record<Exclude<TestPhase, 'idle' | 'confirmed' | 'refused'>, string> = {
  sent: 'Enviado ao Inter…',
  waiting: 'Aguardando a resposta do Inter…',
  slow: 'O Inter está demorando a responder. Aguarde mais um pouco; não precisa testar de novo.',
}

/** Dias até vencer, para o texto do certificado. */
export function expiryText(days: number): string {
  if (days < 0) return 'vencido'
  if (days === 0) return 'vence hoje'
  if (days === 1) return 'vence amanhã'
  return `vence em ${days} dias`
}
