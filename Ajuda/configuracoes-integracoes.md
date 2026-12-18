---
titulo: Central de integrações
rota: /app/configuracoes/integracoes
aba:
padrao: true
modulo: settings
---

## Para que serve
Ver num lugar só as integrações da empresa (banco, nota fiscal, aplicativos e canais de venda), o que falta em cada uma e o que está parado. Cada cartão mostra a situação, o próximo passo numa linha e o botão que leva à tela onde a ação acontece. A situação é calculada do que está gravado no sistema; só os passos feitos fora do sistema (como o pedido ao banco) são anotados à mão, no checklist.

## Antes de começar (fora do sistema)
Algumas integrações começam **fora do BemAqui** e demoram: comece por elas.
- **Banco Inter**: peça a integração no Internet Banking do Inter. O banco informa até 30 dias úteis. O que marcar e o que **não** marcar está na ajuda do Banco Inter, em "Antes de começar (fora do sistema)".
- **Emissor fiscal**: traga o certificado digital A1 da empresa e as respostas da contadora. A lista está na ajuda do Emissor fiscal, em "O que trazer antes de começar".
- **Conecta e WhatsApp**: gere o código de pareamento no Conecta. O passo a passo está na ajuda do Conecta.

## Como usar
- Os cartões vêm na ordem do que pede atenção: primeiro o **crítico** (faixa vermelha à esquerda), depois o **alerta** (faixa âmbar), o informativo, o que está funcionando e, por último, o que ainda não começou.
- Toque no botão do cartão (por exemplo **Trocar credenciais** ou **Testar conexão**) para ir à tela da ação. A confirmação e o código da verificação em duas etapas ficam nessa tela.
- **Ver detalhes** abre a tela completa da integração. As abas de cima continuam: **Eventos recebidos**, **Banco Inter**, **Emissor fiscal** e as outras.
- No Banco Inter, um cartão vale para todas as contas 077 (por exemplo "2 contas · 1 vencendo"). Toque em **Ver contas** para ver a situação de cada conta.
- **Passos** mostra os passos da integração: os que o sistema confere aparecem marcados sozinhos; os de fora (pedir ao banco, falar com a contadora) aparecem como **Fora do sistema**.
- No Banco Inter, **Passos** é o checklist guiado de cada conta: quem edita as Configurações marca os passos de fora com **Marcar como feito** e a data ("Pedi ao Inter em…"), e pode **Desfazer**. Com o pedido anotado, aparece há quantos dias úteis o Inter está com ele (o banco informa até 30) e, com 15 dias úteis, o texto pronto para cobrar o gerente, com **Copiar texto**. O passo do pedido traz o que marcar e o que **não** marcar no Inter e o link do Internet Banking. Detalhes na ajuda do Banco Inter, em "Checklist na Central".
- No Emissor fiscal, **Passos** é o checklist guiado do fiscal: os passos de fora (certificado A1 comprado, respostas da contadora, dados da prefeitura e CNAE) também se marcam com **Marcar como feito** e a data, sem prazo de espera. O passo da contadora traz **Baixar para a contadora** e quantos campos faltam conferir; o da chave do Emissor diz quem faz (o suporte do BemAqui) e a situação; o da liberação mostra o pedido de liberação da emissão com valor fiscal. Detalhes na ajuda do Emissor fiscal, em "Checklist na Central".
- No Conecta e no WhatsApp, **Passos** é o checklist dos dois cartões: código de pareamento, conectar e autorizar (Conecta); Conecta autorizado a mandar WhatsApp, número ativado no Conecta e avisos ligados (WhatsApp). Todos se marcam sozinhos, sem anotação. O passo de autorizar mostra a situação da conexão: "Suspensa", com o motivo, ou "vence em N dias", a partir de 30 dias antes. Detalhes nas ajudas do Conecta e do WhatsApp, em "Checklist na Central".
- **Baixar roteiro**, no fim de cada checklist (Banco Inter, um por conta; Emissor fiscal; Conecta; WhatsApp), gera um PDF com os passos, o que marcar e o que **não** marcar, a situação de hoje de cada passo (com a data anotada) e a data e a hora em que foi gerado. Serve para mandar ao gerente do banco, à contadora ou ao financeiro: quem recebe abre o arquivo sem entrar no sistema. O PDF traz o nome da empresa e nunca traz chave, senha, client id, certificado, quem autorizou, telefone ou e-mail. No Banco Inter, o **apelido da conta** (o nome que ela tem em Financeiro → Contas) vai no arquivo e no nome do arquivo: se o apelido tiver algo que não deve sair da empresa, troque antes de baixar. Liberação recusada ou suspensa aparece só como "veja o motivo na Central": o motivo escrito pelo BemAqui não vai no arquivo. Baixa quem vê o cartão.
- Integração com cadeado é de um módulo que não está no plano: o cartão leva à tela "Funcionalidade não liberada nessa versão do sistema.".
- Integração parada (certificado do Inter vencendo, liberação recusada ou suspensa, Emissor em produção com Configurações → Fiscal em homologação, aviso de pagamento sem chegar, pedido ao Inter sem resposta depois de 30 dias úteis) entra também na **Minha pauta** do Proprietário.

## Situações
- **Crítico**: algo parou (certificado vencido, liberação recusada, teste recusado). Resolva primeiro.
- **Alerta**: vai parar ou não está completo (certificado vence em 30 dias ou menos, aviso de pagamento desligado, aviso sem chegar há 3 dias úteis com boleto emitido).
- **Informativo**: esperando alguém (o BemAqui conferir a liberação) ou em teste (Sandbox, homologação).
- **Funcionando**: tudo certo.
- **Não começou**: ainda não configurada.
- **Simulado**: empresa de teste. O banco e a nota são simulados, nada é real, e não há pedido de liberação.
- **Não foi possível carregar**: a situação dessa integração não chegou agora. Os outros cartões continuam valendo; tente de novo em instantes.

## Perguntas frequentes
**Quem vê a Central?** Quem vê as Configurações enxerga a situação de cada integração. Os botões de ação são só de quem pode editar as Configurações (o Proprietário), e o pedido de liberação é só do Proprietário.

**Por que uma integração não aparece?** Ela é de um módulo que a empresa não usa. Módulo fora do perfil da empresa não aparece; módulo do perfil que está fora do plano aparece com cadeado.

**O que é "aviso sem chegar"?** A conta do Inter está em Produção, com a cobrança real liberada e o aviso de pagamento ativo, houve boleto emitido nos últimos 3 dias úteis e nenhum aviso do Inter chegou nesse período. Abra a conta e confira o aviso de pagamento.

**Posso mandar o roteiro em PDF para o gerente do banco?** Pode. O arquivo é feito para isso: não tem nenhum segredo nem dado de contato, e quem recebe não precisa de login. Ele mostra a situação do momento em que foi gerado; para a situação nova, baixe de novo.

**A Central mostra senha, chave ou certificado?** Não. Ela mostra só a situação, datas e contagens. Client id, chave do Emissor, titular do certificado e endereço do aviso ficam só na tela de cada integração.
