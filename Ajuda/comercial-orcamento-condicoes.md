---
titulo: Orçamento — condições
rota: /app/orcamentos/$id
aba: condicoes
padrao: false
modulo: quotes
---

## Para que serve
Definir como o cliente vai pagar, em marcos, e até quando o preço vale.

## Como usar
- Adicione um marco por parcela: descrição, percentual e gatilho. O valor aparece ao lado, calculado sobre o preço total.
- No gatilho **Data**, informe o dia. No gatilho **Evento**, escolha o evento (assinatura, fabricação concluída, entrega ou aceite técnico) e o prazo em dias depois dele.
- A soma aparece no fim. Use **Dividir igualmente** ou **Ajustar o último** para fechar 100%.
- **Preencher pela condição de pagamento** troca os marcos pelas parcelas da condição escolhida (a do cliente vem sugerida).
- Ajuste a **validade** e clique em **Salvar condições**.

## Orçamento de serviço
- Orçamento só com itens de serviço vira projeto de serviço na aprovação (quando a empresa tem o perfil Serviços).
- Nele, o gatilho **Fabricação concluída** não é oferecido e o **aceite técnico** aparece como **Aceite do cliente**. O PDF do orçamento usa os mesmos nomes.
- Se um marco ainda estiver com fabricação concluída, a aprovação recusa e **Abrir as condições** traz você direto para cá, com o marco em destaque. Troque o gatilho para entrega, aceite do cliente ou data.

## Marco por etapa
- No orçamento de serviço, o gatilho **Ao concluir a etapa…** amarra a parcela a uma etapa de **Execução** do modelo de etapas que a aprovação vai usar (o sugerido pelo item, pelo segmento ou o padrão da empresa). Escolha a etapa no campo ao lado do evento.
- A parcela nasce **prevista** e é liberada para cobrança sozinha quando a etapa é concluída no projeto, com o vencimento na data da conclusão mais o prazo do marco. O financeiro não precisa lembrar de liberar nada.
- Entrega e aceite do cliente têm gatilhos próprios e não aparecem na lista de etapas. Na fabricação, o gatilho por etapa não existe.
- Se o modelo mudar antes da aprovação e a etapa sumir, a aprovação recusa e traz você para cá para trocar a etapa.

## Como será executado
- Acima dos marcos, o bloco mostra o **tipo** do projeto, calculado pelos itens: só itens de serviço viram projeto de serviço. O tipo não é editável; quando um item muda, ele muda sozinho e o bloco avisa: "O tipo mudou para … porque …".
- No serviço, aparece o **modelo de etapas** que a aprovação vai copiar para o projeto: o ligado ao item principal, senão o padrão do segmento, senão o padrão da empresa. As etapas mostram a letra, as **horas por unidade** e o cargo.
- **Trocar modelo** usa outro modelo. Quando você amarra um marco a uma etapa (ou preenche a mão de obra), o modelo fica gravado no orçamento; se depois os itens sugerirem outro, o bloco avisa e oferece **Usar o sugerido**, sem trocar sozinho.
- Se algum marco "ao concluir a etapa" aponta para uma letra que o modelo novo não tem, o diálogo lista cada marco e pede uma escolha: outra etapa do modelo novo, entrega, aceite do cliente, data ou remover. Nada é trocado sem a sua escolha, e ela fica no histórico do orçamento.
- Plano de assinatura que começa numa etapa que some trava a troca: mude antes o início do plano no item.
- Sem modelo, o bloco diz "Nenhum modelo de etapas. Os marcos usam entrega e aceite." e oferece **Criar modelo** para quem edita projetos.
- Se o modelo for alterado depois da escolha e uma etapa usada nos marcos sumir, a aprovação recusa e traz você para cá. Use **Revisar os marcos** e escolha o que fazer com cada um.

## Preencher marcos
- **Preencher marcos pelo modelo** mostra os marcos sugeridos do modelo ao lado dos atuais. Só troca depois da confirmação **Substituir … marcos**, com o número dos atuais. A soma dos sugeridos é 100%.
- Os marcos vão para o editor; confira e clique em **Salvar condições** para gravar.

## Preencher mão de obra
- Para quem vê custo, **Preencher mão de obra pelas etapas** cria, no item de serviço, uma linha de mão de obra por etapa, com o cargo da etapa, as horas por unidade e o custo-hora de hoje do cargo. A quantidade do item multiplica, como toda a composição.
- Se o item já tem mão de obra, o sistema pergunta "Substituir a mão de obra deste item?" antes de trocar. As outras linhas (material, instalação) ficam.
- O botão fica desabilitado quando uma etapa não tem cargo ("Defina no modelo") ou o cargo não tem custo-hora, com o link para o modelo ou para os cargos.
- O orçado usa o custo-hora de hoje. O realizado usa o custo do dia em que as horas forem lançadas.

## Perguntas frequentes
**Posso salvar sem fechar 100%?** Pode, como rascunho. Para aprovar o orçamento, a soma precisa ser 100%.

**Se o preço mudar, os marcos mudam?** Os valores sim, os percentuais não.

**O orçamento venceu. E agora?** Ajuste a validade antes de enviar.
