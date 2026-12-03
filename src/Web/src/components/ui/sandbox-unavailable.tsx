import { FlaskConical } from 'lucide-react'
import { Dica } from '@/help/Dica'
import { SANDBOX_UNAVAILABLE_TITLE } from '@/lib/sandbox'

const TEXT = {
  bank: {
    message: 'Cobrança pelo banco não existe no ambiente de teste ainda. Conta, certificado e credencial do banco não são aceitos aqui.',
    tip: 'Na empresa de teste nada sai para o banco: nenhum boleto, extrato ou certificado real é usado.',
  },
  fiscal: {
    message: 'Emissão de nota não existe no ambiente de teste. Chave do Emissor Fiscal e certificado A1 não são aceitos aqui.',
    tip: 'Na empresa de teste nada sai para a prefeitura nem para a SEFAZ: nenhuma nota é emitida e nenhum certificado é lido.',
  },
} as const

/**
 * Cartão somente leitura no lugar das telas de Banco Inter e de integração fiscal numa empresa de teste (INT-12a CA 11 e 12): o servidor
 * recusa tudo (409 live_only); a tela não mostra formulário que não pode ser salvo.
 */
export function SandboxUnavailableCard({ service }: { service: keyof typeof TEXT }) {
  const t = TEXT[service]
  return (
    <section aria-labelledby="sbx-indisponivel" className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
      <h2 id="sbx-indisponivel" className="flex items-center gap-2 text-[17px] font-semibold">
        <FlaskConical aria-hidden="true" className="size-5 text-warn-ink" />
        {SANDBOX_UNAVAILABLE_TITLE}
        <Dica nome={SANDBOX_UNAVAILABLE_TITLE} texto={t.tip} />
      </h2>
      <p className="text-muted-foreground">{t.message}</p>
    </section>
  )
}
