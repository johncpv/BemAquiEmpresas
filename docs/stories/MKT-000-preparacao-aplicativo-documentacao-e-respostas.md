# MKT-000 — Preparação: aplicativo cadastrado, documentação oficial lida e respostas reais gravadas

| Campo | Valor |
|---|---|
| ID | MKT-000 |
| Título | Antes de qualquer código: o aplicativo do ERP é cadastrado no canal, a documentação oficial é lida com login, cada número que o conector usa como configuração é conferido com a fonte, as perguntas abertas são respondidas e respostas reais do canal, sem dado pessoal, são gravadas como base dos testes de contrato |
| Tamanho | P |
| Marco | M0 — Preparação |
| Status | Ready (depende do cadastro do aplicativo, D-01) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §1 (item 2), §2.1, §2.2 e §8 (itens 1, 4 e 5) · [Plano](../integracoes/marketplaces/00-plano.md) §3, §6 e §7 (item 4) · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 e §6 (o que ficou sem fonte) · [cadastros](../integracoes/cadastros/01-mercado-livre.md) · [duvidas](../integracoes/marketplaces/duvidas.md) (D-01) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) |
| Dependências | Cadastro do aplicativo no Mercado Livre (ação do PO, D-01) |
| Bloqueia | Todas as histórias MKT-00 e MKT-01 (a primeira é a MKT-00a) |
| Repositórios | ERP (só documentação e arquivos de exemplo de teste; nenhum código de produção) |
| Ordem | 1 (única do marco M0) |

> **Divisão em 000a e 000b (04/12/2026).** Decisão de execução para não travar o M1 enquanto o cadastro do aplicativo (D-01) não acontece: a história se divide em **MKT-000a**, a leitura da documentação pública (sem login, sem aplicativo), e **MKT-000b**, o que precisa do aplicativo cadastrado. A **000a** entrega o [documento de achados](../integracoes/marketplaces/07-achados-mercado-livre.md) com as tabelas dos CAs 3, 4 e 5 (linhas sem fonte oficial marcadas "não documentado"), os pontos sem fonte do CA 9, a seção "O que muda nas histórias" (CA 13) e a comparação com a Shopee (CA 14, com a coluna da Shopee ainda por conferir). A **000b**, depois do cadastro, fecha os CAs **1, 2, 6, 7, 8, 10, 11 e 12**, as linhas "não documentado" dos CAs 3 a 5, o que sobrou do CA 9 e o que sobrou do CA 14. Os critérios abaixo não mudam.

> **Texto de tela.** Esta história não tem tela. O que ela produz é lido por quem vai codar: um documento de achados, a tabela de configuração do conector e os arquivos de resposta saneados.

## User story
Como **time que vai construir a integração com o Mercado Livre**, quero **o aplicativo cadastrado, a documentação oficial lida com login e respostas reais do canal gravadas sem dado pessoal**, para **que as 36 histórias seguintes sejam escritas e testadas sobre o que o canal faz de verdade, e não sobre trechos de busca**.

## Contexto (conferido em 03/12/2026)
- **Tudo o que o plano sabe do Mercado Livre veio de trecho de busca** (benchmark, "Como ler as fontes"; plano §3): acesso válido por 6 horas, renovação de uso único válida por 6 meses, resposta ao aviso em até 500 ms, 8 tentativas em 1 hora, avisos perdidos guardados por 2 dias, limite de taxa "principalmente por aplicativo". Nada disso foi conferido na documentação oficial, que exige login.
- **Ficou sem fonte** (benchmark §6): os endereços de origem dos avisos, o tópico de reclamações, os anúncios de catálogo, onde fica o SKU do anúncio, a paginação de contas grandes e os códigos de situação.
- **Cadastro.** `docs/integracoes/cadastros/` só tem as instruções (`00-pre-requisitos.md`, `01-mercado-livre.md`); não registra o que foi enviado nem aprovado (D-01). A revisão §8 (item 1) passou o cadastro a bloqueio do início: sem o aplicativo não há esta história.
- **O canal não tem ambiente de teste.** Pelo levantamento, o aplicativo cria até 10 usuários de teste, que rodam em produção (a confirmar aqui).
- **Segurança 10 e arquitetura 9 da revisão** pediram esta história: os testes de contrato escritos sobre "respostas montadas à mão" provariam só a leitura que o próprio time fez da documentação.
- **Regra do repositório.** O repositório é público até o fim do trabalho; nenhuma credencial, token, id real de vendedor ou dado de pessoa pode entrar nele, nem em histórico de commit.

## Glossário
- **Documento de achados:** `docs/integracoes/marketplaces/07-achados-mercado-livre.md`, com cada pergunta, a resposta, a fonte (endereço da página oficial e data da leitura) e o que muda nas histórias.
- **Tabela de configuração do conector:** a seção do documento de achados com um número por linha (nome em `Limits`, valor, unidade, fonte, data), que a MKT-01a transcreve para o conector.
- **Resposta saneada:** resposta real do canal, obtida com usuário de teste, em que ids, nomes, documentos, endereços, telefones, e-mails e tokens foram trocados por valores fictícios do mesmo formato.
- **Usuário de teste:** conta criada pelo próprio canal para o aplicativo, sem pessoa real por trás.

## Critérios de aceite

### Cadastro e acesso
1. **Dado** o cadastro do aplicativo no Mercado Livre (ação do PO, D-01), **quando** ele é feito, **então** `docs/integracoes/cadastros/01-mercado-livre.md` registra a data, a situação (enviado, aprovado, pendente de quê), a URL de retorno e a de avisos cadastradas (as do domínio central), os tópicos marcados e os escopos pedidos; o `client_id` e o segredo **não** aparecem no documento: o segredo entra pela tela da plataforma na MKT-00b1 e, até lá, fica só com o PO (verificação: revisão do arquivo; varredura do CA 12).
2. **Dado** o aplicativo cadastrado, **quando** os usuários de teste são criados, **então** existem ao menos um vendedor e um comprador de teste, e o documento de achados registra quantos foram criados, o limite do canal, a validade deles e o que um usuário de teste consegue fazer (anunciar, comprar, gerar envio, gerar repasse); as senhas ficam fora do repositório (verificação: seção "Usuários de teste" do documento, sem credencial).

### Números do conector, com fonte
3. **Dado** a documentação oficial lida com login, **quando** a tabela de configuração do conector é preenchida, **então** ela traz, cada um com valor, unidade, endereço da página oficial e data da leitura: validade do token de acesso; validade do token de renovação; **se a renovação é de uso único** (e o que o canal responde ao reuso); escopos disponíveis e o mínimo que serve; **se o canal aceita ou exige PKCE** e com qual método (verificação: tabela sem linha vazia; linha sem fonte fica marcada "não documentado" com o que foi testado no lugar).
4. **Dado** a mesma leitura, **quando** a parte de avisos é preenchida, **então** a tabela traz o prazo de resposta do aviso, o número de tentativas e a janela, a permanência e a consulta dos avisos perdidos, os tópicos existentes (inclusive o de reclamações), o formato do recurso **por tópico** e os **endereços de origem dos avisos** (faixas publicadas ou "o canal não publica") (verificação: tabela; cada tópico com um exemplo de recurso).
5. **Dado** a mesma leitura, **quando** a parte de limites é preenchida, **então** a tabela traz os limites de taxa (por aplicativo, por vendedor e por recurso, com a janela e o cabeçalho ou código que o canal devolve ao estourar), o tamanho máximo de lote de cada consulta em lote e a paginação de listas grandes (verificação: tabela; cada limite com o recurso a que se aplica).

### Perguntas abertas respondidas
6. **Dado** a pergunta da revisão §8 (item 4), **quando** ela é investigada com um usuário de teste, **então** o documento responde **se o acesso concedido ao aplicativo no Mercado Livre alcança o relatório de repasses (liberações) do Mercado Pago** ou se pede uma segunda autorização do lojista, com a chamada feita e o resultado; a resposta indica o efeito na entrega M5 (verificação: seção própria, com a evidência saneada).
7. **Dado** a defesa contra aviso forjado (S-2), **quando** uma conta de teste pede um recurso (pedido, anúncio, envio) que é de outra conta de teste, **então** o documento registra **se o canal nega** e com qual código, por tipo de recurso; recurso que o canal **não** nega fica destacado como risco, com a conferência do vendedor na resposta como defesa obrigatória (verificação: tabela recurso × resultado).
8. **Dado** a regra "erro do aplicativo não é erro da conta" (S-1), **quando** as falhas de credencial são provocadas (segredo errado, `client_id` errado, token de renovação inválido, token de renovação já usado, acesso revogado pelo vendedor), **então** o documento lista o código e o corpo de erro de cada uma e classifica cada código como **do aplicativo** ou **da conta**; código ambíguo fica marcado, com a regra mais segura (tratar como do aplicativo: não derruba conta) (verificação: tabela de códigos com a classificação).
9. **Dado** os pontos sem fonte do benchmark §6 que as histórias da entrega M1 usam (onde fica o SKU do anúncio, marca de anúncio de catálogo, códigos de situação do anúncio, tipos de logística, estoque por origem, quem pode autorizar e como o canal sinaliza quem não é o titular), **quando** a leitura termina, **então** cada um tem resposta com fonte ou a marca "não documentado: observado em resposta real" (verificação: seção "Pontos sem fonte", sem item em branco).

### Respostas reais, sem dado pessoal
10. **Dado** os usuários de teste, **quando** as chamadas que a entrega M1 usa são feitas (troca do código, renovação, leitura do vendedor, lista e detalhe de anúncio com e sem variação, aviso de cada tópico marcado, lista de avisos perdidos, erro de limite de taxa e os erros de credencial do CA 8), **então** cada resposta é gravada, **saneada**, em `tests/BemAqui.Integration.Tests/Marketplaces/Samples/mercadolivre/`, com um arquivo de índice que diz a chamada, a data, a versão da API e o que foi trocado; as chamadas das entregas M2 a M5 (pedido, envio, tarifas, repasse) entram na lista do que falta gravar, com a história dona (verificação: pasta e índice; contagem de arquivos igual à do índice).
11. **[Segurança]** **Dado** uma resposta real, **quando** ela é saneada, **então** ids de vendedor, de comprador, de pedido e de anúncio, apelidos, nomes, documentos, endereços, telefones, e-mails, tokens, `code` e `client_id` são trocados por valores fictícios **do mesmo formato e tamanho**, a estrutura e os nomes de campo ficam intactos e o roteiro de saneamento (o que trocar e por quê) fica escrito no documento de achados, para as próximas gravações seguirem o mesmo (verificação: revisão por uma segunda pessoa, com a lista de campos conferida arquivo a arquivo).
12. **[Segurança]** **Dado** o repositório, **quando** a varredura de dado real roda sobre a pasta de exemplos e os documentos desta história, **então** não há credencial, token no formato do canal, `client_id`, segredo, e-mail ou documento válido; nenhum arquivo bruto (não saneado) foi commitado em momento algum, e as respostas brutas ficam fora do repositório e são apagadas ao fim da história (verificação: varredura por expressão do formato de token e de documento; conferência do histórico do branch antes do merge).

### Entrega às histórias
13. **Dado** o documento de achados, **quando** ele é fechado, **então** traz a seção "O que muda nas histórias", com uma linha por história afetada (MKT-00b1, 00b2, 00c2, 00d1, 01a, 01b, 01c e as que a leitura atingir): o número confirmado, o que divergiu do levantamento e o ponto em aberto que se fecha; divergência que muda desenho (por exemplo, renovação que não é de uso único, canal que não aceita PKCE, repasse que pede segunda autorização) vira item em [duvidas.md](../integracoes/marketplaces/duvidas.md) antes de a história afetada começar (verificação: seção preenchida; itens novos em `duvidas.md` quando houver).
14. **Dado** a rodada em papel da Shopee (A-3), **quando** a MKT-00a pedir, **então** esta história já deixou registrado, numa seção do documento de achados, o formato real de autorização, de aviso e de anúncio do Mercado Livre lado a lado com o que a documentação pública da Shopee descreve, só nos pontos em que os dois diferem (assinatura por chamada, id da loja na autorização, validade do acesso), para a 00a não fixar o contrato com a forma de um canal só (verificação: tabela comparativa com fonte).

## Regras de negócio e técnicas
- **Nada de credencial no repositório.** `client_id`, segredo, tokens, senhas dos usuários de teste e respostas brutas ficam fora dele, inclusive do histórico. O segredo só entra no sistema pela tela da plataforma (MKT-00b1).
- **Todo número tem fonte e data.** Número sem página oficial fica marcado "não documentado", com o que foi observado.
- **Sem dado pessoal.** Só usuários de teste do canal; mesmo assim, toda resposta é saneada antes de entrar no repositório.
- **Sem código de produção, sem migration, sem job.** As chamadas são feitas à mão (cliente HTTP), fora do sistema.
- **Regra de terceiro é configuração.** O que esta história confirma vira `Limits` do conector na MKT-01a, nunca constante no núcleo.
- **A documentação do canal muda.** Cada linha leva a data da leitura, e a MKT-01z reconfere a tabela antes da implantação.

## O que muda
- **Documento novo:** `docs/integracoes/marketplaces/07-achados-mercado-livre.md` (achados, tabela de configuração, perguntas respondidas, roteiro de saneamento, o que muda nas histórias).
- **Documento atualizado:** `docs/integracoes/cadastros/01-mercado-livre.md` (situação do cadastro, sem credencial).
- **Pasta nova de exemplos:** `tests/BemAqui.Integration.Tests/Marketplaces/Samples/mercadolivre/`, com o índice e as respostas saneadas.
- **`duvidas.md`:** itens novos, se alguma divergência mudar o desenho.
- **Código, tabelas, permissões, telas e ajuda:** nenhum.

## Telas e estados
Não há tela. O entregável é documento e arquivo de exemplo.

## Plano de testes
- **Verificação por entregável**, conforme cada critério: documento de achados completo, tabela de configuração sem linha vazia, pasta de exemplos com o índice.
- **Varredura de dado real** sobre a pasta de exemplos e os documentos (formato de token do canal, e-mail, CPF e CNPJ válidos); ela passa a rodar no bloco de CI do módulo, que nasce na MKT-00a (A-13).
- **Revisão por segunda pessoa** do saneamento, arquivo a arquivo.
- Sem teste de unidade, integração, Vitest ou E2E: não há código.

## Fora do escopo
- Qualquer código do módulo, do conector ou das telas: da **MKT-00a** em diante.
- Gravar respostas de pedido, envio, tarifas e repasse: cada história dona das entregas M2 a M5 grava as suas, com o roteiro de saneamento daqui.
- Cadastro em Shopee, Amazon, Magalu e TikTok Shop: épicos MKT-02 a MKT-05.
- Homologação e primeira nota real acompanhada: **MKT-01z** (revisão §8, item 5).
- Certificação de integrador no canal (benchmark §6).

## Pontos em aberto
- **Cadastro do aplicativo (D-01, [PO]).** É ação do PO e bloqueia o início (revisão §8, item 1). Sem data.
- **Prazo de aprovação do aplicativo.** Se o canal demorar, a história começa pela leitura da documentação (CAs 3 a 5 e 9), que só pede login, e fecha quando os usuários de teste existirem.
- **Usuário de teste gera repasse?** Se não gerar, o CA 6 responde só pelo alcance do acesso (a chamada é aceita ou negada), e o formato do relatório fica para a entrega M5, com uma conta real e consentimento do lojista.
- **Onde guardar as respostas brutas durante o trabalho.** Premissa: máquina de quem executa, fora de qualquer pasta sincronizada, apagadas ao fechar a história.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): história nova, pedida pela segurança (achado 10) e pela arquitetura (achado 9); abre a entrega M0 e bloqueia todas as outras. | Claude |
| 04/12/2026 | 0.3 | História dividida em 000a (leitura da documentação pública, feita) e 000b (depende do cadastro do aplicativo, D-01); critérios inalterados. Achados em 07-achados-mercado-livre.md; dúvidas D-21 a D-24. | Claude |
