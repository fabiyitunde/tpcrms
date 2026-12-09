# Runbook: rolling back

There are two kinds of rollback. Pick the right one.

## A. Take a feature back (most cases)

Turn its switch off ([switch-change.md](switch-change.md)). This is the normal way back: the code stays, the feature stops.
Everything the feature wrote stays in the database for the record. Nothing is deleted.

Check afterwards:

- The posting queue has nothing in Sending. Anything Sent or Unknown is read back by the worker until it settles.
- The nightly reconciliation the next morning shows no new difference for the facilities that were in scope.

## B. Take a release back

The database migrations of the loan repayment module only add tables and columns. They never delete or rewrite a row of
history, and the CI scanner refuses a migration that drops a table or deletes rows. So a release is taken back by
**forward fix**, not by undoing migrations:

1. Turn every loan repayment switch off (Admin > Financial Controls). With the switches off, the module's new code does
   nothing, so the previous behaviour returns.
2. If the code itself must go, deploy the previous build. The extra tables and columns stay in place; the older code does not
   read them. Do **not** run `dotnet ef database update` to an older migration: that would drop columns and lose history.
3. Fix forward in a new release, with a new additive migration if needed.

## Check the migrations

After a deploy, on the database:

```sql
SELECT MigrationId FROM __EFMigrationsHistory WHERE MigrationId LIKE '%LoanRepayment%' ORDER BY MigrationId;
```

The list must end with the release's last migration (see `docs/loan-repayment/certification/migration-controls.md`).
If one is missing, stop and call the technical lead: the app may be running code that needs a table that is not there.

## Never

- Never delete rows from the posting queue, the mirror of core banking's transactions, the approval history or the
  exception register to "clean up". They are the audit trail.
- Never reverse a confirmed posting to roll back a release. A confirmed posting is reversed only through the reversal
  process ([reversal.md](reversal.md)), for a reason about that posting.
