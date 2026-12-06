# Resilient Webhook & Event Gateway

.NET 8 · Minimal APIs · Redis Streams · PostgreSQL (Dapper) · Polly v8 · Serilog · prometheus-net

```
src/WebhookGateway.Core            Modelos, puertos (interfaces), casos de uso y validación HMAC (sin infraestructura)
src/WebhookGateway.Infrastructure  Redis (idempotencia + Streams), Dapper, Polly, worker, métricas, health checks
src/WebhookGateway.Api             Program.cs, middleware HMAC, endpoints, IExceptionHandler
tests/WebhookGateway.UnitTests     xUnit + NSubstitute
sql/init.sql                       Tabla DeadLetterEvents
requests/requests.http             Pruebas manuales (+ payload.json firmado)
```

## Arranque local
```bash
dotnet restore && dotnet test
psql ... -f sql/init.sql                       # o montar sql/ en /docker-entrypoint-initdb.d
dotnet run --project src/WebhookGateway.Api    # Development usa localhost y el secreto dev-secret-change-me
```

## Configuración relevante (variables de entorno con `__`)
| Clave | Por defecto | Nota |
|---|---|---|
| `Webhook__DefaultSecret` | vacío | Obligatorio (validado al arrancar). `Webhook__SourceSecrets__<source>` lo sobrescribe por fuente |
| `Idempotency__DuplicateStatusCode` | 200 | 200 ó 409 |
| `Processing__FailureProbability` | 0.2 | Fallo simulado; usa 0 en producción real |
| `Processing__ForwardUrl` | vacío | Si se define, el worker reenvía el payload por HTTP POST |
| `EventStream__MaxBacklog` | 100000 | Superado: la ingesta responde 503 + Retry-After |
| `Host__ShutdownTimeoutSeconds` | 40 | Debe ser ≤ `stop_grace_period` de Docker Compose |
| `ConnectionStrings__Postgres` / `__Redis` | ver appsettings | Pool de Npgsql limitado a 10 conexiones |

Sugerencias para t2.micro: `DOTNET_GCHeapHardLimit=0x10000000` (256 MB) y `maxmemory 200mb` en Redis con `noeviction`.

## Decisiones de diseño
- **Ruta caliente sin PostgreSQL**: HMAC → `SET NX EX` (idempotencia atómica) → `XADD`.
- **At-least-once**: ACK solo tras éxito o tras persistir en DLQ. Al ACK se hace también `XDEL` para no acumular memoria.
- **Recuperación**: el worker relee sus pendientes (`XREADGROUP 0`) y reclama mensajes abandonados (`XAUTOCLAIM`).
- **Circuit breaker abierto**: el mensaje se difiere (no va a DLQ, no se pierde).
- **Graceful shutdown**: el mensaje en curso termina (acotado por timeout + reintentos); el resto del lote queda pendiente.
- **Seguridad**: los endpoints `/api/v1/dlq` y `/metrics` no tienen autenticación; no los expongas públicamente (proxy o red interna).
