# Disposable PostgreSQL candle-history integration

This entrypoint exercises `AppDbContext.ReadCandleHistoryAsync` and `MarketService.GetCandleHistoryAsync` against PostgreSQL. It writes EF schema and fixtures only after every target guard succeeds. It never reads application settings, `PGHOST`, a connection URL, or any fallback connection configuration.

The broader `backend/tests/MarketReads/run.sh` creates its own temporary socket-only cluster before running `MarketReads.dll`; that wrapper is isolated by construction. The raw `MarketReads` program itself accepts a directory argument, connects to database `postgres`, and has no cluster-marker/system-identifier guard. Do not use direct `MarketReads.dll` invocation as a DevOps handoff; use the guarded entrypoint documented here.

## Required disposable-cluster handoff

DevOps must provide a **fresh, disposable PostgreSQL cluster and empty database** with these properties:

- PostgreSQL is reachable only through a Unix socket (`listen_addresses=''`). Put its socket in a dedicated directory with mode `0700`; do not use `/var/run/postgresql` or a shared socket directory.
- The cluster is initialized with the disposable superuser role `candle_history_test` and local socket authentication that allows this role to connect without a password (for example, `initdb -U candle_history_test -A trust` on the isolated cluster).
- Create the empty database `stock_playground_candle_history_test` in that cluster. Do not point the harness at `stock_exchange`, `postgres`, or any other database.
- Start PostgreSQL with the custom setting `stock_playground.disposable_marker=stockplayground-candle-history-disposable:<32 lowercase hex chars>`. Use a fresh random 32-character lowercase hex suffix for each cluster.
- Record the cluster's decimal system identifier from `pg_controldata "$PGDATA"`. Supply the canonical absolute PGDATA path and the exact system identifier; the harness checks both against the connected server.

The harness checks the exact database and role, Unix-socket transport (`inet_server_addr() IS NULL`), disabled TCP listeners, server port, server marker, PostgreSQL system identifier, canonical data directory, superuser status, and an empty user schema **before** `EnsureCreatedAsync` or fixture writes. It refuses missing or malformed environment, TCP/host lists, non-private socket directories, live/default database names, marker/id/path mismatches, and non-empty databases. There is no `Host=localhost`, port-5432 TCP, application-settings, or environment fallback.

## Exact environment schema and invocation

Run from the candidate repository root after the isolated handoff provides these values:

```bash
export SP_CANDLE_HISTORY_TEST_DISPOSABLE_ACK=I_ACKNOWLEDGE_DISPOSABLE_CANDLE_HISTORY_DATABASE
export SP_CANDLE_HISTORY_TEST_SOCKET_DIR=/absolute/private/socket-directory
export SP_CANDLE_HISTORY_TEST_PORT=5432
export SP_CANDLE_HISTORY_TEST_DATABASE=stock_playground_candle_history_test
export SP_CANDLE_HISTORY_TEST_USERNAME=candle_history_test
export SP_CANDLE_HISTORY_TEST_CLUSTER_SYSTEM_ID=<decimal-system-identifier-from-pg_controldata>
export SP_CANDLE_HISTORY_TEST_DATA_DIR=/absolute/canonical/PGDATA
export SP_CANDLE_HISTORY_TEST_DISPOSABLE_MARKER=stockplayground-candle-history-disposable:<32-lowercase-hex-chars>

/home/ubuntu/.dotnet/dotnet run --project backend/tests/CandleHistoryIntegration/CandleHistoryIntegration.csproj --configuration Release
```

All eight variables are required. The marker must exactly match the server custom setting, and the system identifier/data directory must identify that same cluster. Port 5432 is permitted only as the explicit port on the private Unix-socket connection; the connection address is the required absolute socket directory, never a TCP hostname. The user relation check requires a fresh empty database. After a run, discard the disposable cluster rather than reusing its written test database.

## Coverage

The fixed fixtures verify all API intervals (`30, 60, 300, 900, 1800, 3600, 14400, 86400` seconds), fixed `[startUtc,endUtc)` behavior, inclusion at start/exclusion at end, equal-timestamp ordering by trade ID, sparse buckets without fabricated candles, the latest same-stock predecessor, no predecessor leakage to a never-traded stock, and legacy live-candle defaults/current-through boundary. This is a PostgreSQL integration test; do not run it before DevOps supplies and verifies the isolated target values.
