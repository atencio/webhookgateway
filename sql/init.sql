-- Inicialización de PostgreSQL para Resilient Webhook & Event Gateway.
-- Montar en /docker-entrypoint-initdb.d/ (se ejecuta solo en el primer arranque del volumen).
-- Los identificadores sin comillas se normalizan a minúsculas en PostgreSQL; Dapper mapea
-- las columnas a las propiedades C# sin distinguir mayúsculas.

CREATE TABLE IF NOT EXISTS DeadLetterEvents (
    Id              UUID         PRIMARY KEY,
    EventId         UUID         NOT NULL,
    Source          VARCHAR(64)  NOT NULL,
    IdempotencyKey  VARCHAR(255),
    Payload         TEXT         NOT NULL,
    ErrorMessage    TEXT         NOT NULL,
    ErrorType       VARCHAR(255),
    ErrorDetail     TEXT,
    Attempts        INT          NOT NULL,
    ReceivedAt      TIMESTAMPTZ  NOT NULL,
    FailedAt        TIMESTAMPTZ  NOT NULL DEFAULT now(),
    Status          VARCHAR(16)  NOT NULL DEFAULT 'Pending'
                    CHECK (Status IN ('Pending', 'Requeued')),
    RequeueCount    INT          NOT NULL DEFAULT 0,
    LastRequeuedAt  TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS IX_DeadLetterEvents_Status_FailedAt
    ON DeadLetterEvents (Status, FailedAt DESC);

CREATE INDEX IF NOT EXISTS IX_DeadLetterEvents_EventId
    ON DeadLetterEvents (EventId);
