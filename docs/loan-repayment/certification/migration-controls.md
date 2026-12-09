# Migration controls (CRMS-LR-020 §16, MIGCTL)

## Inventory and order

The loan repayment migrations, in the order they apply (all additive):

| Order | Migration | Wave |
|---|---|---|
| 1 | `20261205054146_LoanRepaymentWaveA1` | A |
| 2 | `20261205063056_LoanRepaymentWaveA2` | A |
| 3 | `20261207002504_LoanRepaymentWaveA3` | A |
| 4 | `20261207010717_LoanRepaymentWaveA4` | A |
| 5 | `20261207061452_LoanRepaymentWaveB1` | B |
| 6 | `20261207074118_LoanRepaymentWaveB2` | B |
| 7 | `20261207134547_LoanRepaymentWaveC2` | C (there is no C1) |
| 8 | `20261207161355_LoanRepaymentWaveC3` | C |
| 9 | `20261208151228_LoanRepaymentWaveD1` | D |
| 10 | Wave E (to be generated at integration) | E: release gates, evidence register, shadow records, switch phase columns |

## Controls and how each is met

| Control | How it is met |
|---|---|
| Compatibility with existing tables | Only new tables and new nullable columns; existing columns are not changed or renamed. Enums are stored by name and members are only added |
| Production-like staging test | Each wave's migration is applied on TEST first; `../test-environment-checks.md` lists the checks per wave |
| Indexes and unique constraints | Every duplicate the issues forbid is a unique index (one facility per case and cycle, one instruction per source, one reversal per transaction, one activation per historical loan, one gate per code/programme/environment, one run per bundle fingerprint, one shadow record per source) |
| Audit preserved | History tables are append-only; nothing deletes them |
| No historical balance rewriting | No migration updates a confirmed posting, a mirrored core banking transaction or a balance. Back-fills only fill columns that have no value |
| No automatic activation | Migrations never turn a switch on; the seeder registers new switches off and never touches one already set |
| Rollback or forward fix | Forward fix (`../runbooks/rollback.md`). Undoing a migration is not used: it would drop columns and their history |
| Evidence recorded | After each deploy, the `__EFMigrationsHistory` list is recorded in the evidence register against MIGCTL |

The CI step `scripts/check-destructive-migrations.sh` refuses `DELETE FROM`, `TRUNCATE`, `DROP TABLE` and `DropTable(` in an
`Up()`. It does not catch `DropColumn`, so every generated migration is also read by eye before it is committed.
