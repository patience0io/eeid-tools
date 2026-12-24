# Contributing

Thanks for your interest in Tools for Entra External ID. Bug reports, corrections, and focused pull requests are welcome.

## Before you start

- For anything larger than a small fix, open an issue first so we can agree on the approach.
- Read [docs/development.md](docs/development.md) for the build, the checks, and how the code is laid out.
- Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## Ground rules

These keep the tool safe for the tenants it changes:

- **Show first, then ask.** Every change is previewed and confirmed. A change to many people, or to the whole tenant, asks for the tenant's domain name.
- **Read again before writing.** Compare with what was shown, and stop if it changed.
- **Say what happened.** Report each person or setting as changed, left as it was, failed, or unsure. An answer that was lost is never reported as success.
- **Ask for the least access.** Each task lists the Graph permissions it needs, in the app and in [docs/permissions.md](docs/permissions.md).
- **Don't repeat Entra.** A feature belongs here when it is hard to do, or missing, in the Entra admin center.
- **No secrets or real data.** Checks and examples use made-up tenants and people. The content check looks for keys, tokens, and personal paths and addresses:

  ```powershell
  .\.github\scripts\Test-PublicContent.ps1 -Path .
  ```

Run every check before you open a pull request:

```powershell
.\tests\Run-Checks.ps1
```

## How changes reach a release

AI coding tools help build this project, and a person reviews every change before it is released.

Patience0 develops in a private repository and publishes reviewed snapshots to the public one. Your merged pull request is carried into that development, so the next snapshot and release include it.

## License

Contributions are accepted under the same license as the project, the [Microsoft Public License](LICENSE). By opening a pull request, you confirm that you wrote the change or otherwise have the right to submit it under that license.
