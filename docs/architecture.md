# Architecture

Codex Guardian separates data acquisition from decisions and presentation.

## Windows runtime in V1.37.1

The Rust executable owns the single-instance gate. One Win32 window owns a stable notification icon for the lifetime of the process, including while the panel host is visible. The UI thread receives background results through a channel. A read-only SQLite query finds recent rollouts. An incremental reader retains turn totals and file offsets. Quota reads use a time-limited stdio session with the installed Codex executable.

The desktop host starts the same executable in panel mode when the user opens a detail view or an event needs the managed services. Private pipes carry tray actions, acknowledgements, the last scoped observation and the low-quota latch. The panel host never registers its own icon when started by Rust. The panel host closes after the last visible panel, receipt and pending action finish. Exit codes 73 and 74 restore the widget or edge grip. An explicit quit closes both processes.

## Projects

- `CodexGuardian.Core`: domain records, monitor, predictor, and advisor.
- `CodexGuardian.Providers`: read-only quota sources and schema validation.
- `CodexGuardian.Storage`: sanitized JSONL history and notification-decision journal.
- `CodexGuardian.App`: Windows WPF widget, tray lifecycle, localization, and native/fallback notification presentation.
- `CodexGuardian.Cli`: safe provider diagnostics.
- `CodexGuardian.Tests`: unit and contract tests.

## Acquisition path

The WPF app uses a hybrid provider. Missing or expired startup data triggers one bounded read through the already running, signed-in Codex app-server; failures retry at most three times. Manual refresh requests one read. Validated results are cached in memory and merged per window with the local JSONL provider, while ordinary polling reads only local state. The diagnostic CLI deliberately retains the local-only provider.

## Failure policy

The system fails closed. A provider schema mismatch produces an unavailable state; it never re-labels a cached number as current. Storage failures do not interrupt live monitoring. Predictions require enough history and always expose confidence.

## Notification boundary

Core code decides whether a notification has value; the app only presents that decision. On supported Windows systems, Guardian uses the unpackaged Windows App SDK notification manager and action arguments parsed by a separately tested parser. If native notifications are unavailable or disabled by Windows, the app uses its local WPF fallback. Notification decisions are logged locally without prompts, responses, code, or filenames.
