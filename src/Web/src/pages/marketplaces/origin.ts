/** Textos da origem do estoque no canal (MKT-01d). O nome do canal vem da conta; nenhum canal fica escrito aqui. */
export const STOCK_ORIGIN = {
  label: (channel: string) => `Origem do estoque no ${channel}`,
  field: 'Número da origem',
  hint: (channel: string) => `Como aparece no ${channel}, na lista de depósitos da conta. Vazio: o sistema usa a origem única, se houver só uma.`,
  dica: (channel: string) =>
    `Alguns anúncios do ${channel} guardam o estoque num depósito (origem) e não no anúncio. Com duas origens, por exemplo 55501 (São Paulo) e 55502 (Campinas), o sistema só envia o estoque depois de você dizer qual delas recebe: com 55501, o saldo do sistema vai para São Paulo e Campinas fica como está.`,
  empty: 'Nenhuma origem escolhida. Com mais de uma origem no canal, o estoque desses anúncios não é enviado até você escolher.',
  save: 'Salvar origem',
  saved: 'Origem salva: os anúncios recusados por falta dela voltam para a fila',
  cleared: 'Origem retirada',
  chooseOrigin: 'Escolher a origem do estoque',
  openListing: (channel: string) => `Abrir o anúncio no ${channel}`,
} as const

/** Origem digitada: vazio (tira a escolha) ou só dígitos, até 20. A forma final é conferida pelo servidor. */
export function originError(text: string): string | null {
  const t = text.trim()
  if (t === '') return null
  return /^\d{1,20}$/.test(t) ? null : 'Use só os números da origem, como aparecem no canal.'
}
