# Observability

Logging / metrics / tracing port abstractions.

- `IFileAnalysisAuditAlerts` reports a rollback with `Failed` and an unknown commit outcome with `CommitUnconfirmed`. Send either alert only after the transaction executor returns or throws.
