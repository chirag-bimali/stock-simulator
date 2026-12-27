# Compose delivery and operator procedure

## Scope and safety boundary

These files package the web/API and isolate PostgreSQL. They do **not** authorize production cutover, import of a live DB, host service changes, production deployment, or commit/push. No production credentials belong in the repository. `.env.example` contains placeholders only. Use GitHub-hosted CI for builds; avoid concurrent local builds on small hosts.

The application mode/identity contract must be implemented and verified in the backend before provisioning is considered complete: `initialize-fresh`, `verify-import`, and `serve`; explicit DB connection string; expected database UUID/name; read-only `/api/ready`; workers disabled during both provisioning modes. The compose variables pass these values but cannot enforce backend behavior by themselves. Stop if backend lacks those checks.

## Required operator variables

Copy `ops/compose/.env.example` to the Compose project root's ignored `.env`, replace every placeholder, and set a genuinely unique `COMPOSE_PROJECT_NAME` and NEW `DB_VOLUME_NAME`. Use distinct volume names for fresh and import paths. Record UUID/name for the new target. Pick a verified-free `WEB_PORT` bound only to `127.0.0.1`. Database has no host port. `DATABASE_CONNECTION_STRING` must use `Host=db;Port=5432` and its `Database`, `Username`, and `Password` values must exactly match `DB_NAME`, `DB_USER`, and `DB_PASSWORD`; the provisioning script rejects mismatches without printing secrets. Never put real values in tracked files.

## Fresh database (new, empty target)

Set `Bootstrap__AdminPassword` in the private `.env` and export it alongside
the other provisioning variables before fresh initialization
(at least 16 characters, at most 72 UTF-8 bytes). Save it in your password manager.
The only human account seeded is `admin@exchange.test`. The four trading bots
and their holdings are seeded independently. The serving API does not need the bootstrap secret.

1. Confirm this exact Compose project, intended new volume name, role/database settings, and UUID; check `docker volume inspect "$DB_VOLUME_NAME"` reports absent. Do not use any existing/live volume name.
2. Set `PROVISION_MODE=initialize-fresh`. Run `ops/compose/provision-db.sh initialize-fresh` from repo root.
3. The script creates the new external volume, starts only the private PostgreSQL service, and runs the one-shot initializer. It never starts web or serving API. Confirm the command succeeded and record volume identity. A failed provision leaves the new volume in place intentionally; investigate it, do not delete/reuse it silently.

## Existing database via operator-supplied dump (new target only)

This path never connects to or exports from the source database. Operator supplies a readable PostgreSQL custom-format archive obtained through an independently authorized process. Confirm source dump provenance, PostgreSQL major version compatibility (18 target), required roles/ownership expectations, schema/data checks, and recovery authority before proceeding. No archive is checked into this repository.

Set a **different new** volume name and `PROVISION_MODE=verify-import`; run `ops/compose/provision-db.sh verify-import /absolute/path/to/operator.dump`. It mounts archive read-only, rejects a pre-existing target volume and a non-empty DB, verifies archive readability and successful restore, then invokes backend verification. Restore is non-transactional at the whole-database level: on failure stop and investigate the isolated target; do not retry into a non-empty target. No workers or web/serving API should run.

## Schema prerequisite for the portfolio P&L update (B6)

Fresh databases include the nullable sale cost column automatically. For an
existing managed database, use your approved schema-maintenance window: stop
the old serving API, verify the selected database and backup, then run the
following SQL on that database **before** starting the updated API. Managed
serve validates the schema without modifying it.

```sql
ALTER TABLE public."Trades"
  ADD COLUMN IF NOT EXISTS "SellerAverageBuyPrice" numeric(18,4);
```

Leave historical values null. The portfolio reconstructs past sales from
recorded purchases and IPO allotments where possible and identifies any
excluded sales whose cost basis cannot be determined.

## Schema prerequisite for automated investor accounts (N1)

For an existing managed database, use the same verified backup and maintenance
window as B6. Stop the old API before applying the following SQL. Fresh databases
already include this column. No accounts are selected automatically.

```sql
ALTER TABLE public."Users"
  ADD COLUMN IF NOT EXISTS "IsAutomated" boolean NOT NULL DEFAULT false;
```

In **Admin → Users**, confirm the exact dedicated investor account before
choosing **Mark automated**. Its existing balance and orders remain intact.
Use **Grant funds** on that row for subsequent funding.

## Existing demo accounts

Production startup refuses to serve if an original demo account still has its
published password. During the approved upgrade, stop the old API, keep the
database running, and select the **updated API image** before running this
one-time command from the Compose project directory in Bash:

```bash
read -rs -p 'New private admin password: ' Bootstrap__AdminPassword && echo
export Bootstrap__AdminPassword
docker compose run --rm --no-deps -e Bootstrap__AdminPassword api --secure-demo-accounts
unset Bootstrap__AdminPassword
```

Check the command succeeds before starting the updated API and web. Rotate
`Jwt__Secret` at this cutover so existing demo sessions cannot continue.
The command checks the managed database identity, replaces the original demo
admin password, and randomizes the other unchanged demo passwords. Already
changed passwords, user IDs, balances, holdings, and bots are preserved.
Rerunning it does not reset a private admin password.

## Separate activation decision

Provisioning does not select or activate either target. Activation requires a separate explicit cutover approval and a reviewed operator change selecting the intended external volume and matching identity/connection settings. This repository does not automate that selection or host/Caddy changes. Verify readiness and app behavior independently before any approved activation.

## Per-merge app-only operation

After a protected-branch merge, successful CI completion wakes this gated app-only workflow. Dispatches on `main` use the same selection gate. Jobs are serialized without cancelling an in-flight deployment. Under that lock, the workflow resolves the then-current `main` SHA and requires a successful same-repository CI `push` run for that exact SHA. CI's successful completion includes its `publish` job, which publishes both SHA-tagged images. A late notification for A therefore resolves the latest validated main B when B is already validated, or fails closed while B has no successful CI run; it never deploys the notification's stale event SHA. Configure `main` branch protection to require pull requests and CI checks. The independent production gate remains false/unconfigured until separate approval: set repository variable `APP_ONLY_CUTOVER_APPROVED=true` only after that approval, protect the `production-app-only` environment, and configure `APP_DEPLOY_DIR` to the absolute, preconfigured self-hosted deployment directory. The directory must contain the operator-managed `.env`; it is not the ephemeral Actions checkout. Runner must be trusted and have GHCR pull access. The workflow never copies `.env` into its checkout and pins both image refs to the full selected SHA.

The workflow checks current `main` before deployment, and `update-apps.sh` (with read-only `GH_TOKEN`, repository and expected SHA) checks immediately before `compose up` and again after readiness. The script pulls the exact SHA-tagged images and verifies both running container image IDs match those pulled tags. A moved `main` produces a nonsecret SHA diagnostic and a failed workflow, not a green result. GitHub refs and host Docker cannot be atomically locked: a merge can still race between the last pre-up check and compose, but the post-readiness check detects supersession and fails. No automatic rollback is added.

The guarded script requires a running selected DB container and captures its ID/state, then uses `compose up --no-deps` only for `api web`; it verifies database container identity/state and HTTP readiness/health smoke checks. It does not update DB image/container/volume. If health worsens, stop and use the separately authorized recovery process. No backup/rollback automation is provided; determine recovery options before deployment.

Successful image build is not a release. Confirm running image revisions, `/api/ready`, smoke checks, error rate and latency through approved monitoring. Workflow is gated and cannot be used as production authorization by itself.
