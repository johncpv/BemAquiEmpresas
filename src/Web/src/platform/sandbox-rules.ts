/** Prefixo fixo da chave da empresa de teste (INT-12a CA 4; SandboxOptions.KeyPrefix no servidor). */
export const SANDBOX_KEY_PREFIX = 'sbx-'
/** O resto da chave depois de "sbx-": a chave inteira cabe nos 31 caracteres da chave de tenant. */
export const SANDBOX_KEY_REST = /^[a-z0-9]([a-z0-9-]{0,25}[a-z0-9])?$/
export const SANDBOX_KEY_REST_MESSAGE = 'Use de 1 a 27 letras minúsculas, números ou hífen, sem hífen nas pontas.'
/** Endereço da empresa de teste quando a tela não sabe o sufixo: o servidor monta (CA 5). */
export const SANDBOX_HOST_BY_SERVER = 'Montado pelo sistema'
/** Filtro "Tipo" da lista de tenants (CA 7): valores de `kind` no servidor (TenantAdminService.KindReal e KindSandbox). */
export const TENANT_KIND_OPTIONS = [
  { value: 'real', label: 'Reais' },
  { value: 'teste', label: 'De teste' },
  { value: 'demonstracao', label: 'Demonstração' },
] as const

/** Chave enviada ao servidor: o prefixo fixo e o que a pessoa digitou. */
export function sandboxKey(rest: string): string {
  return SANDBOX_KEY_PREFIX + rest.trim().toLowerCase()
}

/** Endereço somente leitura do formulário: "sbx-<chave>.<sufixo>" quando o sufixo é conhecido; senão, "Montado pelo sistema". */
export function sandboxHostPreview(rest: string, suffix?: string | null): string {
  const clean = suffix?.trim().replace(/^\.+|\.+$/g, '')
  return clean && rest.trim() ? `${sandboxKey(rest)}.${clean}` : SANDBOX_HOST_BY_SERVER
}

/** "Escrever para o contato técnico" (Telas, propositivo): só o endereço da empresa de teste, nunca segredo. */
export function technicalContactMailto(email: string, appName: string, host: string): string {
  const subject = `Empresa de teste para o ${appName}`
  const body = `Olá,\n\nA empresa de teste para o ${appName} está pronta.\nEndereço: https://${host}\n\nUse a credencial de teste enviada pelo canal combinado. Nunca envie dado real ao ambiente de teste.`
  return `mailto:${email}?subject=${encodeURIComponent(subject)}&body=${encodeURIComponent(body)}`
}
