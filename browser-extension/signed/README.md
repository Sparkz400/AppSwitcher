# Firefox offline release

`appswitcher-firefox-1.2.0.xpi` is the Mozilla-signed, unlisted AppSwitcher Browser Bridge release 1.2.0, signed on 2026-12-05.

- Add-on ID: `browser@appswitcher.local`
- AMO add-on: `3115878`. Version page: https://addons.mozilla.org/developers/addon/3115878/versions
- SHA-256: `F08DFC251331FD5319BA918B5FA0B6ABF23C12D69E08BF1D8F5DAF4753C81D4E`
- Signing certificate: `CN=browser@appswitcher.local`, issued by Mozilla AMO Production Signing Service (`signingca1.addons.mozilla.org`). Both signature formats are present (`META-INF/mozilla.rsa` and `META-INF/cose.sig`).

Downloaded by the owner from AMO after signing. Every non-signature archive file matches the generated Firefox extension of this source byte for byte. It has not yet been installed in a regular Firefox profile for this record; Firefox verifies the signature cryptographically during installation.

The package builder selects the signed file matching `manifest.firefox.json`'s version by default and compares its complete payload against the generated Firefox extension before publishing. Changing extension source requires a new version and a newly signed XPI; do not edit this signed archive. The builder checks payload consistency and signature metadata; Firefox performs cryptographic signature verification during installation.

Copying this XPI into an offline release requires no store access or account on target machines. Updates are distributed with a new offline package; each Firefox profile installs the new file with **Install Add-on From File**.

## Earlier releases

1.1.0 (AMO file `5198435`, approved 2026-11-02, SHA-256 `FAC79D81477CC00F7FCE5C1E11C3C73AD4C755713D13CEE9BA6029D8FE81FE86`) was bundled until 1.2.0 replaced it. It remains in the git history.
