# Public roadmap

AppSwitcher 1.3.0 uses unsigned stable Windows distribution with no paid signing requirement. Its [publication decision](docs/RELEASE_ACCEPTANCE_1.3.0.md) records completed software verification and remaining deployment limits. This roadmap distinguishes software maintenance from work that requires real workstation access. Priorities are intentions, not delivery dates. Bugs and private security reports can change the order.

## Current foundation

- Versioned offline ZIP, per-user installer, checksums, SPDX inventory, dependency notices and rollback guidance.
- Windows application, browser, native UI, recovery and installer checks.
- Protected pull requests, C#/JavaScript CodeQL, secret scanning and push protection.
- Weekly grouped dependency proposals, signed build records and automated publication of immutable verified releases.
- [Contribution guidance](CONTRIBUTING.md), [support](SUPPORT.md) and [community expectations](CODE_OF_CONDUCT.md).

## Next priorities

| Priority | Work | Completion evidence / dependency |
| --- | --- | --- |
| High | [Representative workstation acceptance #9](https://github.com/Sparkz400/AppSwitcher/issues/9) | Target displays, keyboard/visible focus, visual feedback without sound, touch/gloves, kiosk recovery, reboot/power interruption and sustained workload; requires a workstation owner. |
| Optional | [Narrator speech validation #10](https://github.com/Sparkz400/AppSwitcher/issues/10) | Spoken English/German screen-reader results remain unverified. Final workstations have no audio output, so speech testing is outside this release scope; keyboard checks remain required under workstation acceptance. |

CI does not close hardware acceptance. Checksums do not mean publisher signing. Follow each issue for its current state; report a concrete defect separately instead of expanding a broad checklist indefinitely.

## Start contributing

The initial documentation tasks are covered by [troubleshooting](docs/TROUBLESHOOTING.md) ([#13](https://github.com/Sparkz400/AppSwitcher/issues/13)) and the [keyboard reference](docs/KEYBOARD.md) ([#14](https://github.com/Sparkz400/AppSwitcher/issues/14)). Small, reproducible corrections to these guides are welcome.

See all [good first issues](https://github.com/Sparkz400/AppSwitcher/labels/good%20first%20issue) and [help wanted](https://github.com/Sparkz400/AppSwitcher/labels/help%20wanted). Comment on an issue before a substantial contribution so others can coordinate. Maintainers review scope and evidence; there is no guaranteed response time.

## Propose later work

Cross-platform support, automatic installation of updates, publisher signing, browser-store distribution and a stable-release support commitment are not planned. Use a [feature request](https://github.com/Sparkz400/AppSwitcher/issues/new?template=feature_request.yml) to explain a concrete operator need and deployment constraints. Preserve the offline installation and explicit update/rollback model when proposing distribution changes.
