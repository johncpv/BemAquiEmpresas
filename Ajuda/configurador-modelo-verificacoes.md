---
titulo: Configurador de produto — Verificações
rota: /app/configurador/modelos/$id
aba: verificacoes
padrao: false
modulo: configurator
---

## Para que serve
Barrar ou avisar quando a combinação de respostas não faz sentido, antes de calcular os materiais.

## Como usar
- **Nova verificação**: escolha o tipo, escreva a **condição que precisa ser verdadeira** e a **mensagem** que a pessoa vai ler. A mensagem pode citar um valor com `{chave}`, por exemplo "A largura {largura} passa do limite."
- **Quando falhar**: **Não pode seguir** bloqueia a obra; **Só avisa** deixa seguir mostrando a mensagem.
- Tipos prontos: **A é pelo menos N vezes B**, **Valor dentro da faixa**, **Combinação não permitida** e **Fórmula livre** (a condição lógica escrita à mão).
- A lista mostra a frase e a mensagem de cada verificação, e dá para reordenar.

## Perguntas frequentes
**Qual a diferença entre bloquear e avisar?** Quem bloqueia impede o orçamento de seguir; quem só avisa mostra a mensagem e deixa a pessoa decidir.
