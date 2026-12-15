---
titulo: Configurador de produto — Memorial de cálculo
rota: /app/configurador/memoriais/$id
aba:
padrao: true
modulo: configurator
---

## Para que serve
Mostra um memorial de cálculo inteiro: as respostas da obra, o produto, a especificação, as verificações e a lista de materiais. Aqui a Engenharia ajusta o que for preciso e **valida** o memorial.

## Como usar
- **Respostas**: o que foi informado. Medida marcada **Estimado** veio do valor inicial da pergunta, porque ninguém a informou. Para trocar uma resposta, use **Recalcular**.
- **Recalcular** roda o configurador de novo. Se o memorial tem ajustes manuais, o sistema avisa quantos serão descartados antes de seguir.
- **Por quê?** mostra de onde saiu cada valor, passo a passo (só para quem tem a ação "Ver" do configurador).
- **Ajustar** troca o item ou a quantidade de uma linha e pede o motivo. O que o configurador tinha calculado fica guardado ao lado ("Calculado 12 → Ajustado 14").
- **Incluir linha** acrescenta um item que as regras não trouxeram. **Excluir** tira uma linha da lista, também com motivo.
- **Definir produto** aparece quando o configurador não chegou a um produto. Escolha um produto acabado e informe o motivo.
- **Pedir validação** avisa no sino quem valida memoriais (quem tem a ação Aprovar do configurador) e põe o memorial na Minha pauta dele. Pedir de novo na mesma hora não repete o aviso. O aviso leva só o número, o configurador e o link. Se você recalcular ou cancelar o memorial depois, o pedido sai da fila. Depois de pedir, use **Voltar ao orçamento**. Quando o memorial é validado, você recebe o aviso "Memorial validado" (ou "validado com ajustes: atualize o item", quando a Engenharia mudou a lista ou definiu o produto), com os próximos passos **Atualizar o item** ou **Enviar o orçamento**.
- **Validar memorial** mostra antes o que muda: os ajustes, as medidas estimadas, os alertas, o seu registro profissional e a declaração. Pede o código do aplicativo autenticador (2FA). Depois de validado, o memorial não muda mais.
- **Revisar memorial** cria a próxima revisão (mesmo número), em sugestão, com as mesmas respostas. Quando ela for validada, a anterior passa a **Substituído**. Se a revisão for cancelada, dá para revisar de novo: a seguinte ganha o próximo número de revisão.
- Depois do contrato, mudar numa revisão a resposta de uma pergunta marcada **muda o que foi vendido** é só de quem aprova memoriais (o responsável técnico). A revisão fica com o chip **Muda o que foi vendido**; o contrato não muda sozinho, então combine com o comercial.
- **Revisar depois da visita técnica**: no Projeto 360, bloco **Especificação**, quem aprova memoriais cria a revisão seguinte do memorial do item, com as respostas copiadas. A revisão nova nasce em sugestão e a validada continua valendo até você validar a nova. Informe as medidas que ainda estão como **Estimado** com **Recalcular**.
- **O que mudou** mostra a revisão lado a lado com o memorial **vendido** (o do contrato) e com a revisão anterior: respostas, especificação e lista de materiais (linhas novas, removidas e com quantidade diferente). Quando o configurador ganhou regras novas, aparece **Regras do configurador: rev. N → rev. M** e a tela diz se a diferença vem das respostas, das regras ou das duas. A comparação não mostra custo.
- Se a revisão **muda o que foi vendido**, aparece **Esta mudança altera o que foi vendido** com a pergunta, o valor vendido e o valor novo. Você pode validar mesmo assim, marcando **Sei que esta mudança pede aditivo**. **Criar aditivo** abre o rascunho do aditivo com as mudanças descritas; o valor e o prazo você informa, e o aditivo é aprovado à parte. O sistema nunca cria nem aprova aditivo sozinho e o contrato não muda.
- Memorial validado de item de projeto mostra o atalho para a BOM da OS do item: **Criar a BOM da OS …** quando ela ainda não tem BOM, ou **BOM da OS …** quando já tem (só para quem vê a Engenharia).
- **Cancelar** encerra um memorial em sugestão que não vai ser usado. Pede o motivo.

## Exemplo: revisão depois da visita técnica
O contrato vendeu um portão de 2500 mm. Na visita técnica, o vão mediu 2700 mm.

```
CFG-2026-0001
├── rev. 0  Validado   largura 2500 mm   (o que foi vendido; está no contrato)
└── rev. 1  Sugestão   largura 2700 mm   (Revisar depois da visita técnica → Recalcular)
    ├── O que mudou: Largura do vão 2500 → 2700 mm; DOB-001 4 → 6
    ├── "Esta mudança altera o que foi vendido"  → link Criar aditivo
    └── [x] Sei que esta mudança pede aditivo → Validar memorial
```

```
Dia 1  Visita técnica mede 2700 mm
Dia 1  Engenharia revisa e valida a rev. 1      → Projeto 360: "Aditivo pendente" (contrato intocado)
Dia 1  Aba BOM da OS: "Há uma revisão mais nova do memorial" → Atualizar o rascunho
Dia 2  Comercial cria o aditivo pelo contrato    → o valor e o prazo só mudam aqui
```

## Perguntas frequentes
**Por que o botão Validar não deixa seguir?** Ainda há pendência: produto não definido, linha "Fora das regras" ou "Valor não cadastrado", verificação que bloqueia ou regras desatualizadas. O sistema leva você ao primeiro problema.

**Por que aparece "avise a Engenharia" na pendência?** Quem não tem a ação "Ver" do configurador vê a pendência sem o detalhe da regra (cálculos, constantes técnicas e tabelas ficam com a Engenharia). Peça a validação: a Engenharia vê o motivo completo e o **Por quê?**.

**O que é "Regras desatualizadas"?** O configurador ganhou uma revisão nova depois deste cálculo. Use Recalcular para refazer com as regras vigentes.

**De onde vem o registro profissional?** Do cadastro do usuário, em Acessos → Usuários. Se estiver vazio, o memorial é validado sem registro, e o aviso aparece na confirmação.

**O memorial substitui o projeto?** Não. Ele não substitui o projeto técnico nem a ART.
