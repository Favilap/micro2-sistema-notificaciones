#!/bin/bash
# Sistema de Notificaciones · se ejecuta solo cuando LocalStack termina de arrancar.
# Crea la cola de envíos y su DLQ (R3, R4).
#
#   gateway ──SendMessage──> notificaciones-envios (SQS) ──(3 recepciones sin borrar)──> notificaciones-envios-dlq
#                                     │
#                                     └──> EnviosService (consumidor)      POST :5003/dlq/reprocesar devuelve la DLQ a la cola
set -euo pipefail
R=us-east-1
CUENTA=000000000000

# La DLQ primero: la redrive policy de la cola principal apunta a su ARN.
awslocal sqs create-queue --queue-name notificaciones-envios-dlq --region $R \
  --attributes '{"MessageRetentionPeriod":"1209600"}' > /dev/null

# VisibilityTimeout = 10: un mensaje recibido y NO borrado (el canal falló) vuelve a aparecer a los 10 s.
# maxReceiveCount = 3: a la tercera recepción sin borrar, SQS lo mueve a la DLQ.
awslocal sqs create-queue --queue-name notificaciones-envios --region $R \
  --attributes "{\"VisibilityTimeout\":\"10\",\"RedrivePolicy\":\"{\\\"deadLetterTargetArn\\\":\\\"arn:aws:sqs:$R:$CUENTA:notificaciones-envios-dlq\\\",\\\"maxReceiveCount\\\":\\\"3\\\"}\"}" > /dev/null

echo "Sistema de Notificaciones listo: colas notificaciones-envios y notificaciones-envios-dlq"
