---
titulo: Configurador de produto — Revisões
rota: /app/configurador/modelos/$id
aba: revisoes
padrao: false
modulo: configurator
---

## Para que serve
Ver o que mudou entre duas revisões do modelo antes de liberar ou de trocar a revisão em uso.

## Como usar
- Escolha duas revisões e use **Comparar**. O menu do modelo também tem **Comparar com a anterior**.
- O resultado vem em seções (perguntas, constantes, cálculos, regras de material, verificações, tabelas), cada mudança numa frase: o que **entrou**, o que **saiu** e o que **mudou**.
- Ao liberar, o resumo traz as mudanças desde a revisão liberada e **Ver tudo** abre esta comparação.
- Se nada mudou, a tela diz "Nada mudou entre as duas revisões".

## Renomear uma chave
No rascunho da primeira revisão a chave de um valor pode ser trocada. As fórmulas livres que usavam a chave antiga são mostradas, antes e depois, para você confirmar; ao salvar elas são reescritas. As regras prontas apontam pelo id e não precisam mudar.

As respostas dos casos de teste acompanham a chave nova da pergunta. Troque uma chave por vez: trocar duas chaves entre si (ou passar a chave de um valor para outro na mesma gravação) é recusado; salve uma troca e depois a outra.

## Exemplo: o que mudou da revisão 0 para a 1
A revisão 0 do "Portão sob medida" está liberada. No rascunho (revisão 1), a quantidade de dobradiças passou de `dobradicas * 2` para `dobradicas * 3`.

```
Revisões
├── rev. 0  Liberada   (03/12, Ana Souza)
└── rev. 1  Rascunho
    └── Comparar com a anterior
        └── Regras de material: 1 muda.
            └── DOB-001 · Dobradiça reforçada: quantidade "dobradicas * 2" → "dobradicas * 3"   [Mudou]
                Próximo passo: Simular → Liberar revisão
```

## Perguntas frequentes
**Posso comparar com uma revisão descartada?** Não: só as que existem no modelo.
