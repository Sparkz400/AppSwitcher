# Operations

## Configuration recovery

If saved settings cannot be read or validated, AppSwitcher opens a recovery screen before starting monitoring, kiosk enforcement or configured applications. Select a backup, enter that backup's administrator PIN if it has one, and review the confirmation. A successful restore keeps the original file under the data directory's `recovery` folder, outside automatic backup retention. The screen then asks you to close it and start AppSwitcher when ready; the restored startup and kiosk settings apply on that next launch. No automatic restart occurs during recovery.

Normal backup restoration in System shows the same configuration differences as import, including launch arguments, schedules, permissions and layouts. Argument values and PIN hashes are omitted from the comparison text. Current PINs remain in effect for a restore from an authenticated settings session. A backup changed after preview is rejected. A lost administrator session cannot authorize the restore. Backups use unique names, including multiple saves in the same second.

Startup recovery checks authenticate against the selected backup, because the current file may be unreadable. Application PINs control the AppSwitcher interface; they do not protect files from someone who can already modify that Windows user's data directory. Recovery copies can contain URLs, paths and PIN hashes: keep them within the user's existing Windows access controls and review them before sharing.

PIN verification rejects malformed or unreasonably expensive stored hash parameters. After three incorrect attempts, retries wait 2 seconds, increasing to at most 30 seconds. A successful login resets the delay; restarting AppSwitcher does not. PIN-setting/removal dialogs close on session expiry without applying changes.

These features extend the existing maintenance sections; no new permission role or background network service is introduced. The application remains WPF/.NET 10. Config version 11 preserves older settings, including managed website identities. Readiness checks and the global shortcut are off by default.

## Normal closes, restart and repeated launches

Closing a native application normally now shows **Stopped**, without increasing the crash counter or scheduling watchdog recovery. AppSwitcher retains handles for observed processes and reads their exit codes: zero is normal, a nonzero result is an unexpected exit, and unavailable evidence is treated as an unconfirmed stop. This follows the Windows exit-code convention; an application can define its own nonzero success codes, and a process killed with exit code zero cannot be distinguished from a successful close. A confirmed closed managed browser tab also becomes Stopped; an unavailable browser connection remains Recovering.

**System → Launcher → Restart AppSwitcher** saves valid pending edits and restarts only AppSwitcher. Managed applications keep running, and applications already closed remain closed, including entries configured for autostart. The replacement acknowledges startup and waits for the previous process to finish before acquiring the instance lock. Normal Exit keeps its existing managed-application shutdown behavior. Restart requires administrator access and is disabled while inputs are invalid or a save is running.

Starting AppSwitcher again restores and activates its existing settings/dialog window, or opens the launcher menu when no secondary window is open. It does not create another runtime. Activation uses a local pipe restricted to the same Windows user, session and elevation level; it does not bypass authentication or Windows foreground restrictions.

## Settings search, undo and controls

The settings sidebar search accepts English/German labels and common terms such as `watchdog`, `bildschirm`, `theme` and `firefox`. **Ctrl+F** focuses search; Enter opens the first match and Escape clears the query. Selecting a result opens the relevant section/tab and focuses its field where available. Administrator-only results are hidden from operators.

**Undo** restores pending configuration edits without stopping or launching applications. History is limited to 30 snapshots; a short typing or slider-drag burst is one edit. Saving or closing the editor clears that history. Invalid field input must be corrected before undo is available. The existing Save button still disappears when there are no pending changes.

Checkboxes, slider tracks/thumbs, dropdowns and context menus use the application theme, including disabled, checked, hover and focus states. Standard WPF control behavior and accessibility actions are retained. The floating launcher keeps its compact borderless presentation.

## Browser connection checks

The administrator **Browser connections** section lists Chrome, Edge and Firefox, configured/connected profiles, native-host status, extension versions and managed-website checks. **Set up / configure** opens the relevant website settings or setup instructions. It refreshes on opening or explicitly on request, with at most four profile checks in parallel; it introduces no background polling and never creates a tab during diagnostics.

In **Applications → General**, a website entry has **Check connection** and **Test switching to existing tab**. The check examines the native-host registration/files, selected profile connection and, when already owned, the tab identity. It does not reserve ownership or create a tab. The switch test restores and activates an existing owned tab, using the same identity validation as normal operation. Missing connections and ambiguous identity remain errors; they never cause a URL fallback. The expandable setup instructions and [browser guide](BROWSER_INTEGRATION.md) explain installation, profile pairing and session restore. The package includes the signed Firefox 1.2.0 extension; changed extension versions require new signing and validation.

## Display identity and layout recovery

Display choices show the Windows-provided name, resolution and primary-display marker. Some drivers report a generic name; the saved identity is still distinct. New explicit launcher/application monitor selections and newly captured layouts store the Windows monitor-device interface alongside the legacy monitor number. Reordering monitors therefore keeps the same identified display. Older configurations without an identity continue to use their saved index; select the intended display again and save to adopt identity-based selection.

If the saved display is absent or its identity is ambiguous, placement falls back to the primary display. The editor shows an unavailable selection and retains the saved identity, so reconnecting it can recover the original choice. Reopen the application/system settings section to refresh the available display list. Explicitly selecting another display replaces the saved identity; choosing automatic/no forced display clears it. Window policies detect changed target bounds, while saved layouts clamp windows inside the available work area. Native layout capture and restoration now consistently use native pixels; only launcher positioning converts to WPF coordinates.

Windows device-interface identity is not an immutable hardware serial number: a different connector, docking station, driver or remote session may expose a new identity. Review placement after those changes. Mirrored displays can share one desktop view and are not assigned an invented unique panel identity. See Microsoft's [monitor-device enumeration documentation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-enumdisplaydevicesw). Physical hot-plug, mixed-DPI and customer-screen qualification remain workstation checks.

## Setup checklist and attention filter

New configurations open the setup checklist after the existing administrator PIN flow. Existing users can open **Settings → Setup checklist** at any time. Its six steps link to the normal editors; the checklist does not turn on kiosk mode, launch applications or mark a workstation qualified. “Settings present” is not a successful connection test. Review applications, access/session timeout, optional browser pairing/workspaces, recovery copies and daily operation. Operator sessions do not expose setup or privileged destinations.

In **Monitoring**, **Needs attention only** shows crashes, restarting/recovering or unhealthy entries, unresponsive running applications and outstanding watchdog acknowledgements. It updates with live state and preserves the operator's allowed scope. Deliberately stopped applications remain available with the filter off. Maintenance controls remain visible in either view.

The browser connection overview now changes its recovery hint with the diagnosed fault. In particular, ambiguous tabs, duplicated profiles and an unreadable ownership journal require restoring the original identity or a known-good backup; repeatedly launching or creating another website entry is not a recovery step.

## Accessibility

AppSwitcher follows Windows high-contrast mode at startup and when the mode changes. Windows system colors replace the normal theme; the launcher becomes opaque with a visible outline and its decorative glow is hidden. The user's selected colors, opacity and glow remain saved and return when high contrast is turned off. List and menu selections have visible outlines, so selection is not communicated through fill color alone. System colors are [dynamic WPF resources](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/how-to-paint-an-area-with-a-system-brush), allowing the application to follow the user's palette.

Use Tab/Shift+Tab to move through controls, Space/Enter for actions and checkboxes, and Escape to leave popups/dialogs. PIN input supports digits and Backspace without exposing the entered digits in its display. Settings search opens and focuses its target control. Native UI checks verify accessible names/control patterns, keyboard operations and 44-pixel action targets in both languages and compact layouts.

Before deploying to an operator panel, test keyboard operation and visible feedback: launcher discovery, search and selection, PIN errors, save/restore confirmation, session expiry, scrolling, and all kiosk exit routes. Repeat with the intended gloves and panel scaling. The target workstations have no audio output; Narrator speech is optional follow-up work, not a release gate. Automated UI Automation checks and scaled renders do not certify physical touch accuracy or machine operation.

## Starting, stopping and schedules

**Start AppSwitcher when I sign in to Windows** (System → Launcher) adds the current user's Windows sign-in entry. It takes effect at once, follows the switch in Task Manager and is removed by the uninstaller.

**Close App** and **Stop all** ask an application to close and wait up to 10 seconds. If it stays open, for example because it asks whether to save, AppSwitcher offers **End now**; only that discards unsaved data. Scheduled stops, restarts and leaving AppSwitcher have nobody to ask: they still end an application that does not close within a few seconds.

Start, restart and stop times share one choice of weekdays. **Catch up a missed start** starts the application later the same day if AppSwitcher or the PC was off or asleep at the start time. It does not start again what AppSwitcher already started that day, does nothing after that day's stop time, and never catches up a start that fell into a maintenance pause.

An application can require several others under **Startup order & readiness**; they start first and stop last. If a watchdog restart fails, it is retried with growing delays until the restart limit is reached; then the watchdog stops and asks for acknowledgement.

## Timed maintenance

An administrator can select **Pause for 30 minutes** in **Monitoring**, or resume early. The countdown also appears in the launcher. This pauses automatic startup, watchdog recovery and scheduled launch/restart/shutdown. Manual actions, software health monitoring and kiosk enforcement continue.

The expiry and recent pause intervals are atomically persisted in `%LOCALAPPDATA%\AppSwitcher\maintenance.json`. AppSwitcher restarts preserve the remaining time. A scheduled action due during any retained pause interval is skipped, including after a restart or early resume; it is not replayed on resume. Autostart skipped during a pause is not replayed either. In-flight automatic operations receive cancellation; an OS/browser action already issued cannot be undone. A failed save is reported instead of claiming the pause was saved. An unreadable pause file produces a visible, bounded 30-minute fallback pause.

While AppSwitcher stays running, an unexpected stop observed during the pause is held for recovery when it expires. Existing watchdog acknowledgement and restart limits remain authoritative. An intentional stop through AppSwitcher retains its expected-stop behavior. An application that was already stopped before monitoring began is not assumed to have crashed.

## Readiness and workspaces

In **Applications → Startup**, select process/managed-tab presence, native window availability, or HTTP health success. HTTP uses the existing health URL in Recovery and accepts 2xx response headers without downloading the body. Readiness has a 1–600 second timeout, defaults to 30, and applies to already-running dependencies as well as new starts. A timeout blocks dependent launches without killing the process that did start. Existing launch delays and hooks remain available. The launcher appears before autostart readiness waits begin.

In **Layouts**, saving records the currently running applications, native window positions and an optional group. **Start workspace** resolves all members and dependencies before starting anything, reuses running applications, waits for readiness, then waits up to 30 seconds for saved native windows and restores their positions. Application IDs survive renames; old layouts still resolve names. Group membership is evaluated when starting. Missing applications/groups and dependency cycles fail visibly. Operator scope is checked for the entire plan and again during execution. A partial startup failure leaves successfully started applications running. Browser windows retain the existing restriction on native window-placement policies.

## Keyboard access and support reports

The launcher filter matches application and localized group names without changing the configured order or filtering the monitoring dashboard. Enter opens the first visible match; Escape clears the filter, then closes the menu. **System → Ctrl+Alt+Space** optionally registers a Windows hotkey to open the launcher and focus its filter. Conflicts are reported and the normal launcher button remains usable. The hotkey does not change authentication or operator scope and is unregistered when disabled or on shutdown.

Administrators can open **System → Preview support report**, review the exact JSON and save it locally. The report includes runtime versions, connected browser extension versions, process metrics, validation counts, application fault counters and a bounded list of structured audit event summaries. It uses report-local App/Profile labels. Names, identities, URLs, paths, arguments, credentials, raw logs and free-form event details are excluded by construction. There is no upload or automatic transmission. Session expiry closes the privileged preview and the save action rechecks administrator access.

## Performance behavior

- Native title matching first selects the executable name instead of scanning every process. Monitoring shares candidate discovery for one second, subscribes to process exits and periodically reconciles. PID birth times, executable paths and titles are revalidated. Control actions use fresh discovery; cached absence cannot authorize a new launch.
- Responsiveness probes run separately from process-presence/recovery checks, with at most four probes at once and no overlapping probe for the same target. Hidden telemetry probes run every five seconds; visible telemetry can refresh each second. Shutdown cancels queued probes and drains current probes.
- Resource telemetry runs every five seconds when visible or when memory thresholds need checking, otherwise every 30 seconds. Kiosk enforcement and window policy deadlines are unchanged. HTTP health checks are bounded to four concurrent requests, dispose responses and do not buffer response bodies; timeouts mark health unhealthy.
- The browser extension captures tabs once per snapshot and reads each Firefox session identity once, with eight concurrent identity reads at most. Events are coalesced, irrelevant title/favicon changes are ignored, disconnected snapshots are skipped, and a five-second reconciliation remains. Create/close/activation commands capture fresh state. Identity journals and duplicate-prevention rules are unchanged.

## Rendering and measurements

AppSwitcher renders in software, which keeps its private memory low (about 61 MiB on the development PC). To use the graphics card instead, add `"AppSwitcher.UseHardwareRendering": true` inside `runtimeOptions.configProperties` in `AppSwitcher.runtimeconfig.json`, then restart AppSwitcher.

Measure a target PC with `pwsh -NoProfile -File scripts/measure-performance.ps1 -TargetProcessId <AppSwitcher-PID>`. Recorded software checks are in the [validation record](VALIDATION.md).

## Settings and history behavior

Settings preview live. Save persists; Close offers discard; session expiry discards pending edits. Background pinning/position updates do not persist the editor's unfinished configuration. Empty restricted operator scope grants no apps; select **Allow all applications** explicitly for unrestricted operator management. Rollback from schema 13 requires a pre-upgrade configuration backup as well as the older binary.

Lifecycle scripts should wait for their child work before returning. Cancelling a running hook stops its process tree; a service intentionally detached by an already completed script is outside that lifetime. Audit and crash CSVs rotate at 16 MiB and retain five numbered archives. Export older history before rotation if longer retention is required. The audit log records who started, stopped or acknowledged an application, and every scheduled action.
