## 0.0.9.7
- Added a read-only Hardware Info page, live CPU/GPU throttle status, draggable fan curve nodes with cross-fan assist, and selectable power/temperature/fan trend charts.
- Added direct ACPI bridge transport, 4095 W PL1/PL2 ceiling with Intel DTT detection, legacy fan telemetry, and automatic firmware fan fallback on disconnect.
- Reorganized the install layout under `app/` and `shared/` with a native launcher, unified UI spacing and logs, and improved tab-switch and tray-restore responsiveness.

## 0.0.9.6
- Added legacy WMI fallback support for Fn hotkeys, battery charge limits, fan telemetry and manual control, touchpad/camera toggles, and power modes.
- Added keyboard power-on backlight toggle, non-HID light bar support, refined capability detection, and legacy integer-fan fallback.
- Improved Fn hotkey reliability after cold boot, resume, and conflicts with other hotkey services.

## 0.0.9.5
- Reorganized hardware support into cleaner transport, compatibility and device backends with unchanged capability-based feature gating.

## 0.0.9.4
- Hardened background core communication with timeouts and automatic recovery so stalled hardware requests never freeze the UI.
- Kept trend history recording while the window is hidden, preserved history across pauses and added suspend, resume and power-mode markers to trend charts.
- Improved fallback sensor reliability with retry backoff, stall recovery and cache refresh after resume.

## 0.0.9.3
- Split background hardware control into a resident native core service while keeping windows, tray, OSD, and hotkey actions in the UI.
- Closing to the tray now releases the main window and restores the last page, placement, and maximized state on reopen, including mixed-DPI displays.
- Hardened fan scheduling and safety (re-asserting dropped manual duty, safe firmware release on suspend/exit) and refined lock-key and high-DPI OSD rendering.

## 0.0.8.2
- Fixed cooling capability gating, stale page state, duplicate event subscriptions and OSD cleanup issues.
- Hardened Control Center uninstall/cleanup safety, fan-curve input bounds and portable build/test cleanup scripts.

## 0.0.8.1
- Added full-color SVG icon support alongside existing monochrome and OSD icons.
- Switched UI typography to bundled Source Han Sans 2.005R (CN and TW variable subsets) with improved alignment, weight balance and consistent font switching across languages.

## 0.0.8.0
- Unified vector icons and refined layout alignment, slider visuals, and card proportions.
- Eliminated dialog open flash, fitted windows to their content, and kept rounded borders sharp at fractional DPI scaling.
- Upgraded OSD to anti-aliased per-pixel transparency with accurate high-DPI sizing, unified runtime efficiency policies, and fixed an About page theme crash.

## 0.0.7.7
- Clicking the display model pill now shows EDID details (panel ID, size, resolution, pixel density, gamma, and input).
- Expanded temperature and power telemetry with per-core CPU temps, GPU hotspot/VRAM, dual NVMe sensors, Intel ME firmware info, and multi-domain live power tiles.
- Matched light-bar preview spacing and corner radius to the keyboard preview, and greyed out disabled color pickers immediately.

## 0.0.7.6
- Flattened keyboard and light-bar previews with a compact light-bar height and smooth lighting animations.
- Added subtle Fluent transitions respecting Windows animation settings, softened the light theme palette, and unified disabled color picker styling.
- Generalized the Dashboard GPU activity panel for integrated, discrete, and hybrid GPUs, filtered implausible GPU power spikes, and polished title-bar and sidebar alignment.

## 0.0.7.5
- Fixed changelog window wrapping and moved VRAM usage below VRAM clock on the Dashboard.
- Kept GPU fans at full duty when software curves are active and discrete GPU temperature is unreadable.
- Completed per-key Fn highlight and added Fn touchpad, backlight, camera, fan, airplane, and display key events with legacy BIOS keyboard fallback.

## 0.0.7.4
- Streamlined hardware capability controls, improved diagnostic logging and started Fn hotkey monitoring only while active.

## 0.0.7.3
- Bundled the .NET 11 runtime as self-contained files; setup supports `/quiet` and `/silent` without a separate .NET install.
- Changed Chinese language codes to `zh-Hans` / `zh-Hant` with settings migration and legacy `--lang` compatibility.

## 0.0.7.2
- Added one-shot fan dust cleaning (about 60 seconds, stoppable) that restores the previous fan mode.
- Added PCIe ASPM power-plan control: Performance/Entertainment 1, Quiet/Power saving 2, with Off selectable.
- Disabled the airplane hotkey when no wireless adapter is present and cleared the firmware hotkey flag where supported.

## 0.0.7.1
- Added basic legacy EC platform support (CPU/GPU temperature, fan telemetry, and Auto/Max fan control) via signed PawnIO.
- Legacy EC platforms expose only detected fan channels and hide unsupported curves, power modes, and GPU switching.

## 0.0.7.0
- Added basic legacy WMI platform support for older Control Center 2.0 systems: power modes, fan telemetry and 4-point curves, and legacy single/3-zone/white keyboard lighting.
- Installer hardware detection now supports legacy platforms while still verifying PawnIO installation.

## 0.0.6.4
- Added a dashboard GPU selector for systems with an integrated GPU and one or more discrete GPUs, including dual-GPU models; each adapter reports its own temperature, clocks, VRAM, power and usage when available.
- Label the CPU fan row Fan 1 and split GPU fan readouts on three-fan models into Fan 2 and Fan 3, hiding GPU fan rows on single-fan and integrated-only systems.
- Keep the GPU adapter name on one line so the GPU card no longer leaves an empty row between the name and the first metric.

## 0.0.6.3
- Moved process power throttling, memory trimming, idle-time and AC-power checks into the native Rust core.

## 0.0.6.2
- Fixed the main-window border, title-bar spacing, caption hover state, OSD size/shape and centered lock glyphs, tray shape and original sidebar/tray icons.
- Fixed theme-following colors, control states, text clarity, high-contrast resources and dialog sizing.
- Unified Settings control widths and fixed Chinese label clipping.
- Reduced tray memory use and unused package files; installer upgrades now clean obsolete files.
- Fixed high-DPI window sizing and removed redundant navigation tooltips.

## 0.0.6.1
- Fixed startup, packaging and page loading issues after the WinUI 3 migration.
- Restored the original window sizing, control styling, navigation, spacing and theme switching.
- Fixed title bars, tray menus, dialogs, dropdowns and system-information layout.
- Fixed OSD sizing, positioning, opacity and borders.
- Fixed GPU power-limit capability detection, lighting previews, sliders and fan curves.

## 0.0.6.0
- Migrated the UI from WPF to WinUI 3 while preserving existing features and localization.
- Slimmed down installer components.

## 0.0.5.28
- Preserve battery health readings above 100% instead of clamping them to 100%.
- Resume an active software fan curve automatically on launch, reboot and resume when the saved Custom profile and controller state still match.

## 0.0.5.27
- Improved keyboard focus visuals, accessibility labels, and disabled-control hints across pages and dialogs.
- Importing fan curves now loads them into the editor for review before writing to hardware; exporting saves the currently displayed curve.
- Previewing OSD no longer implicitly enables it, opacity saves after interaction finishes, and ACPI device errors are distinguished from unknown driver versions.

## 0.0.5.26
- Refined typography with regular weight for numeric inputs and metadata, crisp ClearType rendering, and slightly enlarged default window sizes.
- Removed trailing ellipses from fan curve import/export buttons.

## 0.0.5.25
- Preserved window size on language switch, separated GPU activity from adapter details, and kept readable internal display info visible when read-only.
- Reordered fan curves above live fan readings and live power above power limit editors; separated Control Center profile import from cleanup.
- Improved light-bar breathing preview, sped up in-place upgrades by skipping slow file-lock scans, and released audio/microphone endpoints cleanly after volume changes.

## 0.0.5.24
- Added per-core-class CPU core unparking toggles and preserved verified fan selections and curves across updates.
- Displayed per-channel fan RPM/duty, separated live power from limit editors, and kept custom charge thresholds inside the Custom section.
- Aligned control widths and spacing across pages, kept unavailable display/keyboard controls visible but disabled, and separated register-only power readings.

## 0.0.5.23
- Allowed direct application of saved Custom/Max fan modes with per-channel duty verification and software-curve fallback on controllers without mode readback.
- Switched dynamic processor state and core unparking to toggles, enabled direct PL1 time input in seconds, and kept power modes ordered consistently across Dashboard and tray.
- Added click-outside editing commit for numeric inputs, separated lighting summary from controls, and preserved firmware-reported mainboard names.

## 0.0.5.22
- Distinguish saved fan modes from live firmware confirmation and active control. Recheck Custom mode in Cooling to apply locally saved curves.
- Show a single processor group when Windows reports one core class. Keep sensor readings available without power limit controls.
- Center GPU management after the process list loads. Reflow narrow pages and hide unused controls and dividers.
- Show the board model above PCH temperature when available. Disable Turn off separately for a dark keyboard or light bar.

## 0.0.5.21
- Align PL1, PL2, timing and power readings. Gray hints in empty fields are not saved.
- Apply EPP and frequency edits per section without copying settings across core types. Show plugged-in and battery values and keep mixed states distinct from presets.
- Hide the color picker for random effects and restore the custom palette when switching back.
- Open the installation folder directly. Manual checks and the release page remain available when automatic checks are off.

## 0.0.5.20
- Use icons and keyboard navigation in the tray menu. Only supported power modes appear, and an unreadable mode is left unchecked.
- The tray tooltip shows unknown power and fan modes instead of assuming Entertainment or Auto.

## 0.0.5.19
- Check native library compatibility once before using the shared hardware rules.

## 0.0.5.18
- Extend offline previews to cover white backlight levels, RGB zones, missing devices, per-class sliders and mixed AC/battery settings.

## 0.0.5.17
- Keep tray samples separate from foreground readings. Skip sleeping GPUs without interrupting NPU sampling, and distinguish idle counters from missing data.

## 0.0.5.16
- Ordinary fan control no longer queries Task Scheduler. An update still needs a verified recovery task before retaining a manual override. Successful takeover prevents a delayed release.
- Check the live fan mode on resume. A cached power profile alone cannot trigger a mode change. Keep active cooling at normal priority in the tray.

## 0.0.5.15
- Keep incomplete saved curves out of automatic control. Recover only the affected channels in Cooling.
- Edit curves by physical fan slot. An incomplete table blocks editing and active control instead of offering software-only curves. Report failed releases.

## 0.0.5.14
- Run each fan on its own curve. When all discrete GPUs sleep or are disabled, use CPU temperature for GPU fans. Conflicting sleep states or stale samples stop active control and trigger a firmware release attempt.

## 0.0.5.13
- Preserve classic fan endpoints and unchanged duty bytes. Check the live Custom mode before writing curves and stop mode changes if manual control cannot be released.

## 0.0.5.12
- Add separate AC and battery sliders and numeric inputs for each core class. Show both values when processor state or core parking is mixed.
- Compare saved DCHU limits, firmware reports and read-only register values in one card.

## 0.0.5.11
- Recheck the DCHU profile or Windows plan before writing. Verify changes and any recovery at the same source. Report local save failures separately from a verified DCHU write.

## 0.0.5.10
- Apply and reset keyboard and light bar settings independently. Preview the actual white backlight steps.
- Check changed cache fields and try to restore previous bytes and commands on failure. This does not verify physical light output.

## 0.0.5.9
- Match battery readings by device. Keep missing values unknown and display health even without a percentage.

## 0.0.5.8
- Verify charge protection on the original channel. If only the switch is confirmed off again, report the original thresholds as unverified. Keep buffer-only thresholds read-only.

## 0.0.5.7
- Keep Windows event notifications until direct Fn events are ready. Retry failed enable and readiness checks on reconnection.

## 0.0.5.6
- Shared short-lived fan telemetry buffer reads (< 75 ms), clearing cache on writes and sleep/resume so failed commands never block recovery writes.

## 0.0.5.5
- Keep saved curves when a table read is incomplete and preserve settings for unconfirmed features. Restore per-mode curves when switching back from a classic table.

## 0.0.5.4
- Detect physical fans separately from writable tables. Distinguish legacy three-zone RGB from modern four- to six-zone keyboards and check each HID device separately.
- Require a valid cached RGB timer setting as a compatibility hint, not a live timer reading.

## 0.0.5.3
- Install only detected ACPI bridges. Check the bound PawnIO version and retire verified, unused older packages.
- Apply the final Start with Windows checkbox once per install or upgrade. Check task ownership and try to undo a task change if saving fails.

## 0.0.5.2
- Verify Control Center ownership before shielding. Restore only unchanged entries parked by COC and retry pending restores at startup with the shield off.
- Cancel cleanup if importing or saving fails. Keep startup backups and settings if no installation matches or removal cannot be confirmed.

## 0.0.5.1
- Keep preview settings in memory and logs separate. Safe-mode diagnostic ZIPs include only a simulated report, capabilities and telemetry.
- Keep the previous profile on save failure. Warn when a change was applied but its preference was not saved.

## 0.0.5.0
- Use a single version for the app and installer and check it against all three changelogs.

## 0.0.4.5
- Added brightness-only support for single-color white-backlit keyboards.
- Re-enabled Fn key events and ACPI listeners after startup, reconnect, and system resume, and hardened native buffer handling.

## 0.0.4.4
- Added Control Center 3.x compatibility fallbacks for capability flags, classic 4-point fan curves (read-only EC endpoints), and legacy charge thresholds.
- Added battery health classification (Good, Degraded, Replace) and moved legacy fan/battery rules into the native core.
- Added hardware-change detection on startup to migrate saved profiles and reset unsupported settings with a notice.

## 0.0.4.3
- Added battery manufacturer, device name, serial number, chemistry, and wear details, grouped cleanly by category.
- Added a VRAM clock display mode toggle (chip vs. effective rate) with normalized NVIDIA readings, and unified memory usage/capacity snapshots.
- Switched to the bundled full-featured hardware library and renamed the LibreHardwareMonitor fallback to GPU Sensor Enhancement.

## 0.0.4.2
- Derived processor max-frequency limits from CPU turbo ratios with separate P-core and E-core rows on hybrid CPUs, hiding the control when unavailable.
- Read EPP ranges from the active Windows power plan and applied EPP across all processor core classes.
- Required administrator elevation consistently across app, installer, and probe tools, and unified trend card headings and compact power-limit tables.

## 0.0.4.1
- Restored pre-sleep power and fan modes after resume if firmware reset them.
- Added Windows power-plan processor maximum frequency control and improved legacy keyboard capability probing.

## 0.0.4.0
- Anchored the OSD to the active display work area and followed resolution and DPI changes.
- Preserved the maximized state when restoring the main window from the tray.
- Verified Control Center shield and cleanup results and showed specific failure reasons.
- Prioritized LibreHardwareMonitor GPU power sensor names and skipped NVIDIA probes while the dGPU sleeps.

## 0.0.3.41
- Restored GPU memory temperature on the NVML telemetry path and fixed airplane mode access from the UI thread.

## 0.0.3.40
- Hardened native boundary validation, privileged path resolution, Control Center cleanup safety and local file handling, and fixed process output, COM and resource-lifetime edge cases.

## 0.0.3.39
- Moved battery capacity, health and status derivation plus manufacture-date decoding to the Rust native core.

## 0.0.3.38
- Moved light bar state/command planning, uninstall command normalization and power-mode hardware mapping to the Rust native core.

## 0.0.3.37
- Moved internal display mode filtering/sorting, GPU performance counter PID/LUID matching and keyboard scan-code mapping rules to the Rust native core.

## 0.0.3.36
- Moved GPU adapter name normalization and vendor/model classification rules to the Rust native core.

## 0.0.3.35
- Moved keyboard lock/swap policy decoding and package request encoding to the Rust native core.

## 0.0.3.34
- Moved Control Center process/path/product matching rules to the Rust native core.

## 0.0.3.33
- Moved power-mode availability and cycle ordering rules to the Rust native core.

## 0.0.3.32
- Moved battery charge-mode decoding and policy validation to the Rust native core.

## 0.0.3.31
- Changed the OSD display duration control from a slider to a dropdown selector with the 2-second default marked.

## 0.0.3.30
- Anonymized safe mode: synthetic model, board, CPU/GPU names, BIOS, serial and UUID values are used and the real settings snapshot is not exposed.

## 0.0.3.29
- Deferred WPF theme and control resource dictionaries until a window or dialog is shown, reducing tray-only memory use.

## 0.0.3.28
- Moved ACPI bridge signature handling, hardware environment evaluation and component-health rules to the Rust native core.

## 0.0.3.27
- Optimized trend history decoding to write directly into caller buffers without temporary allocations.

## 0.0.3.26
- Moved NVIDIA telemetry and power-limit output parsing to the Rust native core.

## 0.0.3.25
- Moved release version and tag rules to the Rust native core.

## 0.0.3.24
- Hardened external URL opening, profile cache and avatar handling, and response size limits.

## 0.0.3.23
- Fixed resource and COM handle leaks and lifecycle races found in a memory and robustness audit.

## 0.0.3.22
- Lowered process priority and enabled EcoQoS while hidden in the tray, restoring normal priority when the window is shown.

## 0.0.3.21
- Deferred main window and OSD creation until first use and limited telemetry refreshes to the visible page.

## 0.0.3.20
- Polled independent telemetry groups concurrently to shorten each update without increasing background polling.

## 0.0.3.19
- Added a tray hover status tooltip with the active mode, CPU and GPU temperature/power, and fan speed.

## 0.0.3.18
- Read NVIDIA telemetry through NVML with nvidia-smi fallback and replaced sc.exe service cleanup with native SCM calls.

## 0.0.3.17
- Moved EC fan telemetry decoding and temperature plausibility filtering to the Rust native core.

## 0.0.3.16
- Moved power limit decoding, GPU switch rules and power-limit validation to the Rust native core.

## 0.0.3.15
- Audited the Rust core and optimized CRC32, fan curve evaluation and per-key matrix handling.

## 0.0.3.14
- Moved keyboard lighting encoding and light bar rules to the Rust native core.

## 0.0.3.13
- Moved fan mode rules, slot selection, duty packet encoding and tachometer conversion to the Rust native core.

## 0.0.3.12
- Moved fan table validation and curve-to-table encoding to the Rust native core.

## 0.0.3.11
- Moved trend history record encoding and decoding to the Rust native core.

## 0.0.3.10
- Moved fan control smoothing, hysteresis, thermal guard and slew limiting to the Rust core.

## 0.0.3.9
- Prefer the EC temperature package over ACPI WMI queries and skip unnecessary thermal-zone probing at startup.

## 0.0.3.8
- Keep fan control continuous across app updates and restore firmware control on uninstall.

## 0.0.3.7
- Let lighting previews animate at full compositor frame rate while their page is active and foreground.

## 0.0.3.6
- Replaced per-instance GPU Engine performance counters with a single PDH query to reduce CPU usage.

## 0.0.3.5
- Keep LibreHardwareMonitor as an optional fallback for GPU sensors not reported by NVIDIA or Windows.
- Avoid probing GPU Engine counters during startup and defer NPU usage sampling.

## 0.0.3.4
- Moved DCHU packet validation and payload hashing to the Rust native core.

## 0.0.3.3
- Reduced memory and CPU use with lazy page creation and paused hidden-window polling.
- Cached NVIDIA, LibreHardwareMonitor, thermal and WMI readings and throttled background scans.

## 0.0.3.2
- Moved fan curve calculation to the Rust native core.

## 0.0.3.1
- Split DCHU protocol, OS hardware providers and trend history codec into focused modules.

## 0.0.3.0
- Fixed startup, shutdown and single-instance cleanup issues.
- Fixed tray, setup helper and telemetry stability issues.
- Reduced race conditions during fan control and device loading.

## 0.0.2.23
- Refined active fan control for steadier fan speeds and lower noise.
- Fan curve offset preview and read-only PL4 on the Performance page.
- Streamlined power, lighting, battery and cooling page layouts.

## 0.0.2.22
- About page adds a developer profile, FAQ, open-source notice and sponsor QR code.
- Unified icons and typography for card and section headers across all pages.
- Improved fan curve display, GPU management, system information and power limit controls.

## 0.0.2.21
- Refreshed Dashboard layout with the internal display, system switches and lock keys repositioned.
- Lighting adds light-bar presets, color memory and per-key editing.
- Fan curves support import/export; battery adds health and manufacture date.
- Hardened model and device checks.

## 0.0.2.20
- Unified Noiseless and Turbo fan behavior and descriptions.
- GPU management adds app grouping, usage sorting and per-app close.
- Added diagnostics export and sensor availability notes.
- Battery page shows health and cycle count.

## 0.0.2.19
- Fan mode switching resolves conflicts between Noiseless, Turbo and Custom modes.
- GPU management supports row selection and select all; unified window and app names.
- Split the keyboard sleep timer into its own card and improved battery status display.

## 0.0.2.18
- GPU management can close selected apps.
- Disabled fan controls show the reason inline.
- Unified spacing and typography across pages and dialogs.

## 0.0.2.17
- Improved capability checks and conflict hints for Turbo fan and fan modes.
- Polished the GPU management window and several page details.

## 0.0.2.16
- GPU management selects and manages apps for the integrated or discrete GPU in every graphics mode.
- Unified slider styling and several platform capability checks.

## 0.0.2.15
- Fixed missing descriptions and clipped trend chart labels.
- Settings uses a compact card layout; the Fn Keys page is renamed to Misc.
- Simplified the About layout.

## 0.0.2.14
- Unified processor policy names and descriptions across Intel and AMD platforms.

## 0.0.2.13
- Added read-only AMD processor telemetry.
- Added the blue-light filter and improved processor policy descriptions and NVIDIA tool discovery.

## 0.0.2.12
- Added automatic and manual update checks in Settings.
- Added an update banner and tray notice.

## 0.0.2.11
- Hide unsupported telemetry and controls by CPU, GPU and OS capabilities.
- Expanded discrete GPU management and improved NPU and HAGS detection.
- Reduced log noise.

## 0.0.2.10
- Verify ACPI bridge devices and model identity during installation and startup.
- Refined the driver status list and improved firmware write validation and rollback.

## 0.0.2.9
- Setup and updates check for missing components and install the .NET runtime and driver components when needed, with a manual fallback link.
- Settings splits OSD into its own card and adds a log retention setting.
- Duplicate log lines are merged and expired logs follow the retention setting.
- Fixed the tray menu opening on the wrong monitor after switching displays and made the menu narrower.

## 0.0.2.8
- Tray menu uses the app icon; corrected the Fn shortcuts page note.
- All pages use responsive card layouts with consistent spacing and more columns when maximized.
- Temperature core columns adapt to card width; trend charts gain Reset zoom and old history is cleaned up automatically.
- Fixed stutter when maximizing, restoring or minimizing the window.

## 0.0.2.6
- Improved temperature CPU card alignment; Fn page uses a five-column shortcut grid.
- Default sampling interval is labelled as default; Quiet mode is always available.
- Faster setup helper component checks; autostart handles user-group and current-user tasks.
- Trend history is stored locally and survives restarts and updates.

## 0.0.2.5
- Aligned package temperature with the core value columns.
- Performance page uses two responsive card columns; core unparking moved into the Windows features card.
- Title-bar theme button cycles on click.

## 0.0.2.4
- Lighting disables the palette for effects without custom colors and restores the 16-color preset palette.
- Distinguished Wave from Key ripple and redrew effect icons.
- Added trend hover readouts and drag zoom; fixed theme switching in open dialogs.
- Renamed Power to Performance and moved the HAGS switch there.

## 0.0.2.3
- Hybrid GPU D3 sleep no longer wakes the discrete GPU for sensor polling.
- Added sampling interval setting and LibreHardwareMonitor for GPU memory temperature.
- Added core unparking, HAGS toggle and minimize-to-tray on close.
- Stability and resource usage improvements.

## 0.0.2.2
- Merged PL and GPU power valid ranges into card descriptions.
- Embedded the keyboard color picker and added a live configuration summary.
- Added power, temperature and battery trend cards.
- Documented Fn hotkeys and OSD in installation and uninstall notes.

## 0.0.2.1
- Temperature page uses independent vertical card columns; mainboard card shows PCH temperature only.
- Reordered the temperature page and redrew its navigation icon.

## 0.0.2.0
- Fixed UI not refreshing after switching themes.
- Setup helper follows the app theme; unified button and card spacing.
- Split PL1/PL2 time in Performance; added CPU voltage and memory clock to Dashboard.
- Added the Temperature page; power modes use the firmware-declared list.

## 0.0.1.9
- Fan curves are saved per power mode and fan; Restore default loads the smooth 10-point template.
- Fixed F3 power-mode cycling, F9 touchpad feedback and airplane-mode OSD.
- Improved Fn hotkey sources; restored the compact vertical sidebar.

## 0.0.1.8
- Restored Fn hotkey monitoring and OSD; brightness and volume use the native Windows OSD.
- Dashboard sliders follow system values; window height adapts to available features.
- Added the first-run safety notice; smoother preview animations and UI refresh.

## 0.0.1.7
- Compact power and battery pages hide unused rows.
- Unified dialog title bars and improved the color picker layout.
- Telemetry cards size to their content.

## 0.0.1.6
- Fixed Max / MAX-Q fan modes, per-key RGB and light bar control.
- Lighting applies immediately; added per-key Blink, Ripple and FadeInOut.
- Reworked Power into a 2×2 layout with live GPU power and DCHU-reported PL values.
- Fixed NVIDIA power limit detection.

## 0.0.1.5
- Autostart registers an any-user logon task with highest privileges.
- Added disk and DDR5 memory temperature, Fn firmware info and theme switching.
- Faster startup and cleaner power page layout.

## 0.0.1.4
- Split power readings and settings into separate cards; one-shot fan curve smoothing.
- Unified changelog and dialog styling and improved Control Center cleanup.

## 0.0.1.3
- Split Cooling and Power into separate pages; simplified system info and memory specs.

## 0.0.1.2
- Improved numeric inputs and fan settings; fixed OSD and window startup.
- Distinguished DCHU saved values from live MSR values.

## 0.0.1.1
- Fixed blue-light filter default; added PL time, numeric inputs and separate lock-key OSD icons.

## 0.0.1.0
- Added CPU/GPU power controls, fan strategies and multi-zone RGB lighting.
- Added log rotation, component notices and documentation.

## 0.0.0.14
- Split the core library and read-only probe; improved cards, Noiseless mode and Control Center cleanup.

## 0.0.0.13
- Power mode and linked fan rule use equal-width dropdown cards.

## 0.0.0.12
- First launch shows the main window; fixed telemetry, GPU state and battery colors.

## 0.0.0.11
- Unified Fluent dialogs, Control Center cleanup, component checks and driver bundling.

## 0.0.0.10
- Unified spacing and icons; OSD duration uses whole seconds.

## 0.0.0.9
- Added the localized setup helper, memory and NPU telemetry, per-key RGB, color picker, Fn page and system info.

## 0.0.0.8
- Switched to GPLv3, fixed hardware protocols, added PawnIO CPU telemetry, import and cleanup.

## 0.0.0.7
- Improved capability probing, keyboard and light bar previews, GPU state and Control Center shield.

## 0.0.0.6
- Reworked Dashboard and added GPU switching, PCH temperature fallback, battery mode notes, tray menu and About page.

## 0.0.0.5
- Unified styling and responsive layout, added fan and power controls and refined the OSD.

## 0.0.0.4
- Fixed DCHU, restored GPU switching and battery controls, added PCH temperature and performance linking.

## 0.0.0.3
- Merged Dashboard and controls, added Windows power mode and new icons.

## 0.0.0.2
- Added ACPI\CLV0002 support, smooth fan curves, active fan control and Control Center shield.

## 0.0.0.1
- Initial release.
