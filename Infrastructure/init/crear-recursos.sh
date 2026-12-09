#!/bin/bash
# Sistema de Notificaciones · se ejecuta solo cuando LocalStack termina de arrancar.
# Crea la cola de envíos y su DLQ (R3, R4) y despliega la plantilla de observabilidad (Tarea 3).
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

# Tarea 3: alarmas predictivas, su tema SNS y el dashboard, desde la plantilla de CloudFormation (observabilidad como código).
# Si la plantilla falla, el script termina con error y LocalStack no queda «listo»: así no se levanta sin alarmas.
awslocal cloudformation deploy --region $R --stack-name sn-observabilidad \
  --template-file /cloudformation/observabilidad.yml > /dev/null
echo "Observabilidad lista: alarmas Predictiva-SLO-Envio y Predictiva-SLO-Auditoria; tema alarmas; dashboard SistemaNotificaciones"
