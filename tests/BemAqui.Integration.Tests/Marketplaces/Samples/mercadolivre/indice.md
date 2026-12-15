# Respostas saneadas do Mercado Livre (índice)

Índice da pasta de exemplos da [MKT-000](../../../../../docs/stories/MKT-000-preparacao-aplicativo-documentacao-e-respostas.md) (CA 10 e 11), usada pelos testes de contrato da MKT-01a. **Todo arquivo da pasta está nesta tabela, e só eles** (a varredura de dado real falha com arquivo fora do índice).

**Origem desta leva (MKT-01a, 06/12/2026).** A MKT-000b (gravação com usuário de teste) ainda depende do cadastro do aplicativo (D-01). Até lá, os exemplos seguem **o formato publicado na documentação pública** (F1 e F2 do [documento de achados](../../../../../docs/integracoes/marketplaces/07-achados-mercado-livre.md)), com **valores fictícios**: nenhum veio de chamada real, nenhum token, `code`, `client_id`, documento, e-mail ou id real. A MKT-000b troca cada arquivo pela gravação saneada, mantendo o nome, e atualiza a coluna "Origem".

**Saneamento.** Tokens no formato `APP_USR-EXEMPLO-…` e `TG-EXEMPLO-…` (não casam com o formato real, que a varredura reprova); vendedor `123456789` (o id de exemplo da própria documentação); apelido `LOJAEXEMPLO`; o número do documento, nome, e-mail, endereço e telefone foram retirados (só o tipo do documento fica, para o tipo da conta).

| Arquivo | Chamada | HTTP | Versão da API | Data | Origem | O que foi trocado |
|---|---|---|---|---|---|---|
| token-troca.json | `POST /oauth/token` (`grant_type=authorization_code`) | 200 | sem versão (F1) | 06/12/2026 | formato da F1, valores fictícios | tokens e `user_id` |
| token-renovacao.json | `POST /oauth/token` (`grant_type=refresh_token`) | 200 | sem versão (F1) | 06/12/2026 | formato da F1, valores fictícios | tokens e `user_id` |
| vendedor.json | `GET /users/me` | 200 | sem versão | 06/12/2026 | campos públicos do recurso de usuário, valores fictícios | id, apelido; documento, nome, e-mail, endereço e telefone retirados |
| vendedor-outro-pais.json | `GET /users/me` (conta de outro site) | 200 | sem versão | 06/12/2026 | o mesmo, com `site_id` `MLA` | id, apelido; documento retirado |
| erro-invalid-grant.json | `POST /oauth/token` (código ou renovação já usada, vencida ou revogada) | 400 | sem versão (F1) | 06/12/2026 | corpo citado na F1 | nada (texto da documentação) |
| erro-invalid-client.json | `POST /oauth/token` (`client_id` ou segredo recusado) | 400 | sem versão (F1) | 06/12/2026 | código da F1, texto fictício | texto |
| erro-unauthorized-application.json | `POST /oauth/token` (aplicativo bloqueado) | 401 | sem versão (F1) | 06/12/2026 | código da F1, texto fictício | texto |
| erro-unauthorized-client.json | `POST /oauth/token` (sem concessão do usuário; ambíguo) | 401 | sem versão (F1) | 06/12/2026 | código da F1, texto fictício | texto |
| erro-invalid-operator.json | `POST /oauth/token` (operador ou colaborador autorizou) | 400 | sem versão (F1) | 06/12/2026 | código da F1, texto fictício | texto |
| erro-local-rate-limited.json | `POST /oauth/token` (muitas chamadas) | 429 | sem versão (F1, F3) | 06/12/2026 | código da F1, texto fictício | texto |
| erro-forbidden.json | `POST /oauth/token` (proibido; ambíguo) | 403 | sem versão (F1) | 06/12/2026 | código da F1, texto fictício | texto |
| busca-anuncios.json | `GET /users/{vendedor}/items/search?limit=…&offset=…` | 200 | sem versão (F5) | 07/12/2026 | montada a partir da documentação pública (MKT-01c); conferir na documentação logada | ids e vendedor fictícios |
| anuncio-variacoes.json | `GET /items/{id}` (anúncio com variações: duas cores e três tamanhos) | 200 | sem versão (F5, F8) | 07/12/2026 | montada a partir da documentação pública (MKT-01c); conferir na documentação logada | ids, vendedor, título, SKU e endereço fictícios; sem foto |
| anuncio-catalogo-full.json | `GET /items/{id}` (anúncio de catálogo, no Full, com estoque por origem) | 200 | sem versão (F5, F13, F16) | 07/12/2026 | montada a partir da documentação pública (MKT-01c); conferir na documentação logada | ids, vendedor, título, SKU, código de barras e endereço fictícios; sem foto |
| usuario-de-teste.json | `POST /users/test_user` (`{"site_id":"MLB"}`, token do dono do aplicativo) | 2xx (não documentado) | sem versão (F6) | 13/12/2026 | formato da F6 (exemplo da própria documentação), valores fictícios | id e apelido de exemplo da F6; a senha virou `SENHA-EXEMPLO-…` |

**Falta gravar (MKT-000b):** a criação de usuário de teste real (MKT-000b1: qual token o canal aceita, `client_credentials` ou o do dono, e o código de erro do limite de 10); troca, renovação e vendedor reais com usuário de teste; os erros de credencial provocados (CA 8 da MKT-000); lista e detalhe de anúncio reais (as respostas da MKT-01c são montadas a partir da documentação pública); um aviso por tópico e a lista de avisos perdidos (MKT-01b); pedido, envio, tarifas e repasse (M2 a M5, cada um com a história dona).
