# Security policy

## Reporting a vulnerability

Please report security problems privately, through GitHub's **Report a vulnerability** button on the repository's Security tab. Do not open a public issue.

A useful report includes the app version, what you did, what happened, and the smallest steps that reproduce it. Never send access tokens, passwords, certificates with private keys, or data about real customers. A test tenant with made-up people is enough.

This is a small open-source project maintained on a best-effort basis. We aim to acknowledge a report within a week and to agree on a disclosure date with you. Fixes are released in the next version. Older versions are not patched.

## What the app does and does not do

The app runs on your computer and signs in to your tenant with your own account, through Microsoft's sign-in library. It can only do what both your account and the permissions you granted allow. It keeps no password or token on disk, and it sends nothing to Patience0. See the [threat model](docs/threat-model.md) for details.

Scripts that it saves run in PowerShell under the account you sign in with there. Read them first.

## In scope

- A change that is sent without being shown and confirmed first, or that reaches another tenant than the one shown
- A change that goes beyond what the confirmation says
- An access token, password, or client secret written to a file, a log, or a saved script
- Input from a CSV file, a snapshot, or a tenant that runs as code in the app, a saved script, or a spreadsheet
- A saved script that does something else than its preview shows, or that skips its tenant check

## Out of scope

- An administrator doing what their role allows
- Changes that Microsoft makes to Entra or to Graph preview features
- Unsigned development builds
