# Releasing

Tools for Entra External ID follows the same model as Patience0's PKI Foundry.

## Where the source lives

Patience0 develops in a private repository and publishes reviewed snapshots, without history, to the public one. Merged contributions are carried back, so the two stay the same. Files marked `export-ignore` in `.gitattributes`, such as working plans, never leave the private repository.

## Version

The version is in one place, `<Version>` in `Directory.Build.props`. The app, its error details and the file properties read it from there.

- **0.x** was the public preview.
- **From 1.0,** a feature has passed on a real tenant, carries a Preview tag that says why not, or is named under [What is and isn't tested](../README.md#what-is-and-isnt-tested).

## Before each release

- [ ] `CHANGELOG.md` has exactly one nonempty section for `<Version>`. Use `## [1.0.0] - 2026-12-24` or simply `## [1.0.0]`. CI and Release check the same notes. Dates are optional.
- [ ] `.\tests\Run-Checks.ps1` passes
- [ ] `.\.github\scripts\Test-PublicContent.ps1 -Path .` finds nothing
- [ ] Features that changed were tried on a test tenant
- [ ] [Account Portal](https://github.com/patience0io/eeid-tools-account-portal) and [SSO Test App](https://github.com/patience0io/eeid-tools-sso-test-app) are public under these exact names. The app, guides and scripts link to them, and the names are set in `src/Companions.cs`
- [ ] The public SSO Test App has `Start-TestAppLocally.ps1`, `Deploy-TestAppToAzure.ps1` and `Remove-TestApp.ps1`. **Test user sign-in** shows commands that use them
- [ ] [Third-party notices](../THIRD-PARTY-NOTICES.md) match the libraries in the build
- [ ] The guides and pictures match the app, and [What is and isn't tested](../README.md#what-is-and-isnt-tested) is up to date
- [ ] Someone who doesn't know the app can start it and connect with only the [README](../README.md)

## Release process

Each source snapshot includes only reviewed files and a source identifier. Contributions are merged on the public repository, then ported back into development before the next snapshot.

Only a manual dispatch of [Release](../.github/workflows/release.yml) from the public repository's main branch can create a draft. Merging a PR runs CI and cannot trigger signing. A maintainer must configure a protected GitHub environment called `release` with a main-only branch policy, an approval requirement and an Azure federated identity scoped to that environment.

1. Verify the main commit and its successful CI run. Choose **Actions → Release → Run workflow**, select main and enter the exact version without a leading v. Missing, empty or duplicate notes, existing tags or drafts, and a changed main commit stop the process.
2. Review the commit and build results before approving the signing job. The build checks the Windows x64 runtime files against the selected runtime packs, records a manifest and runs the isolated installer tests. The protected job verifies the transferred artifact and prepares the Inno uninstaller.
3. Azure Artifact Signing signs the app EXE, DLL and uninstaller. Inno embeds that uninstaller into Setup, then Azure signs Setup. The job checks the publisher and timestamps, verifies portable startup and attests both final downloads. The draft includes both files and `SHA256SUMS.txt`.
4. Complete the checks below. Publish the draft manually after verification. From then on, installed copies from 1.2.0 say that it is out. If it fixes a security problem, add a heading `### Security` to its part of the changelog: the app then says **Security update available**, also to people who skipped that version. Versions starting with `0.` are prereleases. If anything fails, leave the draft unpublished and investigate before retrying.

## Verify a download

Download the desired asset and `SHA256SUMS.txt` into an empty folder. Adjust the filename for your version. Use GitHub CLI to verify provenance.

```powershell
$file = 'EeidTools-1.2.0-Setup.exe'  # or EeidTools-1.2.0-Portable.zip
$hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
if ("$hash  $file" -notin (Get-Content SHA256SUMS.txt)) { throw 'Checksum mismatch' }
gh attestation verify $file --repo patience0io/eeid-tools --signer-workflow patience0io/eeid-tools/.github/workflows/release.yml
if ($LASTEXITCODE) { throw 'Provenance check failed' }
```

Check **Properties → Digital Signatures** on Setup and the extracted `EeidTools.exe` and `EeidTools.dll`. Expect valid timestamped Patience0 signatures. Microsoft libraries retain their original signatures. Embedded templates are part of the signed application. Tenant-specific PowerShell files saved later are unsigned. Review each generated file before running it.

## Before publishing the draft

- Verify both assets against the checksums and provenance. Add `--source-digest <approved-public-commit>` to each attestation check. Confirm the draft targets that exact SHA.
- On clean Windows 10 and 11 x64 machines without shared .NET, test portable extraction, setup for each scope and silent deployment. Verify the installed uninstaller's signature, shortcuts, Installed Apps entry, repair and uninstall. Test with another administrator's credentials and with an active PowerShell tab.
- Test an upgrade from the previous signed version. Check retained versions, downgrade refusal and preservation of saved profiles and scripts. See [installation](installation.md).
- Test PowerShell 7.4 or later and a lab tenant. Confirm that new features have been tested, are marked Preview or are named in the README as not tested yet. Review the actual bundled runtime version and notices when rebuilding for servicing updates.
