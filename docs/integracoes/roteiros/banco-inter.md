# Como ligar o Banco Inter ao BemAqui

Roteiro de integração. Versão de 14/12/2026. Serve a qualquer empresa cliente.

## O que você ganha

- Boleto com Pix emitido direto do título a receber, sem digitar nada no banco.
- Baixa automática: o cliente paga e o título baixa sozinho.
- Extrato do Inter dentro do sistema, todo dia, para a conciliação.

O sistema **não paga nada** pelo banco. Ele só cobra e consulta. Por isso a integração é pedida **sem** nenhuma permissão de pagamento.

## Antes de começar

| O que | Quem |
|---|---|
| Acesso de administrador ao **Internet Banking PJ do Inter** (pelo computador), na conta da empresa | Quem movimenta a conta no banco |
| Usuário do BemAqui no grupo **Proprietário**, com a **verificação em duas etapas** ativa (aplicativo autenticador no celular) | Quem vai configurar no sistema |
| A conta do Inter é do **mesmo CNPJ** da empresa cadastrado no BemAqui | Conferir |

São quatro partes. A primeira leva uns 10 minutos e deve ser feita **primeiro**, porque depois dela o banco demora para aprovar.

---

## Parte 1: pedir a integração no Inter (cerca de 10 minutos)

1. Entre no Internet Banking PJ do Inter.
2. Abra **Soluções para sua empresa → Nova integração**. Em algumas contas o caminho aparece como **Integrar → Nova Integração**: os nomes na tela do Inter podem variar. Na dúvida, tire uma foto da tela **antes de confirmar** e mande ao suporte do BemAqui.
3. Dê um nome à integração, sem acento (por exemplo, "BemAqui ERP - Cobranca").
4. Escolha a conta corrente que vai receber os boletos.
5. Marque **somente** estas permissões:

| Grupo | Marque |
|---|---|
| **Cobrança** (boleto com Pix) | Emitir, Cancelar, Consultar |
| **Extrato e Saldo** | Consultar |
| **Pix** | Só **Webhooks**: Cadastrar, Consultar |

6. **Não marque** nenhuma destas:

| Não marque | Por quê |
|---|---|
| Pagamentos (pagar boleto, pagar por Pix, pagamento em lote, DARF) | O sistema não paga. Com isso marcado, o BemAqui **recusa** a integração e seria preciso pedir outra ao banco |
| Pix cobrança (imediata ou com vencimento) | Não é usado. O Pix vem dentro do boleto |
| Devolução de Pix | Não é usada |
| Pix automático | Não é usado |
| Qualquer outra opção fora da tabela do passo 5 | Se sobrar permissão, a integração é recusada |

7. Confirme o pedido e **anote a data**.

## Parte 2: esperar a aprovação do Inter

- O Inter informa prazo de **até 30 dias úteis**. Caso real: 11 dias úteis. Trate como exemplo, não como promessa.
- Aprovada, a integração aparece na lista do Internet Banking com a situação **Novo**.
- Passou de 15 dias úteis sem resposta? Fale com o gerente do Inter. Texto pronto:

> Olá. Em __/__/____ pedimos pelo Internet Banking a integração "________" (Cobrança, Extrato e Saldo, Webhooks do Pix) para a conta ________. Ela ainda aguarda aprovação. Pode verificar o andamento, por favor? Obrigado.

**Enquanto espera, adiante no BemAqui:**

1. **Financeiro → Contas e caixas:** confira se a conta do Inter está cadastrada com o banco **077 - Banco Inter**, a agência e o número da conta. Se não estiver, cadastre.
2. **Configurações → Cobrança:** confira com a contadora a multa, os juros e a regra do boleto vencido, e use **Marcar como conferido**.
3. Confirme que quem vai configurar tem a verificação em duas etapas funcionando.

## Parte 3: baixar o certificado e as chaves (cerca de 5 minutos)

Com a integração na situação **Novo**:

1. Abra a integração na lista do Inter.
2. **Baixe o certificado.** Vem um arquivo compactado com dois arquivos: um `.crt` e um `.key`. Descompacte numa pasta do seu computador.
3. Copie o **client id** e o **client secret**.

Cuidados:

- Esses itens são a chave da conta para cobrança. **Não mande por e-mail nem por WhatsApp.** Entram só pela tela do BemAqui.
- **Ninguém do BemAqui vai pedir esses dados.** Se alguém pedir, não envie e avise o suporte.
- Depois de configurar, apague os arquivos do computador. O sistema guarda tudo protegido e nunca mostra de novo.

## Parte 4: configurar no BemAqui (cerca de 15 minutos)

1. Abra **Configurações → Integrações → Banco Inter**.
2. Clique na conta do Inter e em **Configurar integração**.
3. Preencha:

| Campo | O que pôr |
|---|---|
| **Ambiente** | **Produção**. Sandbox é só para quem tem credencial de teste do Inter |
| **Client id** | O que você copiou do Inter |
| **Client secret** | O que você copiou do Inter |
| **Conta corrente** | Já vem preenchida. Confira (só números) |
| **Certificado** | Envie o `.crt` e o `.key` |

4. Clique em **Salvar integração bancária** e digite o código do aplicativo autenticador.
5. Clique em **Testar conexão**. Tem de aparecer "Conexão com o Inter funcionando", com as permissões. O teste só consulta o saldo; não tem efeito nenhum.
6. Se a tela disser que a **cobrança real desta empresa ainda não foi liberada pelo BemAqui**, é esperado: a liberação é feita pelo BemAqui, depois do teste aprovado. Fale com o suporte do BemAqui, diga que o teste passou e peça a liberação. (Quando o pedido pela tela existir, este passo vira um botão.)
7. Liberada a cobrança real, na mesma tela, em **Aviso de pagamento**, clique em **Ativar aviso de pagamento** e digite o código. Aparece "Aviso de pagamento ativo desde…". É isso que faz o título baixar sozinho.

## Conferir se está funcionando

1. **Extrato:** em Financeiro → Contas e caixas → conta do Inter → Extrato → **Extrato do banco**, use **Buscar agora**. Compare o saldo com o do Internet Banking. Tem de ser igual.
2. **Primeiro boleto de verdade:** combine a data com o suporte do BemAqui e emita o primeiro com acompanhamento. Confira que ele aparece no Internet Banking. Quando for pago, o título baixa sozinho.

## Se algo der errado

| O que aparece | O que fazer |
|---|---|
| "Esta credencial pode fazer pagamentos…" | A integração foi pedida com permissão de pagamento ou de Pix além do combinado. Peça outra no Inter, só com o que está na Parte 1 |
| "Faltam escopos na credencial" | Faltou marcar alguma permissão da Parte 1. Ajuste no Inter e use **Testar conexão** de novo |
| Recusa do certificado (outro CNPJ, vencido, chave que não é a dele) | Confira se os dois arquivos são da mesma integração e se a conta é do CNPJ da empresa. Baixe de novo no Inter |
| "A cobrança real desta empresa ainda não foi liberada pelo BemAqui" | É o passo 6 da Parte 4: peça a liberação ao suporte do BemAqui |
| O sistema pede o código de novo | É normal. Salvar, trocar e desligar pedem o código do autenticador; a confirmação vale 15 minutos |
| O cliente pagou e o título não baixou | Veja em Financeiro → A receber → **Pagamentos a conferir** (valor pago diferente do boleto). Se não estiver lá, fale com o suporte |
| Não aparece a aba **Banco Inter** ou o botão **Configurar integração** | O usuário não é do grupo Proprietário. Peça a quem é |

## Renovação (daqui a um ano)

- O certificado do Inter **vale 1 ano**.
- O sistema avisa o Proprietário 30, 15, 7 e 1 dia antes, com o link para **Trocar credenciais**.
- Gere o certificado novo no Inter e envie na tela. O sistema testa o novo antes de trocar; se falhar, o atual continua valendo.
- **Não deixe para a última semana.** Se o Inter exigir uma integração nova na renovação, pode haver espera de aprovação outra vez. **A confirmar com o Inter.** Marque um lembrete para 60 dias antes do vencimento.

## Desligar

- **Configurações → Integrações → Banco Inter → conta → Desligar integração.** O sistema apaga as chaves e o certificado. Os boletos já emitidos continuam valendo no banco.
- **Suspeita de vazamento da chave:** desligue na tela, cancele a integração no Internet Banking do Inter e peça uma nova.

## Lista para acompanhar

| # | Passo | Feito em | Por quem |
|---|---|---|---|
| 1 | Pedido feito no Inter, só com as permissões da Parte 1 | | |
| 2 | Conta do Inter conferida em Contas e caixas (banco 077) | | |
| 3 | Multa e juros conferidos com a contadora | | |
| 4 | Inter aprovou (situação "Novo") | | |
| 5 | Certificado baixado; client id e client secret copiados | | |
| 6 | Integração salva em **Produção** | | |
| 7 | "Conexão com o Inter funcionando" | | |
| 8 | Cobrança real liberada pelo BemAqui | | |
| 9 | Aviso de pagamento ativo | | |
| 10 | Extrato buscado e saldo igual ao do banco | | |
| 11 | Primeiro boleto real emitido, com acompanhamento | | |
| 12 | Arquivos do certificado apagados do computador | | |
| 13 | Lembrete da renovação marcado (60 dias antes do vencimento) | | |
