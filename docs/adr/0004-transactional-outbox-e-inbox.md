# ADR 0004 — Transactional Outbox e Inbox

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
Problema do "dual write": salvar no banco e publicar no Kafka são duas operações
em sistemas diferentes. Se uma falha depois da outra, o sistema fica
inconsistente. O projeto de referência (FC Codeflix) publica os eventos antes do
`SaveChanges`: se o banco falhar, o evento já foi enviado sobre um dado que não
existe.

## Decisão
- **Outbox:** eventos são gravados em uma tabela `outbox_messages` NA MESMA
  transação da mudança de estado. Um worker lê a tabela (`FOR UPDATE SKIP
  LOCKED`), publica no Kafka e marca como publicado.
- **Inbox:** todo consumidor grava o `eventId` processado em `inbox_messages` na
  mesma transação do efeito; se o ID já existe, o evento é ignorado.

## Alternativas consideradas
- **Publicar após o commit:** se o processo morrer entre o commit e a
  publicação, o evento se perde.
- **CDC com Debezium:** elegante, mas adiciona Kafka Connect à stack; fica como
  evolução futura.

## Consequências
- (+) Garantia: se o estado mudou, o evento será publicado (at-least-once).
- (+) Inbox torna o reprocessamento seguro.
- (−) Latência extra (intervalo de polling do worker).
- (−) Tabelas precisam de limpeza periódica.