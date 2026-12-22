#!/bin/bash
# Cria os tópicos do Recorra. Idempotente: pode rodar quantas vezes quiser.
set -e

BOOTSTRAP="kafka:29092"
TOPICS="/opt/kafka/bin/kafka-topics.sh"

create_topic() {
  local name=$1 partitions=$2 config=$3
  echo "Criando $name ($partitions partições)"
  $TOPICS --bootstrap-server "$BOOTSTRAP" --create --if-not-exists \
    --topic "$name" --partitions "$partitions" --replication-factor 1 \
    ${config:+--config "$config"}
}

# Publicados pelo Subscriptions
create_topic subscriptions.subscription.v1 6
create_topic subscriptions.customer.v1 6

# Publicado pelo Billing (Parte 6), consumido pelo Subscriptions
create_topic billing.invoice.v1 6

# Retentativa e DLQ do consumidor de faturas do Subscriptions
create_topic subscriptions.billing-invoices.retry 6
create_topic subscriptions.billing-invoices.dlq 1 retention.ms=1209600000   # 14 dias

# Retentativa e DLQ do consumidor de assinaturas do Billing
create_topic billing.subscription-events.retry 6
create_topic billing.subscription-events.dlq 1 retention.ms=1209600000   # 14 dias

# Tópicos do Payments
create_topic payments.charge.v1 6
create_topic payments.mandate.v1 6

# Consumidor do Payments (eventos de faturas do Billing)
create_topic payments.billing-invoices.retry 6
create_topic payments.billing-invoices.dlq 1 retention.ms=1209600000

# Consumidor do Billing (eventos de pagamento do Payments)
create_topic billing.payment-events.retry 6
create_topic billing.payment-events.dlq 1 retention.ms=1209600000

$TOPICS --bootstrap-server "$BOOTSTRAP" --list