---
titulo: Ambiente de teste da empresa
rota: /plataforma/tenants/$key
aba: teste
padrao: false
modulo: plataforma
---

## Para que serve
Acompanhar a empresa de teste usada pelo desenvolvedor de um aplicativo parceiro: o endereço, o aplicativo que a usa, o Proprietário e os endereços aprovados para convite. Nada de uma empresa de teste sai para banco, prefeitura ou cliente.

## Como usar
- **Endereço:** é fixo, montado pela chave (`sbx-…`). Clique em **Copiar endereço** para mandar ao contato técnico.
- **Aplicativo:** uma empresa de teste atende **um aplicativo só**. Se ainda não há nenhum, clique em **Liberar um aplicativo** (vai para a aba Empresas do aplicativo). O aplicativo pode estar Em teste, Em homologação ou Homologado.
- **Próximo passo:** depois de liberar, envie ao contato técnico o endereço da empresa de teste e a **credencial de teste** (a que começa por `bqa_test_`). **Escrever para o contato técnico** abre o seu e-mail sem nenhum segredo no texto.
- **Endereços aprovados para convite:** sem aprovação, a empresa de teste só convida o endereço exato do Proprietário e pessoas do domínio do contato técnico do aplicativo (se esse domínio for de webmail, como Gmail ou Outlook, só o endereço exato). Para outro endereço, aprove aqui (até 3), com o código do autenticador.

## O que muda numa empresa de teste
- Faixa fixa "Ambiente de teste — nada aqui é real." em todas as telas e "[TESTE]" no título da aba.
- Banco, nota fiscal, WhatsApp, IA e importação de notas de entrada ficam indisponíveis. Credencial e certificado reais são recusados.
- Só saem e-mails de conta (convite, recuperação de senha) para usuários da própria empresa, com "[TESTE]" no assunto.
- Até 5 usuários, 10 envios de convite por dia (reenviar conta), arquivos de até 5 MB e 200 MB no total, e 5.000 escritas por dia na API de integração. Os dados ficam fora do backup.
- O e-mail de convite sai com texto fixo: o nome digitado do convidado, de quem convida e da empresa não vão no e-mail.
- Só os módulos do plano do ambiente de teste (e o de aplicativos parceiros) podem ser liberados; RH, PDV, Conecta e os outros ficam de fora.
- Pessoa física só com CPF da lista de documentos de teste.

## Perguntas frequentes
**A empresa de teste pode virar empresa real?** Não. A marca de teste é gravada na criação e não muda. Para uma empresa real, crie outro tenant.

**A credencial de produção do aplicativo funciona aqui?** Não. Na empresa de teste vale só a credencial de teste; na empresa real, só a de produção.

**Nunca envie dado real ao ambiente de teste.** Use os clientes de exemplo e os documentos de teste.
