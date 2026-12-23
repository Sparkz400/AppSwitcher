# 1.3.0 publication decision and verification scope

On 23 December 2026 the repository owner instructed that 1.3.0 be released once all checks are green. This authorizes publishing the open-source software with the limits below. It does not approve deployment on an untested workstation.

## Completed software checks

The application code merged as `6e5acad9581671407ed34a897dd1e9d69ee3b5eb` was checked locally on a Windows 11 development PC before the merge:

- 354 application tests, 38 browser/helper tests and 10,466 UI assertions passed.
- Process and recovery checks passed, including a restart of AppSwitcher while managed applications keep running.
- The release package was built from a clean commit; 23 installer checks and the check of all six release files passed. That package still carried version number 1.2.0; GitHub builds and checks the published 1.3.0 files itself.

One UI check (settings search focus) failed once during development and passed in every later run.

## Not checked

| Area | Remaining work |
| --- | --- |
| Workstation | Real displays, touch and gloves, kiosk exit, reboot with the new Windows sign-in start, power loss and a full shift. See the [workstation acceptance record](WORKSTATION_ACCEPTANCE.md). |
| Offline browsers | Chrome/Edge manual installation and the exact browser, profile and policy combination at a site. The extensions are unchanged since 1.2.0; real browsers were not retested. |

Windows packages are unsigned. Publication still requires green Windows verification and CodeQL on the exact `main` commit, matching checksums and build attestations.
