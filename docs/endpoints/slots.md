# Slots

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/slots` | <ul><li>No bearer token. Requires `date` in `yyyy-MM-dd` format.</li><li>Validates optional `doctorId`, `page`, `pageSize` (maximum 100), and `minVersion` before searching.</li><li>`SameDayCutoff` feature flag can exclude slots inside the next N hours for one doctor.</li><li>`SlotSearchCache` serves from Redis with a local fallback; a miss queries the read-only database role.</li><li>Sets `ETag`, `X-Slot-Version`, `X-Cache`, and public cache headers; `If-None-Match` can return 304.</li><li>Cloudflare worker caches public GET and HEAD responses for 5 seconds.</li></ul> |
| `POST /v1/slots` | <ul><li>Requires staff policy.</li><li>Validates the body, resolves the start time to UTC, and inserts the slot.</li><li>Invalidates the slot cache version and returns 201 with `X-Slot-Version`.</li></ul> |
| `GET /v1/staff/slots` | <ul><li>Requires staff policy.</li><li>Returns a paged list of slots from the read-only database.</li><li>Invalid pagination returns 400.</li></ul> |
| `DELETE /v1/slots/{id}` | <ul><li>Requires staff policy.</li><li>Deletes the slot only when `IsBooked` is false; a booked slot returns 409.</li><li>Success invalidates the cache version and returns 204 with `X-Slot-Version`; missing slot returns 404.</li></ul> |
