# Canais de venda: liberar um vendedor preso no índice

Procedimento do suporte para o "Liberar vendedor" da plataforma (MKT-00b1 CA 19, revisão S-5). O índice `catalog.marketplace_seller_index` garante que uma conta de vendedor de um canal fique em **uma empresa só**. Liberar tira essa garantia por um momento: faça só depois de conferir.

## Quando usar
- A empresa antiga **não usa mais o sistema** (cancelada ou suspensa) e o titular da conta quer conectá-la em outra empresa.
- A conexão **falhou no meio** e a compensação não soltou a reserva: o vendedor aparece no índice, mas a empresa não tem a conta (ou a conta está "Desconectada").
- **Nunca** para "trocar de empresa" a pedido de alguém que não é o titular. Na dúvida, não libere.

## Como conferir que o pedido é legítimo
1. O pedido chega pelo canal oficial de suporte, de um Proprietário da empresa **nova**.
2. Peça a prova de titularidade **no próprio canal**: um print da tela de dados da conta de vendedor com o identificador do vendedor, feito pelo usuário principal, e confira com o vendedor informado.
3. Na plataforma, procure o canal e o vendedor e veja a **empresa atual**. Se a empresa atual está ativa, fale com um Proprietário **dela** antes (e-mail cadastrado no sistema, não o que veio no pedido). Sem a concordância dela, só libere com a empresa cancelada ou com a decisão registrada do responsável pela plataforma.
4. Escreva no motivo quem pediu, o número do chamado e a prova conferida (10 a 300 caracteres). O motivo fica só na auditoria da plataforma.

## Como liberar
1. Plataforma → **Canais de venda** → **Liberar vendedor**.
2. Informe o canal e o vendedor, clique **Procurar** e confira canal, vendedor e empresa atual.
3. Preencha o motivo, o **código do 2FA** e clique **Liberar vendedor**.
4. O sistema: solta a entrada do índice; na empresa antiga, leva a conta a "Desconectada" com o motivo "Liberada pela plataforma do BemAqui.", apaga a permissão guardada e avisa os Proprietários por e-mail. Se o banco da empresa antiga estiver fora do ar, a tela diz que a desconexão termina em instantes: um job repete a operação (idempotente) um minuto depois.
5. Avise o pedido que ele já pode **Conectar conta** na empresa nova.

## Como conferir depois
- A auditoria da plataforma tem a ação `MarketplaceSellerReleased`, com o canal, o vendedor, a empresa antiga e o motivo.
- Na empresa antiga, a conta aparece como "Desconectada" e o histórico da conta mostra a mudança.
- Na empresa nova, a conexão conclui e cria a reserva nova no índice.
