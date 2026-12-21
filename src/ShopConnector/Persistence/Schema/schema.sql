CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221083354_CreateOutboxEvents') THEN
    CREATE TABLE outbox_events (
        event_id character varying(100) NOT NULL,
        sequence bigint GENERATED ALWAYS AS IDENTITY,
        entity_type character varying(16) NOT NULL,
        entity_id character varying(255) NOT NULL,
        change character varying(16) NOT NULL,
        occurred_at timestamp with time zone NOT NULL,
        received_at timestamp with time zone NOT NULL,
        published_at timestamp with time zone,
        CONSTRAINT pk_outbox_events PRIMARY KEY (event_id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221083354_CreateOutboxEvents') THEN
    CREATE INDEX ix_outbox_events_pending ON outbox_events (sequence) WHERE published_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221083354_CreateOutboxEvents') THEN
    CREATE INDEX ix_outbox_events_published_at ON outbox_events (published_at) WHERE published_at IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221083354_CreateOutboxEvents') THEN
    CREATE UNIQUE INDEX ux_outbox_events_sequence ON outbox_events (sequence);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261221083354_CreateOutboxEvents') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261221083354_CreateOutboxEvents', '10.0.16');
    END IF;
END $EF$;
COMMIT;

