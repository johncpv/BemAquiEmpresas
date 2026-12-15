import { useContext, useEffect } from 'react'
import { NavigationContext } from '@/navigation/navigation-context'

/** Faixa da empresa de teste (INT-12a CA 18, P12; texto da INT-12b CA 14): fixa, não fecha. */
export const SANDBOX_BANNER_TEXT = 'Ambiente de teste — nada aqui é real. Boleto, nota e e-mail são simulados.'
/** Prefixo do título da aba numa empresa de teste (CA 18). */
export const SANDBOX_TITLE_PREFIX = '[TESTE] '
/** Motivo gravado pelo servidor no e-mail barrado (SandboxEffects.EmailSkippedReason, CA 14). */
export const SANDBOX_EMAIL_REASON = 'Ambiente de teste: e-mail não enviado.'
/** Rótulo do e-mail barrado no registro de envios. */
export const SANDBOX_EMAIL_LABEL = 'Não enviado (ambiente de teste)'
/** Página e consentimento do aplicativo numa empresa de teste (CA 19). */
export const TEST_CONNECTION_TEXT = 'Conexão de teste: este aplicativo ainda não foi homologado.'
/** Cartões no lugar do Banco Inter e da integração fiscal (INT-12b CA 14): o banco e o emissor são simulados, sem rede. */
export const SANDBOX_BANK_TITLE = 'Banco simulado'
export const SANDBOX_FISCAL_TITLE = 'Emissor simulado'

/** Título com o prefixo "[TESTE] ", sem repetir. */
export function withTestPrefix(title: string): string {
  return title.startsWith(SANDBOX_TITLE_PREFIX) ? title : SANDBOX_TITLE_PREFIX + title
}

/**
 * A empresa é de teste (CA 18): vem de /me/permissions ou do contexto público (só do catálogo, nunca do front). Fora do
 * NavigationProvider (ex.: app do caixa), falso.
 */
export function useSandbox(): boolean {
  return useContext(NavigationContext)?.sandbox ?? false
}

/** Situação do aplicativo que só autentica em empresa de teste (ADR 0058 §2): chip "Em teste" na lista (CA 19). */
export function isTestApp(appStatus: string): boolean {
  return appStatus === 'Testing' || appStatus === 'Certifying'
}

/** E-mail barrado no ambiente de teste (CA 14): o registro mostra "Não enviado (ambiente de teste)" no lugar do motivo. */
export function isSandboxSkippedEmail(status: string, error: string | null | undefined): boolean {
  return status === 'Skipped' && error === SANDBOX_EMAIL_REASON
}

/**
 * Prefixo "[TESTE] " no título da aba enquanto <paramref name="active"/>: um observador no <head> refaz o prefixo quando qualquer
 * tela troca o título (muitas telas gravam document.title direto). Ao sair, tira o prefixo.
 */
export function useSandboxTitle(active: boolean) {
  useEffect(() => {
    if (!active || typeof document === 'undefined') return
    const apply = () => {
      if (!document.title.startsWith(SANDBOX_TITLE_PREFIX)) document.title = withTestPrefix(document.title)
    }
    apply()
    const observer = new MutationObserver(apply)
    observer.observe(document.head, { subtree: true, childList: true, characterData: true })
    return () => {
      observer.disconnect()
      if (document.title.startsWith(SANDBOX_TITLE_PREFIX)) document.title = document.title.slice(SANDBOX_TITLE_PREFIX.length)
    }
  }, [active])
}
