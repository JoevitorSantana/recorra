# ADR 0001 — Microsserviços por bounded context, em monorepo

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
O sistema tem domínios com ritmos e perfis de carga diferentes: o faturamento é
um lote pesado e diário, os webhooks são I/O externo lento e a API de
assinaturas é CRUD rico com regras. É um projeto de estudo mantido por uma
pessoa só.

## Decisão
- Um microsserviço por bounded context (Accounts, Subscriptions, Billing,
  Payments, Webhooks, Notifications), mais o API Gateway e o PSP Simulator.
- Todos no mesmo repositório (monorepo), com building blocks compartilhados
  como projetos referenciados (não pacotes NuGet).

## Alternativas consideradas
- **Monólito modular:** mais simples e, honestamente, a escolha certa para um
  produto em fase inicial. Descartado apenas porque o objetivo do projeto é
  praticar distribuição.
- **Um repositório por serviço:** mais realista em empresas grandes, mas
  multiplica o esforço de CI e de versionamento para uma pessoa só.

## Consequências
- (+) Escala e deploy independentes por serviço.
- (+) Um PR pode alterar contrato e consumidor juntos.
- (−) Risco de acoplamento via building blocks: eles só podem conter código
  técnico (SeedWork, Kafka, Outbox), nunca regra de negócio.
- (−) Pipelines precisam detectar o que mudou (filtro por caminho).