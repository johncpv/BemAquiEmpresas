---
titulo: Configurador de produto — Fórmula livre
rota: /app/configurador/modelos/$id
aba: formula-livre
padrao: false
modulo: configurator
---

## Para que serve
Escrever a expressão à mão quando nenhuma regra pronta cobre o caso. É o modo avançado: o erro aparece abaixo do campo com a posição, por exemplo "coluna 14: o nome `largra` não existe".

## Como usar
- O campo sugere enquanto você digita: chaves de perguntas, constantes e cálculos (com o rótulo, o tipo e a unidade) e as funções. Use as setas para escolher, **Enter** para aceitar e **Esc** para fechar. **Tab** segue para o próximo campo sem aceitar nada.
- Com o cursor dentro de uma função, o campo mostra a assinatura, o que ela faz e um exemplo.
- Debaixo do campo aparece o que a fórmula resulta ("Resulta em número, em m") ou o erro com a coluna; o trecho com problema fica sublinhado.
- **Trocar para fórmula livre** abre o campo já com a fórmula que a regra pronta gerava. **Voltar para a regra pronta** só aparece enquanto o texto não foi alterado.
- Escolha o tipo **Fórmula livre** em qualquer bloco. Aqui aparecem as **chaves** (os nomes curtos das perguntas, constantes técnicas e cálculos).
- Separe os argumentos com `;`. Texto vai entre aspas. Número usa vírgula ou ponto.
- Ao salvar, a regra nova com erro é recusada. Uma regra que já estava gravada e quebrou porque outra parte mudou fica **Com erro** sem travar o salvar, mas bloqueia a liberação.

## Funções
- `SE(condição; então; senão)`: escolhe um ramo; os dois têm o mesmo tipo.
- `E(...)`, `OU(...)`, `NAO(x)`: lógicas.
- `ARREDONDAR(x; casas)`, `ARREDONDAR_PARA_CIMA(x; casas)`, `ARREDONDAR_PARA_BAIXO(x; casas)`: casas de 0 a 6.
- `MINIMO(...)`, `MAXIMO(...)`, `ABS(x)`.
- `INFORMADO(pergunta)` e `PADRAO(pergunta; sugestão)`: para pergunta opcional.
- `BUSCAR(tabela; coluna; chave1; ...)` e `BUSCAR_FAIXA(tabela; coluna; valor)`: leem as tabelas técnicas.
- `ITEM("código")`: um item do Estoque. `CONSULTAR("motivo")`: manda o caso para a Engenharia.

## Estados do resultado
- **Fora das regras** (Consultar): nenhuma linha da tabela serve ou a regra mandou consultar; a Engenharia decide.
- **Valor não cadastrado** (A definir): a constante técnica ou a célula da tabela está vazia.

## Exemplo: erro na posição
Na regra de material das dobradiças, alguém digita `dobradicas * * 2` (um asterisco a mais).

```
Fórmula:  dobradicas * * 2
                       ^ coluna 14, sublinhado
Abaixo do campo: "Coluna 14: Era esperado um número, texto, nome, função ou parêntese."
Corrigido para:  dobradicas * 2   →   "Resulta em número"
```

## Perguntas frequentes
**Quando usar fórmula livre?** Só quando as regras prontas não bastam. Regra pronta é mais fácil de ler e de conferir.
