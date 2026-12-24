# PostProcessing

Thumbnail / metadata / scan post-processing pipeline tests.

- `ConsumerGroupTests.Analyses.cs` checks [step 6 of the consumer group ADR](../../../docs/adr/consumer-group-execution.md#같은-파일의-병렬-실행-검증): one worker scans and extracts the same file in parallel, and quarantine, restart, scan disabling, and misrouted messages stay within one group. The scanner, extractor, and thumbnail generator are stand-ins that the test starts and releases. It also checks that a malicious verdict leaves exactly one system audit across duplicate deliveries, that a rejected audit rolls the verdict back and raises an alert, and that thumbnails use the applied metadata while a newer metadata execution is pending, running, or failed.
