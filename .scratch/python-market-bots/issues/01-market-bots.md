Status: ready-for-human

# Deliver and rehearse isolated Python workers

Provide one image, generated Compose overlay, example configuration, runbook, and offline regression tests. Verify idempotent funding, IPO cap freezing, reservation and loss accounting, order uncertainty, stale reads and managed-only stop. No service activation, real accounts, commits or shared data writes.

## Comments

The [first offline QA report](../qa-offline-rehearsal.md) applies to the earlier frozen candidate. Its two IPO failures were reproduced, then fixed. Funding now rejects invalid intents before POST and checks completed receipts against the investor wallet; malformed/mismatched receipts and key conflicts block new risk after restart. See the [retest and remaining checks](../developer-retest.md). Independent review and authorization for disposable integration are still required; no fleet has been started.
