# MKT-01f — Nota fiscal enviada ao Mercado Livre

| Campo | Valor |
|---|---|
| ID | MKT-01f |
| Título | O conector do Mercado Livre entrega ao canal o XML da nota do pedido (a emitida pelo sistema ou a que o lojista enviou), no recurso de dados fiscais do envio, diz quando o canal aceitou e traduz cada resposta para os desfechos neutros da base (aceita, aguardando, tentar depois, não é mais necessária, recusada) |
| Tamanho | P |
| Status | Done (14/12/2026; entrega ao canal desligada por padrão até a MKT-000b) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §4 (A-3, A-13), §5 (U-7, U-8), §6 e §8 (item 5) · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §6 e §8.2 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §5.1 (`SendInvoiceAsync`, erros neutros) e §8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §10 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (linha "Nota") e §6 · [cadastro do Mercado Livre](../integracoes/cadastros/01-mercado-livre.md) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §9 · [MKT-00p](MKT-00p-nota-do-pedido-do-canal.md) |
| Dependências | MKT-000 (documentação oficial lida e respostas gravadas) · MKT-00p (fila `SendInvoice`, contrato do XML, XML do lojista) · MKT-01e (pedido e envio do Mercado Livre no espelho) · MKT-01a (conector e autenticador) · MKT-00a (varredura "módulo desligado, nada muda") |
| Bloqueia | MKT-01g (a etiqueta só sai com a nota aceita), MKT-01z |
| Repositórios | ERP |
| Ordem / Marco | Entrega M4 — Nota e envio |

> **Texto de tela.** O nome do canal na tela vem do nome de exibição que o conector declara; nenhum texto fixo de canal no núcleo. A base já diz "Aguardando o canal aceitar a nota" e "Nota aceita pelo canal" (MKT-00p); aqui só mudam os motivos de falha. Conta com o acesso vencido aparece como **"Acesso vencido"**, com a ação "Reautorizar" (revisão §6).

## User story
Como **auxiliar que despacha pedidos do Mercado Livre**, quero **que a nota do pedido chegue sozinha ao Mercado Livre e que eu veja quando ele aceitou**, para **a etiqueta ficar disponível sem eu subir arquivo nenhum**.

## Contexto (conferido no código em 03/12/2026)
- **Não há conector nem módulo de canais no código:** `src/Modules/` não tem `Marketplaces`. O contrato `IMarketplaceConnector`, a fila `sync_requests` e o conector de teste chegam nas MKT-00a e 00d1; a implementação do Mercado Livre nasce na MKT-01a, em `Marketplaces.Infrastructure/Connectors/MercadoLivre/`.
- **O precedente de cliente HTTP de terceiro** é o adaptador do EmissorFiscal, com porta de ritmo própria (`Fiscal.Infrastructure/Emissor/EmissorFiscalHttpEmitter.cs` e `EmissorFiscalRateGate.cs`) e tipos do BemAqui na borda, nunca os DTOs do terceiro (`IFiscalEmitter.cs:6-11`). O conector segue o mesmo padrão: traduz e não decide. A chamada leva o **autenticador** da conta, e não o token cru (A-3).
- **O XML autorizado é do Fiscal** (anexo da nota, com hash: `Fiscal.Domain/OutgoingInvoice.cs:228-230`) e só chega ao módulo pelo contrato da MKT-00p (`AuthorizedXmlAsync`); o XML que o lojista envia (U-8) chega já conferido pela base. Nos dois casos o conector o recebe em memória.
- **O que se sabia do canal veio de trecho de busca** (benchmark §4): o XML é enviado no recurso do envio, com o envio aguardando a nota. O prazo, a consequência de não enviar e a regra oficial de nota para despachar ficaram sem fonte (benchmark §6). **A MKT-000 lê a documentação oficial, com login, e grava as respostas reais, sem dado pessoal**: é a base desta história.
- **Limite de homologação** (revisão §8 item 5): o usuário de teste do canal roda em produção, e nota de homologação não sai do ambiente fiscal de teste (MKT-00p CA 15). Não há como provar "nota aceita pelo canal" de ponta a ponta antes da implantação.

## Glossário
- **Envio:** o recurso de entrega do pedido no canal (`channel_shipments`).
- **Aguardando nota:** a situação do envio em que o canal espera o XML (`InvoicePending` no espelho).
- **Desfecho neutro:** o que o conector devolve à base: sucesso (aceita ou aguardando), `Transient`, `RateLimited`, `Unauthorized`, `NotFound`, `Conflict(code)` ou `Rejected(code, safeMessage)`.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplace_mercadolivre` (com ou sem `marketplaces`), **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: uma nota de pedido autorizada não gera chamada alguma ao canal, a conta fica somente leitura como a base define, e notas, títulos, conciliação e DRE dão o mesmo resultado (teste: caso acrescentado à varredura da MKT-00a, contando chamadas no cliente HTTP falso; A-13).

### Entregar o XML
2. **Dado** um `SendInvoice` de um pedido do Mercado Livre com envio em "aguardando nota", **quando** o conector é chamado, **então** envia o XML ao recurso de dados fiscais **do envio daquele pedido** e devolve sucesso com a situação que o canal respondeu: **aceita** ou **aguardando**; a base mostra "Nota aceita pelo canal" ou "Aguardando o canal aceitar a nota" (teste: integração com a resposta gravada na MKT-000).
3. **Dado** um pedido em "Aguardando o canal aceitar a nota", **quando** chega o aviso do envio ou a varredura relê o envio, **então** o conector traduz a situação fiscal do envio para aceita, ainda aguardando ou recusada; a base só passa o pedido a "Imprimir etiqueta" com **aceita**; sem resposta depois do prazo da configuração, abre o alerta "O canal ainda não aceitou a nota", sem reenviar sozinho (teste: integração dos três casos).
4. **Dado** o envio ainda não pronto para receber a nota (pagamento ou envio em preparação no canal), **quando** o conector é chamado, **então** devolve `Transient` com o código "envio ainda não aceita nota" e a fila tenta de novo com a espera da configuração, sem contar como falha na Saúde; **dado** a resposta "já existe nota para este envio", devolve sucesso (repetir o envio não é erro) (teste: integração dos dois casos).
5. **Dado** o envio já despachado, entregue ou cancelado no canal, **quando** o conector é chamado, **então** devolve `Conflict` com o código neutro "nota não é mais necessária" e a base grava `NotRequired` (teste: integração dos três casos).
6. **Dado** o canal recusando o XML (arquivo inválido, emitente diferente do vendedor, valor ou destinatário divergente), **quando** responde, **então** o conector devolve `Rejected` com código e **mensagem segura** em português, escolhida de uma tabela fixa por código do canal; código desconhecido vira "O canal recusou a nota" e o código vai para a Saúde; o pedido fica com "Falhou o envio ao canal" e "Reenviar nota" (teste: integração com uma resposta por código mapeado e uma desconhecida).
7. **Dado** `401`, `429` ou `5xx` do canal, **quando** acontecem, **então** o conector devolve `Unauthorized` (a base trata a conta, sem confundir erro do aplicativo com erro da conta, S-1), `RateLimited` com o escopo (conta ou aplicativo) e o tempo que o canal pede, ou `Transient` (teste: integração).
8. **Dado** um pedido de carrinho (vários pedidos, um envio), **quando** a nota é enviada, **então** vai **uma** nota para o envio do carrinho; pedido com mais de um envio **não é enviado**: vira a pendência "Pedido com mais de um envio: envie a nota no Mercado Livre (abre em outra aba)", com "Já fiz"; pedido atendido pelo centro do canal (Full): o conector declara que não se aplica e nada sai (D-15) (teste: integração dos três casos).
9. **Dado** o XML que o lojista enviou porque o sistema não emite com DIFAL (MKT-00p, U-8), **quando** a base o encaminha, **então** o conector o entrega pelo **mesmo** caminho e devolve os mesmos desfechos; ele não distingue a origem do XML, não o altera e não o confere de novo (a conferência é da base) (teste: integração com um XML de fora montado).

### Segurança e configuração
10. **[Segurança]** **Dado** qualquer chamada desta história, **quando** é feita, **então** usa o cliente HTTP do conector com a lista fixa de hosts do canal, sem seguir redirecionamento, com tempo limite e tamanho máximo de corpo configurados; o XML, a credencial que o autenticador aplica e o corpo bruto da resposta **não vão para log**, `health_events`, auditoria nem mensagem de erro; a `safeMessage` nunca contém nome, documento ou endereço do comprador, mesmo que a resposta do canal os repita (teste: integração com canário no XML e na resposta).
11. **[Segurança]** **Dado** "Reenviar nota" e o próprio `SendInvoice`, **quando** rodam, **então** o id do envio usado é o do espelho do pedido da conta dona (relido do canal com o acesso daquela conta), nunca um id vindo da requisição ou do corpo de um aviso; pedido de outra conta ou inexistente responde 404; a resposta do canal é tratada como não confiável: só o código de situação e um código de erro curto são lidos, com tamanho limitado (teste: integração de IDOR e com resposta malformada ou gigante).
12. **Dado** os números e caminhos do Mercado Livre usados aqui (caminho do recurso fiscal do envio, situações que aceitam nota, tamanho máximo do XML, tentativas, espera e prazo do alerta), **quando** o conector é configurado, **então** todos vêm de `Limits` e de `connector_limits`, com o valor conferido na MKT-000 e a página consultada; o que ficou sem fonte leva a marca **"a confirmar na documentação oficial"**; nenhum deles é constante do núcleo (teste: varredura que reprova nome de canal fora da pasta do conector e do `ModuleCatalog`).

### Testes, limite de homologação, tela e ajuda
13. **Dado** os testes desta história, **então** são testes de contrato sobre as **respostas reais gravadas na MKT-000, sem dado pessoal**, completadas por respostas montadas onde não houve gravação; nenhuma credencial nem dado de lojista ou comprador entra em código, seed ou teste; e o **limite de homologação fica registrado** na ajuda técnica e no roteiro da MKT-01z: "nota aceita pelo canal" é provada aqui por resposta gravada e, de ponta a ponta, só pela **primeira nota real acompanhada na implantação**; nenhuma marca de "conta de teste" afrouxa a regra de não enviar nota de homologação (teste: revisão; varredura de padrões de CPF, CNPJ real e token no diretório de testes).
14. **Dado** a aba Nota do pedido, a lista de pedidos e a Saúde da integração, **quando** o envio falha ou demora, **então** mostram o motivo em texto fixo e a ação ("Reenviar nota", "Reautorizar", "Enviar a nota no Mercado Livre (abre em outra aba)" e depois "Já fiz"); estados de carregando e erro como na base; a 400 px o motivo cabe no cartão; `Ajuda/canais-pedido.md` ganha a seção "Quando a nota não chega ao canal" no mesmo commit; depois de "Nota aceita pelo canal", o próximo passo oferecido é "Imprimir etiqueta" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O conector traduz e não decide:** não lê token, não grava tabela, não escolhe a nota. A base decide qual nota vai (MKT-00p CAs 15 e 19) e o que fazer com cada desfecho.
- **Só nota autorizada de produção** chega aqui, emitida pelo sistema ou enviada pelo lojista e conferida; a de homologação é barrada na base.
- **A chamada é idempotente para o ERP:** "já existe" é sucesso.
- **"Enviada" não é "aceita":** a etiqueta só é liberada com a nota aceita pelo canal.
- **Nenhum job novo:** a história usa o `SendInvoice` e a releitura do envio, que já rodam com `tenantId`.
- **Sem migration.** Se algum campo novo for necessário, entra em `connector_settings` (jsonb), que é aditivo.

## O que muda
- **Conector do Mercado Livre:** implementação de `SendInvoiceAsync` e da leitura da situação fiscal do envio, a capacidade `InvoiceUpload` declarada, a tabela de códigos de erro → mensagem segura, os limites em configuração.
- **Front:** só os textos de motivo; nenhum componente novo.
- **Ajuda:** `canais-pedido.md`.

## Telas e estados
- **Pedido do canal**, aba **Nota**: "Aguardando o canal aceitar", "Nota aceita pelo canal" com data, ou "Falhou o envio ao canal: tentar de novo" com o motivo.
- **Saúde da integração:** falhas de envio de nota agrupadas por causa.

## Plano de testes
- **Unidade:** tabela de códigos → desfecho neutro e mensagem segura; tradução da situação fiscal do envio.
- **Integração:** `MercadoLivreInvoiceTests` com cliente HTTP falso e as respostas gravadas na MKT-000: aceita, aguardando, ainda não aceita, já existe, não é mais necessária, cada recusa, 401, 429, 5xx, carrinho, mais de um envio, Full, XML de fora, canário, resposta malformada, IDOR no "Reenviar nota".
- **Regressão:** o caso na varredura da MKT-00a.
- **Varredura:** nome de canal fora do conector.
- **Vitest:** textos de motivo e ações.

## Fora do escopo
- Emissão da nota, "Emitir todas" e a conferência do XML do lojista: **MKT-00p**.
- Etiqueta: **MKT-01g**.
- Nota de devolução e cancelamento da nota no canal.
- E2E, homologação com usuários de teste e a primeira nota real acompanhada: **MKT-01z**.

## Pontos em aberto
- **Números do Mercado Livre (benchmark §4 e §6).** **Decidido pela revisão §2.2:** conferidos na MKT-000, antes de codar.
- **DIFAL e VND-02b (D-03).** **Decidido pela U-8:** sem nota emitida pelo sistema, vai o XML do lojista, conferido pela MKT-00p.
- **Como homologar este passo.** **Decidido pela revisão §8 item 5:** resposta gravada aqui e primeira nota real acompanhada na implantação (MKT-01z); a regra de não enviar nota de homologação não é afrouxada.
- **Prazo e consequência de não enviar a nota.** Premissa mantida: o prazo que governa é o "Despachar até" do envio; a MKT-000 confere se há outro.
- **Pedido do Full.** Premissa mantida: o ERP não envia (D-15); a MKT-000 confere.
- **Pedido com mais de um envio.** Premissa mantida: fora; pendência com instrução.
- **(novo) Como o canal diz que aceitou.** Sem fonte até a MKT-000: pode vir na resposta do envio do XML, no aviso do envio, ou só na releitura. Premissa: o conector trata os três; se o canal não informar aceitação, "enviada com sucesso" conta como aceita e o estado "aguardando" não aparece para este canal.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M4). | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): alinhada com a MKT-00p (estado "Aguardando o canal aceitar a nota", XML do lojista encaminhado pelo mesmo caminho, U-7 e U-8); limite de homologação registrado (revisão §8 item 5); testes sobre as respostas gravadas na MKT-000; autenticador no lugar do token (A-3); vocabulário §6; caso na varredura da MKT-00a (A-13); ids novos das dependências. | Claude |
| 14/12/2026 | 1.0 | Implementada sem a MKT-000b, pela documentação pública (F14): POST /shipments/{id}/invoice_data/?siteId=MLB com o XML; o envio é relido antes (o pedido ou o carrinho e o envio, com o acesso da conta dona) e, fora de "aguardando a nota", a nota do envio é conferida antes de qualquer reenvio. Caminho, situações, campos e códigos marcados "A confirmar na MKT-000b" em MercadoLivreLimits.Table; a entrega só liga com Marketplaces:MercadoLivre:InvoiceUploadEnabled. Novos: situação "no canal" (mais de um envio, com "Já fiz"), espera do envio em preparação pela fila (até 48 vezes, sem contar como falha), alerta de prazo de aceitação (2 h) sem reenvio, recusa na Saúde agrupada por código. Testes sobre respostas montadas (não há respostas gravadas). | Claude |
| 14/12/2026 | 1.1 | Revisão de segurança: "já existe" só vale com a mesma chave conferida no canal (a tabela de recusas vem antes do 409; teto de 7 chamadas por entrega); envio com a nota recusada recebe a nota corrigida e a conferência nunca o dá por aceito; logística ou situação desconhecida avisa na Saúde e espera (nunca "não precisa" em silêncio); 2xx gigante conta como entregue e aguardando; fila que recusa a nova espera leva a "não entregue"; "Reenviar nota" zera o prazo de aceitação e o alerta fecha na entrega, na falha e no cancelamento; "Já fiz" da nota no canal pede fiscal.create e não fecha nota cancelada (422). **A confirmar na MKT-000b (B1):** conferir a raiz do CNPJ da chave de acesso contra o documento da conta do canal antes de enviar. | Claude |
