---
titulo: Banco Inter
rota: /app/configuracoes/integracoes/inter
aba: integracoes-inter
padrao: true
modulo: settings
---

## Para que serve
Ligar cada conta do Banco Inter ao sistema, uma vez, para emitir boletos e ler o extrato sem digitar nada no banco. A lista mostra as contas cadastradas com o banco 077 e a situação de cada uma.

## Antes de começar (fora do sistema)
Este passo é feito **no Internet Banking do Inter**, não no BemAqui, e o banco demora para aprovar: faça primeiro.
1. Entre no Internet Banking PJ do Inter, com acesso de administrador, na conta do **mesmo CNPJ** da empresa. Abra **Soluções para sua empresa → Nova integração** (em algumas contas o caminho é **Integrar → Nova Integração**; os nomes podem variar).
2. Escolha a conta corrente que vai receber os boletos e marque **somente**: **Cobrança** (Emitir, Cancelar, Consultar), **Extrato e Saldo** (Consultar) e, em **Pix**, só **Webhooks** (Cadastrar, Consultar).
3. **Não marque** pagamentos (boleto, Pix, lote, DARF), Pix cobrança, devolução de Pix, Pix automático nem nenhuma outra opção. O sistema não paga nada pelo banco, e uma credencial que pode pagar é **recusada**.
4. Confirme o pedido e **anote a data**. O Inter informa prazo de **até 30 dias úteis** (um caso real levou 11). Aprovada, a integração aparece na lista do Internet Banking com a situação **Novo**; só então dá para baixar o certificado (`.crt` e `.key`) e copiar o client id e o client secret.
5. Esses itens são a chave da conta: **não mande por e-mail nem por WhatsApp**. Ninguém do BemAqui pede esses dados. Eles entram só pela tela.

**Atenção ao ambiente:** na hora de configurar, escolha **Produção**. O **Sandbox** é só para quem tem credencial de teste do Inter.

## Como usar
- Toque na conta para abrir o detalhe e **Configurar integração**.
- Ainda não tem a conta aqui? Cadastre em Financeiro → **Contas e caixas**, com o banco **077 - Banco Inter**. Ela aparece nesta lista.
- Conta com o certificado perto de vencer abre direto em **Trocar credenciais**.
- O **Aviso de pagamento** (baixa automática do boleto pago) é ligado no detalhe de cada conta, depois de testar a conexão.

## Situações
- **Não conectada**: a conta existe, mas a integração ainda não foi configurada (ou foi desligada).
- **Sandbox**: ligada ao ambiente de teste do Inter. Nenhum boleto é cobrança real.
- **Produção**: ligada ao Inter de verdade. A cobrança real só começa depois que o BemAqui libera a cobrança real da empresa: fale com o suporte do BemAqui (veja a ajuda da conta).
- **Certificado vence em breve**: faltam 30 dias ou menos. Troque as credenciais antes de vencer.
- **Certificado vencido**: a emissão de boletos para até as credenciais serem trocadas.

## Passos na Central
- Integração pedida no Internet Banking do Inter, só com as permissões de "Marque no Inter" (fora do sistema).
- Aprovação do Inter: a integração aparece na lista do Internet Banking com a situação **Novo** (fora do sistema; o Inter informa até 30 dias úteis).
- Certificado (`.crt` e `.key`), client id e client secret baixados do Inter (fora do sistema).
- Conta do Banco Inter (banco 077) cadastrada em Financeiro → Contas e caixas.
- Credencial e certificado salvos na conta, em **Produção**.
- Conexão testada com **Testar conexão**.
- Cobrança real liberada pelo BemAqui (pedido pelo Proprietário na conta).
- Aviso de pagamento ativo, para a baixa do boleto pago ser automática.
- Multa e juros conferidos com a contadora em Configurações → Cobrança (**Marcar como conferido**).
- Primeiro boleto real emitido por esta conta, com acompanhamento.

## Marque no Inter
- **Cobrança** (boleto com Pix): Emitir, Cancelar, Consultar.
- **Extrato e Saldo**: Consultar.
- **Pix**: só **Webhooks** (Cadastrar, Consultar).

## Não marque no Inter
- **Pagamentos** (pagar boleto, pagar por Pix, pagamento em lote, DARF): o sistema não paga, e a integração com pagamento é recusada.
- **Pix cobrança** (imediata ou com vencimento).
- **Devolução de Pix**.
- **Pix automático**.
- Qualquer outra opção fora de "Marque no Inter": se sobrar permissão, a integração é recusada.

## Internet Banking do Inter
Peça a integração no [Internet Banking do Inter](https://contadigital.inter.co/), pelo computador, com acesso de administrador da conta PJ: **Soluções para sua empresa → Nova integração** (em algumas contas, **Integrar → Nova Integração**).

## Texto para cobrar o Inter
Olá. Em __/__/____ pedimos pelo Internet Banking a integração "________" (Cobrança, Extrato e Saldo, Webhooks do Pix) para a conta ________. Ela ainda aguarda aprovação. Pode verificar o andamento, por favor? Obrigado.

## Checklist na Central
Na Central de integrações, o cartão do Banco Inter tem o checklist em **Passos** (com mais de uma conta, um por conta em **Ver contas**).
- Os passos de dentro marcam sozinhos, pelo que está gravado no sistema.
- Os três passos de fora (pedir, aprovação e baixar os arquivos) quem edita as Configurações marca com **Marcar como feito**, informando a data (por exemplo, "Pedi ao Inter em 02/12/2026"). É só uma anotação: o sistema não fala com o banco. A data não pode ser futura nem de mais de um ano atrás, e **Desfazer** apaga a anotação. Tudo fica na auditoria.
- Ainda sem conta do Inter cadastrada? A anotação fica "sem conta" e passa sozinha para a primeira conta do Inter que for cadastrada.
- Com o pedido anotado, o passo da aprovação mostra "há N dias úteis; o Inter informa até 30" (de segunda a sexta; feriado não é descontado). Com 15 dias úteis aparece o texto pronto para cobrar o gerente, com a data do pedido já preenchida: use **Copiar texto** e mande pelo canal do seu gerente. O sistema não envia nada. Passados 30 dias úteis, o cartão fica em alerta e o pedido entra na **Minha pauta**.
- Depois que a credencial é salva, os passos de fora aparecem como feitos.
- Com a conta funcionando, a linha da conta mostra a validade do certificado, o último aviso de pagamento e a última conferência do extrato.
- **Baixar roteiro** gera o PDF do checklist da conta (os passos, Marque e Não marque no Inter, a situação de hoje com as datas anotadas e, quando já vale cobrar, o texto pronto para o gerente). Mande ao gerente do Inter ou ao financeiro: o arquivo não tem client id, client secret, certificado nem dado de contato.

## Perguntas frequentes
**Quem pode configurar?** Só os membros do Proprietário, com a confirmação do código da verificação em duas etapas. Quem vê o Financeiro ou as Configurações enxerga a situação, sem nenhum segredo.

**Posso ligar mais de uma conta do Inter?** Pode. Cada conta tem o seu client id, o seu client secret e o seu certificado.

## No ambiente de teste
Numa empresa de teste, esta tela mostra o cartão **Banco simulado**: a conta "Banco simulado" (banco 999) emite boleto, recebe pagamento e traz extrato aqui dentro, sem banco. Nenhuma credencial ou certificado é aceito.
- O boleto simulado não tem código de barras nem QR Code; a linha digitável tem dígitos inválidos e, no lugar do Pix, vem um texto `SIMULADO-…`. O PDF traz a marca "AMBIENTE DE TESTE". Não pode ser pago.
- O aplicativo parceiro simula o pagamento e o vencimento de um título e a chegada de linhas no extrato pelas rotas de simulação da API de integração. O título é baixado como se o aviso do banco tivesse chegado.
- Para forçar erro: valor terminado em **,91** faz o banco recusar a emissão; **,92** deixa o banco indisponível (a emissão pede nova tentativa).
