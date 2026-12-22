# Security Policy

## Supported Versions

DevMaster targets Windows 10 (build 19044+) and Windows 11 on .NET 10.

## Security Model

- **No silent mutations**: Installations, updates, and command executions require explicit user approval.
- **Structured command execution**: Child processes use `ProcessStartInfo.ArgumentList` without shell command concatenation (`UseShellExecute = false`), bounded output, timeouts, and Windows Job Object process-tree cleanup.
- **Path validation**: `PathGuard` prevents directory traversal and skips unsafe reparse points during project discovery.
- **Redaction**: `SensitiveDataRedactor` scrubs tokens, passwords, and connection strings from logs and diagnostic output.

## Reporting a Vulnerability

Please report security issues privately to the repository maintainers with reproduction steps and affected versions. Do not open public issues for unpatched security vulnerabilities.
