# Changelog da API de pedidos (integração v1)

Mudanças da API de pedidos de venda para aplicativos conectados (`/api/v1/integration/orders`, OpenAPI em `openapi-integration-v1.json`). A `v1` só cresce de forma aditiva.

## 2026-12-07 (VND-02b-1)

- **Novas situações do pedido (`status`):** `Picked` (separado), `Shipped` (enviado) e `Delivered` (entregue), todas depois de `Paid`.
- **Regra para quem integra:** a lista de situações pode crescer. Valor desconhecido depois de `Paid` = pedido em andamento (pago). Não quebre a leitura por um valor novo.
- **Datas novas em `dates`** (aditivo, nulas enquanto a etapa não ocorreu): `pickedAt`, `shippedAt` e `deliveredAt`.
- Cancelar pedido `Shipped` ou `Delivered` responde 409 (é devolução, não cancelamento).
