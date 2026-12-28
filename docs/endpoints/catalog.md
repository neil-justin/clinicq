# Catalog

Part of [Endpoint behavior notes](README.md).

| Endpoint | How the request is handled |
| --- | --- |
| `GET /v1/doctors` | <ul><li>No bearer token.</li><li>Reads doctors from the read-only database, ordered by name then id.</li><li>Returns 200 with the doctor list.</li></ul> |
| `GET /v1/services` | <ul><li>No bearer token.</li><li>Reads services from the read-only database, ordered by name then id.</li><li>Returns 200 with name, id, and duration.</li></ul> |
