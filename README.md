# Payments API — API de pagos con colas y webhooks

API de pagos en **.NET 10** que demuestra el flujo completo de un backend de pagos:
crear un pago de forma **idempotente**, procesarlo de forma **asíncrona por cola** y
notificar el resultado con un **webhook firmado**, con auditoría de cada cambio de estado.

Proyecto de portafolio de José Javier Pinales Alvarado (backend .NET / SQL Server).
El proveedor de pago es **simulado**: no hay pasarela real ni datos de tarjeta.

## Flujo

```text
POST /payments  (Idempotency-Key)
      │  crea pago Pending + evento en outbox (misma transacción)
      ▼
Outbox relay ──► RabbitMQ (payment.requested)
      ▼
ProcessPayment ──► proveedor simulado ──► Approved / Rejected / Failed
      │  evento payment.finalized (outbox)
      ▼
Webhooks ──► entrega firmada HMAC con reintentos (backoff + jitter) y DLQ
```

Estados: `Pending → Processing → Approved | Rejected | Failed`, sin saltos hacia atrás;
las transiciones inválidas se rechazan en el dominio y cada cambio queda en auditoría.

## Arquitectura

**Monolito modular ligero + Vertical Slice + CQRS ligero (sin MediatR) + Minimal APIs (REPR)
+ DDD táctico ligero + Outbox/Inbox.**

A propósito es distinta a una Clean Architecture por capas: el código se organiza **por módulo
y por caso de uso**, no por capa técnica. Cada slice (`CreatePayment`, `GetPayment`,
`ProcessPayment`, `DeliverWebhook`) contiene su endpoint, request/response, validación y
handler juntos. Los módulos `Payments` y `Webhooks` viven en un solo deployable y se
comunican por eventos; no se leen las tablas entre sí. Los puertos (`IPaymentProvider`,
`IEventPublisher`, `IWebhookSender`) existen solo en los bordes externos.

```text
src/Payments.Api/
  Program.cs
  Modules/
    Payments/
      Domain/            Payment (agregado + estados), Money, IdempotencyKey
      Features/
        CreatePayment/   Endpoint + Request/Response + Validator + Handler
        GetPayment/      Consulta con historial de estados
        ProcessPayment/  Consumidor de cola idempotente (inbox)
      Infrastructure/    EF Core/SQL Server, proveedor simulado
      Contracts/         Eventos payment.requested / payment.finalized
    Webhooks/
      Domain/            WebhookDelivery + política de reintentos
      Features/
        DeliverWebhook/  Firma HMAC, worker de entrega, programación por evento
        GetDeliveries/   Consulta de entregas por pago
  Shared/
    Outbox/              Outbox transaccional, relay, inbox/dedupe
    Messaging/           RabbitMQ: publisher y consumidor base con DLQ
tests/
  Payments.UnitTests/        Estados, idempotencia, firma HMAC, reintentos
  Payments.IntegrationTests/ Flujo HTTP crear pago → procesar → aprobado
```

## Patrones que demuestra

- **Idempotencia**: `Idempotency-Key` única por comercio + huella (hash) del payload.
  Misma clave y mismo payload → devuelve el pago existente (200); misma clave con otro
  payload → 409.
- **Outbox transaccional**: el pago y su evento se guardan en la misma transacción; el relay
  publica a RabbitMQ sin perder eventos si la cola falla.
- **Inbox / deduplicación**: cada consumidor registra los mensajes procesados; un duplicado
  no reprocesa el pago.
- **Reintentos y DLQ**: colas durables con dead-letter exchange; los webhooks reintentan con
  backoff exponencial + jitter y tras 5 intentos quedan en `DeadLetter`.
- **Webhooks firmados**: HMAC-SHA256 sobre `timestamp.payload` en el header
  `X-Webhook-Signature` (`t=...,v1=...`), verificable con ventana anti-replay.
  Entrega *at-least-once*: el receptor debe deduplicar por `X-Webhook-Id`.
- **Auditoría**: historial de transiciones con motivo y fecha por pago.
- **Concurrencia**: `RowVersion` en el pago contra doble procesamiento.

## Cómo correr

Con Docker (API + SQL Server + RabbitMQ):

```bash
docker compose up -d --build
# API en http://localhost:8080/health
# RabbitMQ management en http://localhost:15672 (guest/guest)
```

Abre [Swagger UI](http://localhost:8080/swagger/) para explorar la API o consulta el
[documento OpenAPI](http://localhost:8080/swagger/v1/swagger.json). En **POST /payments**,
pulsa **Try it out** y completa `Idempotency-Key`, el importe y la moneda.
`X-Merchant-Id` es opcional.

Swagger se habilita en desarrollo y en Docker Compose. Para habilitarlo en otro
despliegue, configura `Swagger__Enabled=true`.

Crear un pago:

```bash
curl -X POST http://localhost:8080/payments \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: orden-123" \
  -H "X-Merchant-Id: demo-merchant" \
  -d '{"amount": 250.00, "currency": "USD", "webhookUrl": "https://example.com/hook"}'
```

Consultar estado e historial: `GET /payments/{id}` ·
Entregas de webhook: `GET /payments/{id}/webhook-deliveries`

Proveedor simulado (resultados controlables por los centavos del monto):
`*.13` → rechazado, `*.99` → fallo/timeout, cualquier otro → aprobado.

Sin Docker: levanta SQL Server y RabbitMQ, ajusta `appsettings.json` (cadena de conexión,
`RabbitMq`, `Webhooks:SigningSecret`) y corre `dotnet run --project src/Payments.Api`.
Migraciones: `dotnet ef migrations add Initial --project src/Payments.Api` y
`dotnet ef database update --project src/Payments.Api`
(en Docker la API migra sola con `Database__AutoMigrate=true`).

Tests: `dotnet test`

## Estado y roadmap (4 semanas)

- [x] Semana 1: base modular/vertical slice, dominio con máquina de estados, crear/consultar
      pago idempotente, outbox/inbox, consumidor de proceso, webhook firmado con reintentos,
      Docker Compose y tests.
- [ ] Semana 2: endurecer el flujo (validaciones, ProblemDetails, logs estructurados,
      health checks de SQL/RabbitMQ).
- [ ] Semana 3: pruebas de integración con SQL Server + RabbitMQ reales (Testcontainers),
      casos borde de concurrencia e idempotencia bajo carga.
- [ ] Semana 4: README con diagramas, demo grabada, CI en GitHub Actions y publicación
      en el portafolio.

Variante Azure: RabbitMQ se puede sustituir por Azure Service Bus manteniendo el mismo
patrón de reintentos/DLQ; el puerto es `IEventPublisher` y el consumidor base.
