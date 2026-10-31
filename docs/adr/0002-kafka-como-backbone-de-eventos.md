# ADR 0002 — Kafka como backbone de eventos

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
Os serviços se comunicam por eventos. Precisamos de ordem por agregado,
reprocessamento (replay) para reconstruir projeções e alto throughput no pico
de faturamento.

## Decisão
Apache Kafka (modo KRaft, sem Zookeeper). Tópicos por agregado de origem
(ex.: `billing.invoice.v1`), chave = ID do agregado, retenção de 7 dias no
ambiente local.

## Alternativas consideradas
- **RabbitMQ** (usado no projeto de referência): ótimo para filas de trabalho e
  roteamento flexível, mas não guarda o histórico para replay e não tem
  particionamento nativo com ordem por chave.
- **Azure Service Bus / AWS SQS+SNS:** gerenciados, mas prendem a uma nuvem; o
  projeto roda nas duas.

## Consequências
- (+) Ordem garantida por partição; replay; consumer groups escalam
  horizontalmente.
- (+) KEDA consegue escalar consumidores pelo lag.
- (−) Entrega "at-least-once": todo consumidor TEM de ser idempotente
  (ver ADR 0004).
- (−) Mais pesado de operar localmente do que o RabbitMQ.