# ADR 0003 — PostgreSQL, um banco por serviço

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
Cada serviço precisa ser dono dos seus dados. Domínio financeiro: precisamos de
transações ACID, constraints fortes e controle de concorrência.

## Decisão
PostgreSQL, com um banco lógico por serviço. Localmente, um único container com
vários bancos; na nuvem, uma instância gerenciada por serviço (ou por grupo, para
economizar no estudo).

## Alternativas consideradas
- **MySQL** (referência): viável, mas o Postgres oferece `xmin` para concorrência
  otimista sem coluna extra, `SKIP LOCKED` maduro (útil para Outbox e jobs) e
  JSONB.
- **SQL Server:** custo de licença e imagem pesada.
- **MongoDB para read models:** adiado; começamos com tabelas de leitura no
  próprio Postgres.

## Consequências
- (+) `SELECT ... FOR UPDATE SKIP LOCKED` permite vários workers dividirem trabalho
  sem colisão.
- (+) Unique constraints garantem idempotência na fonte (ex.: uma fatura por
  assinatura por período).
- (−) Consultas entre serviços são proibidas: dados de outro serviço chegam por
  evento e são replicados localmente.