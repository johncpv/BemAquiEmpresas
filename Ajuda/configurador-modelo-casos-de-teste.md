---
titulo: Configurador de produto — Casos de teste
rota: /app/configurador/modelos/$id
aba: casos-de-teste
padrao: false
modulo: configurator
---

## Para que serve
Conferir, antes de liberar uma revisão, que as regras continuam dando o resultado que você sabe que está certo para as obras de referência. Um **caso de teste** é um cenário do Simular com o **resultado esperado** completo e conferido por uma pessoa: o produto, as linhas de material (item e quantidade) e as pendências.

## Como usar
- No **Simular**, abra um cenário e use **Promover a caso de teste**. O sistema calcula o cenário, mostra o resultado ao lado da lista que você colou (se houver) e pede **Conferi esta lista**. Se a lista colada for diferente do calculado, você escolhe qual vale como esperado: **a lista que colei** ou **o resultado calculado agora**.
- **Rodar casos de teste** confere todos de uma vez e mostra **Passou** ou **Falhou**. No que falhou, a diferença aparece linha a linha, com a situação em texto: Igual, Quantidade diferente, Falta no calculado, Sobra no calculado ou Pendência diferente.
- A quantidade é comparada com **4 casas decimais**. Perda %, grupo e explicação não entram na comparação.
- Uma pendência esperada (por exemplo, "Fora das regras" acima do limite de uma tabela) faz parte do resultado: o caso passa quando a pendência aparece na mesma linha e com o mesmo tipo.
- **Gravar o resultado atual como esperado** mostra antes a diferença entre o esperado guardado e o calculado agora, e só troca depois de você confirmar. A troca fica no histórico de alterações. Só quem aprova o configurador (ação Aprovar) vê esta ação e **Voltar a cenário**: quem muda a regra não troca sozinho o que a conferência espera.
- **Voltar a cenário** tira o caso da trava da liberação e mantém as respostas e a lista colada.
- Se uma pergunta foi removida ou mudou de tipo depois de o caso ser criado, ele falha com "As respostas deste caso não servem mais para as perguntas atuais" e aponta a pergunta.

## Liberação
A revisão só é liberada com **ao menos um caso de teste** e **todos passando**. O sistema roda os casos de novo na hora de liberar; o resultado mostrado na tela não é aceito como prova. A liberação continua pedindo o código de verificação em duas etapas. Revisão liberada antes desta regra continua valendo; a exigência vale a partir da próxima liberação.

## Conferência na atualização do sistema
Quando o sistema é atualizado e o cálculo muda, os casos de teste das revisões liberadas são conferidos em segundo plano. Se algum falhar, quem aprova recebe um aviso e o relatório aparece no editor, com **Rodar de novo**. Os memoriais já gravados não são recalculados e nada é alterado na revisão.

## Exemplo: do cenário à liberação
O configurador "Portão sob medida" tem o cenário **Obra de 2,5 m** (largura 2500 mm, galvanizado). A planilha de referência diz: 4 dobradiças DOB-001.

```
Simular
└── Cenário "Obra de 2,5 m"
    └── Promover a caso de teste
        ├── Calculado agora:  DOB-001 = 4      Esperado colado: DOB-001 = 4   → Igual
        ├── [x] Conferi esta lista
        └── Promover  →  Caso de teste (trava a liberação)
```

Alguém muda a quantidade da regra de material para `dobradicas * 3` e salva. O caso passa a falhar e a liberação é recusada:

```
09:00  Promove "Obra de 2,5 m"            → 1 de 1 caso passou · pode liberar a revisão
10:15  Muda a regra (dobradicas * 3)      → 0 de 1 caso passou · DOB-001: Quantidade diferente (+2)
10:20  Liberar revisão + código 2FA       → recusada: "1 caso de teste está falhando…"
10:30  Corrige a regra e salva            → 1 de 1 caso passou
10:31  Liberar revisão                    → Revisão liberada
```

## Perguntas frequentes
**Qual a diferença entre cenário e caso de teste?** O cenário só guarda respostas (e, se quiser, uma lista esperada) para repetir a conferência. O caso de teste tem o resultado esperado completo, conferido por você, e trava a liberação.

**Posso liberar sem caso de teste?** Não. Promova ao menos um cenário de uma obra de referência.

**Casos e resultados mostram custo?** Não. Só item, quantidade e pendência.
