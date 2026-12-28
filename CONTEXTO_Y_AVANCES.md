# Contexto y avances — Payments API

Proyecto de portafolio de Jose: API de pagos con colas y webhooks (semanas 1-4 desde
2026-12-28, 6-10 h/semana). Este archivo se mantiene al día por si se continúa con Codex.

## Decisiones (aprobadas por Jose el 2026-12-28)
- Arquitectura distinta a Api-Base/JaviDesk (Clean por capas): **monolito modular ligero +
  Vertical Slice + CQRS ligero sin MediatR + Minimal APIs (REPR) + DDD táctico ligero +
  Outbox/Inbox**. Investigación: meta de portafolio, `hidden_files/investigacion-arquitectura-api-pagos-2026-12-28.md`.
- .NET 10, SQL Server, RabbitMQ en Docker, proveedor de pago simulado.
- Módulos en carpetas (Payments, Webhooks), carpeta por caso de uso, SOLID.
- Repo público en GitHub (Pinales004/payments-api) y carpeta sincronizada en la PC de Jose
  en `Personal\payments-api` en cada avance.

## Estado al 2026-12-28 (semana 1, base)
- Solución compila; dominio Payment con máquina de estados, Money e IdempotencyKey.
- Endpoints: POST /payments (idempotente, 201/200/409), GET /payments/{id} con historial,
  GET /payments/{id}/webhook-deliveries, GET /health.
- Outbox transaccional + relay a RabbitMQ; consumidor ProcessPayment con inbox;
  módulo Webhooks reacciona a payment.finalized, entrega firmada HMAC con reintentos/DLQ.
- docker-compose.yml (API + SQL Server + RabbitMQ), Dockerfile, appsettings de ejemplo.
- Tests unitarios (estados, hash de idempotencia, HMAC, dead-letter) e integración
  (flujo HTTP con SQLite en memoria; SQL/Rabbit reales quedan para Testcontainers semana 3).

## Cómo correr
`docker compose up --build` → API en http://localhost:8080, RabbitMQ en :15672.
Proveedor simulado: centavos .13 rechaza, .99 falla, resto aprueba. Detalle en README.

## Próximos pasos
1. Semana 2: validaciones/ProblemDetails, logs, health checks.
2. Semana 3: Testcontainers SQL+Rabbit, concurrencia.
3. Semana 4: diagramas, demo, CI, portafolio.
