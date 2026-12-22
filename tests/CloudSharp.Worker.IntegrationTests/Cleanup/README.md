# Cleanup

Trash / quarantine / expired grant cleanup tests.

- `ConsumerGroupTests.Trash.cs` runs TR-06 and TR-08 through the real worker host: waiting for an earlier operation, partial restore, a failed purge and its retry, and rejecting the previous attempt after a takeover. Only the storage deleter is a stand-in.
