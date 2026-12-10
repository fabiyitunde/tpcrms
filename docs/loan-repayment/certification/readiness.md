# Production readiness assessment (CRMS-LR-020 gate G7, deliverable G)

Fill this in for the production environment before G7 is put forward. Each line links its evidence (an evidence-register
line, a document, a ticket). "Today" is what the CRMS has as built; the BOA column is for the bank's own operations teams.

| G7 item | Today in the CRMS | To confirm for production |
|---|---|---|
| G7-01 Configuration inventory | Settings live in `appsettings*.json` and environment variables; the loan repayment settings are `Servicing:*` (environment name, read-back, posting, release controls), `CoreBanking:*`, `Fineract*`, `Rhshf:*` | The production `appsettings.Production.json` (local, git-ignored) lists every one; `Servicing:EnvironmentName` names no test environment, so the release guard is active whatever `Servicing:ReleaseControls:Production` says (each app logs "Release guard ACTIVE: this is a production host" at startup) |
| G7-02 Secrets and credentials | Connection strings and API keys come from configuration, never the repository; portal keys and webhook signing keys rotate under their own switches | Who holds each secret, where it is stored, how it is rotated |
| G7-03 Integration endpoints | Core banking base URLs split between `/core/*` and `/core_banking/api/*`; RH-SHF callback URL | Production URLs and the TLS certificates |
| G7-04 Core banking and GL connectivity | `GET /api/health/connectivity` on the API; Admin > Diagnostics | A green run from the production host, recorded |
| G7-05 Monitoring dashboards | Posting queue, exception register, booking dashboard, servicing outbox health, portfolio | Who looks at them, how often |
| G7-06 Error alerts | Errors are logged (CloudWatch on the servers); the notification bell for staff hand-offs | Alarms on "CBS:" errors, Unknown postings older than an hour, reconciliation failures |
| G7-07 Reconciliation queues | Exception register with owners and SLA ages; cash suspense; booking reconciliation | Named owners per queue |
| G7-08 Background worker health | Posting worker, reconciliation, mixed repayment, grain offset, cash, corrections, portfolio and shadow comparison workers, each logging a line per pass | An alert if a worker logs nothing for a day |
| G7-09 Database backup | Not in the CRMS | Backup schedule and a tested restore |
| G7-10 Migration recovery plan | Additive migrations only, CI scanner, forward fix: `../runbooks/rollback.md` and `migration-controls.md` | Tried on a production-like copy |
| G7-11 Feature switch controls | Two-person switches, environment-bound, phases, G8 guard: `../runbooks/switch-change.md` | Who are the two people in production |
| G7-12 Incident escalation | `../runbooks/incident.md` | Names and phone numbers |
| G7-13 Financial support ownership | Owners listed in `../runbooks/incident.md` | Confirmed by Financial Control |
| G7-14 Audit retention | Audit log, approval history, switch history, gate history, evidence artefacts are never deleted by the CRMS | BOA's retention period and the archive plan |
| G7-15 Data protection | Identifiers masked on portal and exports; documents through signed links; data-protection keys in the database | Data protection officer's review |
| G7-16 Disaster recovery | Not in the CRMS | Recovery time and point objectives, tested |
| G7-17 Operational runbooks | `../runbooks/` (activation, switch change, rollback, unknown posting, reconciliation break, reversal, incident) | Each tried once on TEST, recorded in the evidence register |
