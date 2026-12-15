---
titulo: Canais de venda nas integrações
rota: /app/configuracoes/integracoes/canais
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Resume, dentro de Integrações, as contas de canais de venda da empresa. É só um cartão de entrada: o trabalho de verdade fica no módulo Canais de venda.

## Como usar
- O cartão mostra cada conta com a situação (ícone e texto).
- **Abrir Canais de venda** leva à lista de contas, onde ficam os parâmetros, o histórico e as ações.
- Os dados do aplicativo do sistema nos canais não aparecem aqui: são da plataforma.
- **Prazo para eliminar os dados do comprador (dias):** um prazo só para a empresa, de 30 a 365 dias (padrão 90). Ele conta a partir do cancelamento, da entrega ou da devolução lidos do canal. O cartão mostra o efeito, por exemplo: "Pedidos cancelados sem nota perdem os dados do comprador 90 dias depois". Com nota autorizada, sai só o endereço de entrega (nome, documento e endereço fiscal seguem a guarda fiscal de 5 anos do fim do ano da nota). Pedido enviado e nunca entregue conta como encerrado 90 dias depois do envio; pedido parado, 180 dias depois do último movimento. Mudar o prazo fica no histórico. Precisa da ação de editar Canais de venda.
- Depois de salvar, o próximo passo é **Ver quem tem acesso ao dado do comprador** (Usuários e acessos → Grupos) e, na primeira vez, **Criar o grupo Expedição**, que já vem com ver os canais, imprimir a etiqueta e corrigir o endereço de entrega, sem ver o documento do comprador.
- A eliminação roda uma vez por dia, mesmo com a conta desconectada ou o módulo desligado: ela só apaga e nunca chama o canal. Se falhar num pedido, tenta de novo no dia seguinte e avisa na Saúde da integração.

## Passos na Central
- Conta de vendedor do canal conectada e autorizada em Canais de venda → Contas.

## Perguntas frequentes
**Por que esta opção não aparece?** Ela só existe quando o módulo Canais de venda foi liberado para a sua empresa.

**Por que não existe prazo por conta?** O prazo é da empresa, não do canal: o mesmo comprador pode comprar por contas diferentes, e a regra de guarda é uma só.

**O prazo recusou o valor.** Informe de 30 a 365 dias.

**Não há nenhuma conta.** Ainda não há conta conectada. Quando houver, ela aparece aqui.
