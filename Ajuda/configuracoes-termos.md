---
titulo: Configurações — Termos e condições
rota: /app/configuracoes/termos
aba: termos
padrao: true
modulo: settings
---

## Para que serve
Guarda os textos de termos e condições que você usa nos documentos: os **termos do orçamento** (saem no PDF do orçamento) e as **cláusulas do contrato** (ficam no contrato aprovado). Escreva uma vez e o texto vem pronto em cada documento, com os dados do cliente entrando sozinhos.

Sem nenhum modelo, os orçamentos e contratos saem como sempre saíram, sem termos.

## Como usar
- Clique em **Novo modelo**, escolha o tipo de documento (Orçamento ou Contrato), dê um nome e escreva o texto. O perfil de negócio é opcional: deixe em **Todos os perfis** se o texto serve para tudo.
- Marque **Padrão** para os novos documentos daquele tipo nascerem com este texto. Cada tipo tem um padrão só; **Tornar padrão** troca o padrão.
- **Ver sugestões** mostra textos prontos para o perfil da sua empresa (fabricação, instalação e garantia; adesão, assinatura, SLA e LGPD). Eles vêm marcados **A revisar pelo jurídico**: confira com o seu advogado antes de usar. **Usar esta sugestão** abre um modelo novo preenchido; nada é gravado até você salvar.
- **Excluir** tira o modelo da lista. Documentos que já usaram o modelo guardam a própria cópia e não mudam.

### Editor
- **Título** e **Cláusula**: a cláusula vira um título numerado sozinho (1., 2., 3.).
- **Negrito**, **Lista** e **Lista numerada** formatam o trecho selecionado.
- **Campos automáticos**: clique num campo para colocá-lo no texto. No documento, ele vira o dado real: `{cliente}` (razão social), `{cnpj}`, `{empresa}`, `{valor}`, `{marcos}`, `{mensalidade}`, `{fidelidade}`, `{validade}` e `{prazo_entrega}`.
- A **prévia** ao lado (embaixo no celular) mostra o texto pronto com dados de exemplo.

## Regras
- O texto não aceita HTML nem caracteres invisíveis, e vai até 20.000 caracteres. Campo fora da lista é recusado com a linha do problema.
- Mudar um modelo não muda os documentos que já o usaram: cada documento guarda a própria cópia.
- Criar, editar, tornar padrão e excluir pedem a permissão **Configurações: editar**.

## Perguntas frequentes
**Sem modelo, o que acontece?** Nada muda: orçamentos e contratos saem sem a seção de termos, como antes.

**Mudei o modelo. Os orçamentos antigos mudam?** Não. Cada documento guardou a própria cópia do texto; só os novos usam o texto novo.

**Posso usar HTML ou colar texto do Word?** Pode colar o texto, mas a formatação vem dos botões do editor. HTML é recusado.

**Por que a sugestão diz "A revisar pelo jurídico"?** Porque é um texto de partida. Confira com o seu advogado antes de usar com clientes.
