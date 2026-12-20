# shop-unavailable

**Status:** 503 Service Unavailable, with the header `Retry-After: 5` (seconds)

The shop did not answer in time, refused the connector, or answered with something that is not a catalog. Nothing was
read, and the connector never answers from older data instead: it keeps no copy of the catalog.

## Fields

The standard `type`, `title`, `status`, `detail`, `instance` and `traceId`; nothing else. The connector's log has a line
with the same `traceId` and the reason.

## What to do

Retry after the number of seconds in `Retry-After`. During a full read, retry the failed page; the pages already read
stay valid. Do not treat a failed read as an empty catalog or a missing product. If it persists, check
`GET /v1/health` (it reports `"shop": "unavailable"`) and the shop itself.
