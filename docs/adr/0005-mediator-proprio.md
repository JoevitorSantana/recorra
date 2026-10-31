# ADR 0005 — Mediator próprio em vez de MediatR

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
O padrão CQRS com handlers e pipeline behaviors é central na camada de
Application. O MediatR, usado no projeto de referência, passou a ter licença
comercial nas versões recentes.

## Decisão
Implementar um mediator mínimo nos building blocks: `ICommand<T>`, `IQuery<T>`,
handlers, `IPipelineBehavior` e registro via DI.

## Alternativas consideradas
- **MediatR (versão comercial):** maduro, mas exige licença para uso comercial,
  o que pesa se o projeto virar produto.
- **Bibliotecas com source generator:** performáticas, mas escondem justamente o
  que queremos aprender.
- **Chamar o handler diretamente:** simples, mas perde os pipelines
  transversais (validação, logging, transação).

## Consequências
- (+) Entendimento profundo do padrão; sem dependência de licença.
- (−) Código a manter e testar (cerca de 150 linhas).