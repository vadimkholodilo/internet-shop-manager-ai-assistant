# event-store-unavailable

**Status:** 503 Service Unavailable, with the header `Retry-After: 5` (seconds)

Answered by `POST /v1/events` when the connector cannot store the batch: its database is unreachable, slower than the
connector's limits, or not prepared yet (the connector prepares it in the background after it starts). Nothing from the
batch was stored, so nothing will be published.

## Fields

The standard `type`, `title`, `status`, `detail`, `instance` and `traceId`; nothing else. The connector's log has a line
with the same `traceId` and the reason.

## What to do

Keep the batch and send **the same batch** again after the number of seconds in `Retry-After`; keep retrying until it
is accepted. Repeating is always safe: notifications already stored count as `repeats` and are not published twice, so
also retry the same batch after a network error whose outcome you do not know. Do not drop the notifications: a change
that is never reported reaches consumers only through a later full read. If it persists, check `GET /v1/health` (it
reports `"eventStore": "unavailable"`) and the database.

The broker being down never causes this error: stored notifications wait for it and are published when it is back.
