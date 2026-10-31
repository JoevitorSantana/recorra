# ADR 0006 — Multi-cloud (Azure e AWS) via Kubernetes, Helm e Terraform

**Status:** Aceito
**Data:** 2026-10-30

## Contexto
O objetivo é demonstrar domínio das duas maiores nuvens sem duplicar a
aplicação.

## Decisão
- A aplicação só conhece Kubernetes: os mesmos Helm charts são publicados em AKS
  e em EKS.
- O que muda por nuvem fica em Terraform (cluster, registry, banco
  gerenciado) e em arquivos `values-azure.yaml` / `values-aws.yaml`.
- Kafka, Redis e Postgres rodam dentro do cluster no ambiente de estudo (custo);
  as opções gerenciadas (Event Hubs com Kafka API / MSK, Azure Cache / ElastiCache,
  Azure Database for PostgreSQL / RDS) são documentadas como evolução.
- CI/CD com GitHub Actions autenticando nas nuvens via OIDC (sem segredos
  de longa duração).

## Consequências
- (+) Portabilidade real e um bom tema de entrevista.
- (+) Clusters podem ser criados e destruídos com um comando, para não gerar custo
  parado.
- (−) Abre mão de serviços nativos que simplificariam algumas partes.
- (−) Atenção a custos: sempre rodar `terraform destroy` ao terminar.