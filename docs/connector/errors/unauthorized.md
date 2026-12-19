# unauthorized

**Status:** 401 Unauthorized, with the header `WWW-Authenticate: Bearer`

The request has no API key, a wrong one, or sends it in another scheme than `Bearer`. No catalog data was returned.

## Fields

The standard `type`, `title`, `status`, `detail`, `instance` and `traceId`; nothing else.

## What to do

Send the connector's key (the `CONNECTOR_API_KEY` the connector was started with) as
`Authorization: Bearer <key>`. Check that your service has the same key as the connector. Repeating the request without
fixing the key gives the same answer.

The health endpoint (`/v1/health`) and the OpenAPI document (`/openapi/v1.json`) need no key.
