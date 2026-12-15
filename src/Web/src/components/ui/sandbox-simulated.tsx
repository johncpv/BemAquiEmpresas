import { FlaskConical } from 'lucide-react'
import { Dica } from '@/help/Dica'
import { SANDBOX_BANK_TITLE, SANDBOX_FISCAL_TITLE } from '@/lib/sandbox'

const SIMULATED_TEXT = {
  bank: {
    title: SANDBOX_BANK_TITLE,
    message:
      'Na empresa de teste, boleto, pagamento e extrato são simulados aqui dentro, sem banco. O boleto simulado não tem código de barras nem QR Code e não pode ser pago. Credencial e certificado do banco não são aceitos.',
    howTo: [
      'Pagar ou vencer um título: o aplicativo chama as rotas de simulação da API de integração.',
      'Valor terminado em ,91: o banco recusa a emissão.',
      'Valor terminado em ,92: o banco fica indisponível e a emissão pede nova tentativa.',
    ],
    tip: 'O banco simulado é a conta "Banco simulado" (banco 999). Nada sai para um banco de verdade.',
  },
  fiscal: {
    title: SANDBOX_FISCAL_TITLE,
    message:
      'Na empresa de teste, a nota é autorizada aqui dentro, sem SEFAZ nem prefeitura. A chave de acesso é inválida, o XML não tem assinatura e o PDF diz "SEM VALOR FISCAL — AMBIENTE DE TESTE". Chave do Emissor Fiscal e certificado A1 não são aceitos.',
    howTo: [
      'Total terminado em ,81: a nota é rejeitada (código 999).',
      'Total terminado em ,82: o emissor fica indisponível.',
      'Qualquer outro total: a nota é autorizada na hora.',
    ],
    tip: 'O emissor simulado usa a série 999 e o CNPJ fictício da empresa de teste. Nenhuma nota vale para o fisco.',
  },
} as const

/**
 * Cartão somente leitura no lugar das telas de Banco Inter e de integração fiscal numa empresa de teste (INT-12b CA 14): diz o que o simulador faz e
 * como forçar erro. Gravar credencial e certificado continua recusado no servidor (INT-12a CA 12); a tela não mostra formulário que não pode ser salvo.
 */
export function SandboxSimulatedCard({ service }: { service: keyof typeof SIMULATED_TEXT }) {
  const t = SIMULATED_TEXT[service]
  const id = `sbx-simulado-${service}`
  return (
    <section aria-labelledby={id} className="space-y-2 rounded-md border border-border bg-card p-4 text-sm">
      <h2 id={id} className="flex items-center gap-2 text-[17px] font-semibold">
        <FlaskConical aria-hidden="true" className="size-5 text-warn-ink" />
        {t.title}
        <Dica nome={t.title} texto={t.tip} />
      </h2>
      <p className="text-muted-foreground">{t.message}</p>
      <ul className="list-disc space-y-1 pl-5 text-muted-foreground">
        {t.howTo.map((line) => (
          <li key={line}>{line}</li>
        ))}
      </ul>
    </section>
  )
}
