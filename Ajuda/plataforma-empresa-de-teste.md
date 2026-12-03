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
- **Endereços aprovados para convite:** a empresa de teste só convida pessoas do mesmo domínio do Proprietário ou do contato técnico. Para outro endereço, aprove aqui (até 3), com o código do autenticador.

## O que muda numa empresa de teste
- Faixa fixa "Ambiente de teste — nada aqui é real." em todas as telas e "[TESTE]" no título da aba.
- Banco, nota fiscal, WhatsApp, IA e importação de notas de entrada ficam indisponíveis. Credencial e certificado reais são recusados.
- Só saem e-mails de conta (convite, recuperação de senha) para usuários da própria empresa, com "[TESTE]" no assunto.
- Até 5 usuários, 10 convites por dia e arquivos de até 5 MB. Os dados ficam fora do backup.
- Pessoa física só com CPF da lista de documentos de teste.

## Perguntas frequentes
**A empresa de teste pode virar empresa real?** Não. A marca de teste é gravada na criação e não muda. Para uma empresa real, crie outro tenant.

**A credencial de produção do aplicativo funciona aqui?** Não. Na empresa de teste vale só a credencial de teste; na empresa real, só a de produção.

**Nunca envie dado real ao ambiente de teste.** Use os clientes de exemplo e os documentos de teste.
