# Observability

Metrics, tracing, structured log sinks.

- `FileAnalysisAuditAlerts` counts rollbacks (`file_analysis.audit.failures`) and unknown commit outcomes (`file_analysis.audit.commit_unconfirmed`) separately on the `CloudSharp.Audit` meter. It writes an Error log at most once per file, audit kind and outcome in five minutes.
