# unauthorized

**Status:** 401 Unauthorized, with the header `WWW-Authenticate: Bearer`

The request has no API key, a wrong one, or sends it in another scheme than `Bearer`. Nothing was read or stored.

## Fields

The standard `type`, `title`, `status`, `detail`, `instance` and `traceId`; nothing else.

## What to do

Send one of the connector's keys (configured on the connector as `CONNECTOR_KEYS__<n>__KEY`) as
`Authorization: Bearer <key>`. Check that your service has the same key as the connector. Repeating the request without
fixing the key gives the same answer. A valid key without the operation's scope gets [forbidden](forbidden.md) instead.

The health endpoint (`/v1/health`) and the OpenAPI document (`/openapi/v1.json`) need no key.
