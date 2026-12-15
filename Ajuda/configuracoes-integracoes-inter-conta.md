---
titulo: Conta do Banco Inter
rota: /app/configuracoes/integracoes/inter/$contaId
aba: integracoes-inter-conta
padrao: true
modulo: settings
---

## Para que serve
Configurar, testar, trocar e desligar a integração de uma conta do Inter. As credenciais e o certificado ficam guardados cifrados e **nunca aparecem de novo**: a tela mostra só "configurado em … por …", o fim do client id, a validade, o titular e a impressão digital do certificado.

## Antes de começar (fora do sistema)
Este passo é feito **no Internet Banking do Inter**, não no BemAqui, e o banco demora para aprovar: faça primeiro.
1. Entre no Internet Banking PJ do Inter, com acesso de administrador, na conta do **mesmo CNPJ** da empresa. Abra **Soluções para sua empresa → Nova integração** (em algumas contas o caminho é **Integrar → Nova Integração**; os nomes podem variar).
2. Escolha a conta corrente que vai receber os boletos e marque **somente**: **Cobrança** (Emitir, Cancelar, Consultar), **Extrato e Saldo** (Consultar) e, em **Pix**, só **Webhooks** (Cadastrar, Consultar).
3. **Não marque** pagamentos (boleto, Pix, lote, DARF), Pix cobrança, devolução de Pix, Pix automático nem nenhuma outra opção. O sistema não paga nada pelo banco, e uma credencial que pode pagar é **recusada**.
4. Confirme o pedido e **anote a data**. O Inter informa prazo de **até 30 dias úteis** (um caso real levou 11). Aprovada, a integração aparece na lista do Internet Banking com a situação **Novo**; só então dá para baixar o certificado (`.crt` e `.key`) e copiar o client id e o client secret.
5. Esses itens são a chave da conta: **não mande por e-mail nem por WhatsApp**. Ninguém do BemAqui pede esses dados. Eles entram só pela tela.

## Como usar
- **Configurar integração**: escolha o **Ambiente**: **Produção**, que é o Inter de verdade (o **Sandbox** é só para quem tem credencial de teste do Inter; a credencial de produção não funciona nele), informe o client id, o client secret e a conta corrente (já vem a da conta cadastrada) e envie o certificado. Clique em **Salvar integração bancária** e confirme o código do aplicativo autenticador. O sistema confere o certificado e a credencial no Inter antes de gravar.
- **Testar conexão**: pede um acesso ao Inter e lê o saldo, sem nenhum efeito. A tela mostra "Enviado", "Aguardando" e, depois de 30 segundos, "Demorando"; no fim, "Conexão com o Inter funcionando" com os escopos, ou o motivo da recusa e o que fazer. Não precisa clicar de novo enquanto testa.
- **Trocar credenciais**: na renovação anual do certificado ou num client secret novo. Envie só o que mudou. As credenciais novas são testadas antes; se falharem, as atuais continuam valendo. O Proprietário é avisado da troca.
- **Desligar integração**: apaga as credenciais e o certificado. Os boletos já emitidos continuam no banco e são conferidos pelo extrato ou pela baixa manual.
- **Histórico de alterações**: quem mudou, quando e o quê (ambiente, conta corrente, "credenciais alteradas", certificado trocado), sem os valores.

## Aviso de pagamento
O Inter avisa o sistema quando o cliente paga o boleto ou o Pix do boleto, e o título baixa sozinho. O aviso só faz o sistema **reconsultar o boleto no banco**: o valor pago e a data vêm sempre da consulta, nunca do aviso.
- **Ativar aviso de pagamento**: o diálogo mostra, uma a uma, as condições: **conexão testada** e **cobrança real liberada pelo BemAqui**. Com as duas atendidas, clique e confirme o código do aplicativo autenticador. O sistema cadastra no Inter o endereço do aviso e mostra "Aviso de pagamento ativo desde dd/mm/aaaa". O endereço completo aparece **uma única vez**, com **Copiar**, para o caso de precisar cadastrá-lo à mão no Internet Banking; depois, só a máscara.
- **Trocar endereço do aviso**: gera um endereço novo e cadastra no Inter. O antigo continua aceito por 24 horas e depois é recusado. Os Proprietários são avisados.
- **Modo do endereço**: onde vai a senha do endereço (no fim, depois de "?t=", ou no caminho). Depende do que o Inter aceita; os dois são seguros.
- **Última entrega** e **Última conferência**: quando chegou o último aviso e quando rodou a conferência diária, com o resultado (consultados, baixados, a conferir).
- **Sem o aviso**, os boletos pagos só baixam na conferência das 7h e das 13h, que consulta no Inter os boletos pagos, cancelados e expirados. Se a conferência falhar 3 vezes seguidas, os Proprietários e o Financeiro são avisados.
- Pagamento com diferença (a menos, a mais ou de boleto já cancelado) **não baixa sozinho**: aparece em Financeiro → A receber → **Pagamentos a conferir**.

## Ambiente
- **Sandbox**: ambiente de teste do Inter. A faixa "Ambiente de teste do banco" aparece no topo.
- **Produção**: o Inter de verdade. A credencial de produção pode ser salva e testada, mas boleto, aviso de pagamento e extrato ficam bloqueados enquanto o BemAqui não liberar a cobrança real desta empresa (veja "A cobrança real ainda não foi liberada", abaixo). Depois, ligar a produção pede a confirmação **Ligar a cobrança real**.

## A cobrança real ainda não foi liberada
Com a credencial de produção salva e testada, a tela (ou o boleto, o aviso e o extrato) pode dizer que a cobrança real ainda não foi liberada. **É esperado**: a liberação é uma etapa do BemAqui, feita depois de o teste da conexão passar, para evitar cobrança real sem conferência. Como pedir: **fale com o suporte do BemAqui**, diga que o teste da conexão passou e peça a liberação da cobrança real. Liberada, volte aqui e clique em **Ativar aviso de pagamento**. A mensagem da tela é "A cobrança real desta empresa ainda não foi liberada pelo BemAqui.", seguida de como pedir.

## Cobrança real
O bloco **Cobrança real** mostra se esta empresa pode emitir boleto de verdade: **Não liberada**, **Aguardando o BemAqui**, **Liberada**, **Recusada** (com o motivo) ou **Suspensa** (com o motivo).
- **O que precisa antes de pedir** (cada item aparece com "sim" ou "não" e o que fazer): credencial salva em **Produção**; **Testar conexão** aprovado nas últimas 24 horas; escopos de cobrança, extrato e webhook concedidos e nenhum escopo de pagamento; certificado com mais de 30 dias de validade e do mesmo CNPJ da empresa; multa e juros marcados como conferidos em Configurações → Cobrança.
- **Pedir liberação da cobrança real**: só uma pessoa do grupo **Proprietário** pede. Marque a ciência ("A partir da liberação, os boletos são cobrança de verdade.") e confirme o código do aplicativo autenticador. O pedido vai ao BemAqui com a evidência da conta (ambiente, último teste, escopos, validade e impressão digital do certificado), **sem nenhum segredo**.
- **Resposta**: o BemAqui confere e aprova ou recusa. Os Proprietários recebem o aviso no sino e por e-mail, com o próximo passo. Aprovada, vale na hora, sem esperar atualização do sistema.
- **O pedido caiu?** Se a credencial, o certificado ou a configuração mudar depois do pedido, ele deixa de valer. Confira e peça de novo.
- **Vale para a empresa inteira**: a liberação é da empresa, não só desta conta. Outra conta do Inter do mesmo CNPJ já nasce liberada, sem pedido novo.
- **Liberada (sem pedido registrado)**: a liberação foi feita pelo BemAqui direto no cadastro, antes desta tela existir. Vale como liberada.

## Perguntas frequentes
**Por que pede o código de novo?** Salvar, trocar e desligar mexem com a chave da conta da empresa. O sistema pede o código do aplicativo autenticador, e a confirmação vale por 15 minutos.

**O certificado vai vencer. O que faço?** O Proprietário recebe o aviso 30, 15, 7 e 1 dia antes, com o link direto para **Trocar credenciais**. Gere o certificado novo no Inter e envie aqui.

**"Faltam escopos na credencial"?** Libere os escopos que faltam na integração do Internet Banking do Inter e teste de novo.

**O aviso chegou, mas o título não baixou?** Veja se o pagamento está em **Pagamentos a conferir** (valor diferente) ou se o boleto foi feito direto no Internet Banking (fora do sistema: ele aparece na conciliação do extrato). Os avisos recebidos ficam em Configurações → Integrações → **Eventos recebidos**.
