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
- Conta do Banco Inter (banco 077) cadastrada em Financeiro → Contas e caixas.
- Integração pedida e aprovada no Internet Banking do Inter (fora do sistema; veja "Antes de começar").
- Credencial e certificado salvos na conta, em **Produção**.
- Conexão testada com **Testar conexão**.
- Cobrança real liberada pelo BemAqui (pedido pelo Proprietário na conta).
- Aviso de pagamento ativo, para a baixa do boleto pago ser automática.

## Perguntas frequentes
**Quem pode configurar?** Só os membros do Proprietário, com a confirmação do código da verificação em duas etapas. Quem vê o Financeiro ou as Configurações enxerga a situação, sem nenhum segredo.

**Posso ligar mais de uma conta do Inter?** Pode. Cada conta tem o seu client id, o seu client secret e o seu certificado.

## No ambiente de teste
Numa empresa de teste, esta tela mostra o cartão **Banco simulado**: a conta "Banco simulado" (banco 999) emite boleto, recebe pagamento e traz extrato aqui dentro, sem banco. Nenhuma credencial ou certificado é aceito.
- O boleto simulado não tem código de barras nem QR Code; a linha digitável tem dígitos inválidos e, no lugar do Pix, vem um texto `SIMULADO-…`. O PDF traz a marca "AMBIENTE DE TESTE". Não pode ser pago.
- O aplicativo parceiro simula o pagamento e o vencimento de um título e a chegada de linhas no extrato pelas rotas de simulação da API de integração. O título é baixado como se o aviso do banco tivesse chegado.
- Para forçar erro: valor terminado em **,91** faz o banco recusar a emissão; **,92** deixa o banco indisponível (a emissão pede nova tentativa).
