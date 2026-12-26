## 0.0.8.1
- Add SVG icon support using Microsoft's `SvgImageSource` path so official Fluent color SVG assets can be shown in their original colors; the existing monochrome path glyphs and theme tinting stay unchanged.

## 0.0.8.0
- Unify all icons in one vector set, fix icon/text and OSD alignment, keep the DPMS row on one line, equalize About card heights, and refresh README screenshots.
- Share timers, telemetry snapshots, storage, ranges, runtime policy and hardware rules; enable Efficiency mode only while hidden or minimized, with LibreHardwareMonitor as a background fallback.
- Remove duplicate input validation while keeping write verification and rollback.
- Migrate older profiles on load, update lock keys from key events, and keep the OSD from stealing focus.
- Fix missing shared theme brushes that could crash the About page during layout.

## 0.0.7.7
- Click the display model pill to view EDID details: model, ID, size, manufacture date, resolution, pixel density, gamma, DPMS and input.
- System information includes Intel ME firmware below EC firmware; memory temperature rows use unique DIMM A1/B1 labels.
- Temperature shows all readable CPU cores and max core, GPU hotspot/VRAM when reported, and dual NVMe controller/NAND temperatures; unavailable GPU rows stay hidden.
- Live power shows CPU package, IA, GT and DRAM domains plus GPU and 12VHPWR when available, four per row; total now uses CPU package + GPU.
- The light-bar preview matches the keyboard preview frame spacing and radius, and disabled color pickers grey out immediately.

## 0.0.7.6
- Flat keyboard and light-bar previews with compact light-bar sizing and smooth effect animation.
- Subtle WinUI page, navigation, switch and button motion that respects Windows reduced-motion settings.
- Fluent/Microsoft Store light-theme colors, consistent disabled color pickers and shorter Chinese on/off labels.
- Adapter-neutral GPU app management for integrated, discrete and hybrid graphics; implausible GPU power samples are ignored.
- Title-bar spacing and caption-hover cleanup; the selected navigation item uses only its background and accent indicator.

## 0.0.7.5
- Fixed changelog width and wrapping; moved GPU memory usage below memory clock on the dashboard.
- Kept GPU fan channels at full duty when software fan control is active without a readable discrete GPU temperature.
- Completed per-key Fn highlight and added Fn touchpad, keyboard-light, camera, fan, airplane and panel events with periodic renewal.
- Legacy CLEVO_GET keyboard detection falls back to BIOS feature flags and honors the white-only five-step brightness flag.

## 0.0.7.4
- Unified hardware-gated controls behind `IFeature<T>` with constructor-injected services and source-generated regular expressions.
- Added caller member/line logging; Fn hotkey listening now starts and stops with its subscribers.

## 0.0.7.3
- Bundled the .NET 11 runtime as self-contained files; setup supports `/quiet` and `/silent` without a separate .NET install.
- Changed Chinese language codes to `zh-Hans` / `zh-Hant` with settings migration and legacy `--lang` compatibility.

## 0.0.7.2
- Added one-shot fan dust cleaning (about 60 seconds, stoppable) that restores the previous fan mode.
- Added PCIe ASPM power-plan control: Performance/Entertainment 1, Quiet/Power saving 2, with Off selectable.
- Disabled the airplane hotkey when no wireless adapter is present and cleared the firmware hotkey flag where supported.

## 0.0.7.1
- Added basic legacy Clevo EC support via signed PawnIO `LpcACPIEC` for CPU/GPU temperatures, fan telemetry and Auto/Max fan control.
- Legacy EC platforms expose only detected fan channels and hide curves, power modes and GPU switching.
- Note: 0.0.7.x legacy support is based on protocol references and offline tests only and has not been verified on physical older Clevo hardware.

## 0.0.7.0
- Added basic support for pre-DCHU Control Center 2.0-era AMI/Insyde platforms through legacy `CLEVO_GET` WMI: power modes, fan telemetry and modes, four-point fan curves, and legacy white/RGB keyboard lighting.
- Legacy platforms pass the installer hardware check and skip AcpiBridge/DCHU setup while still verifying PawnIO.

## 0.0.6.4
- Added a dashboard GPU selector for systems with an integrated GPU and one or more discrete GPUs, including dual-GPU models; each adapter reports its own temperature, clocks, VRAM, power and usage when available.
- Label the CPU fan row Fan 1 and split GPU fan readouts on three-fan models into Fan 2 and Fan 3, hiding GPU fan rows on single-fan and integrated-only systems.
- Keep the GPU adapter name on one line so the GPU card no longer leaves an empty row between the name and the first metric.

## 0.0.6.3
- Moved process power/throttling, working-set trimming, idle-time and AC-power calls into the Rust native core using windows-sys; raised the native ABI to 22.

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
- Add keyboard focus visuals, accessible names and disabled-control tooltips across pages and dialogs.
- Give first-run, hardware notice, color picker, changelog and setup helper dialogs predictable keyboard focus, default/cancel actions and localized validation.
- Load imported fan curves into the editor for review instead of writing hardware, and export the curves currently shown in the editor.
- Preview the OSD without enabling it, save opacity after the interaction ends, and clarify update check states and failure messages.
- Distinguish ACPI device errors from unknown driver versions, localize file filters, and make the title-bar model control keyboard accessible with a full tooltip.
- Remove verified unused commands, constants and helpers, and correct comments, documentation and historical translations.

## 0.0.5.26
- Remove trailing ellipses from the fan curve Import and Export buttons.
- Use regular weight for numeric inputs, selected dropdown items and ordinary metadata while keeping emphasis on key values and headings.
- Improve UI text clarity while keeping Mica: use Display layout, ClearType and layout rounding throughout, move small text to integer DIP sizes and prefer the classic Segoe UI stack.
- Scale default window sizes by about 4% with the larger typography, including dialogs, the setup helper and the tray menu.

## 0.0.5.25
- Keep the window size when changing languages. Align the power and fan selectors and separate GPU activity from adapter details.
- Keep internal display readings visible in read-only mode. A preferred mode is labeled separately from current settings.
- Cycle through seven colors in the Breathe preview. Keep the light bar palette visible and enable it only for Static.
- Place the fan curve above live RPM and duty for up to four fans. Show live power before current limits and the editor.
- Split Control Center import and cleanup, link directly to the bundled drivers and fix scrolling in long release notes.
- Skip the file lock scan that could delay the installer window during an upgrade. Keep the normal COC exit and fan control handoff.
- Update audio endpoint handling for volume and mute controls and release microphone devices after use.

## 0.0.5.24
- Set core unparking independently for supported CPU classes. Remember verified 100% and 0% choices across updates and repairs.
- Keep fan selections and curves during updates. Initialize Automatic only for a new profile. Select a mode directly or enable active control or offset to switch to Custom.
- Show RPM and duty per fan. Separate current limits, live power and power inputs, with Save on the right.
- Keep both charge thresholds inside Custom. Align lighting controls and firmware details, and remove per-field dividers.
- Align buttons and numeric fields, match resolution and refresh rate widths, remove trailing gaps in drop-down lists and fix caption tooltips.
- Keep unavailable display and keyboard color controls visible but disabled. Separate register-only limits and use regular text for system details and mute status.

## 0.0.5.23
- Apply saved Custom and Max fan selections directly. Check per-fan duty and show RPM. On supported controllers without mode feedback, active control can run a software curve.
- Keep fan offset under Custom. List Quiet, Entertainment and Performance in the same order on the dashboard and in the tray.
- Use switches for processor state and core parking. Type PL1 time in seconds, compare register readings and show the GPU request only when available.
- Leave text fields by clicking outside. Separate lighting summaries from controls, remove duplicate model tips and preserve reported board names.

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
- Share DCHU buffer 12 for less than 75 ms and invalidate it before writes and on suspend or resume. Failed commands no longer suppress recovery writes.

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
- Detect white-only keyboard backlights (KB type 1) and expose brightness-only control through DCHU 0x27/0x3D.
- Enable BIOS Fn hotkey events (DCHU 0x46) at listener startup and reconnect and re-arm them with the ACPI event registration after resume.
- Allocate a 4096-byte scratch buffer for native DCHU reads and writes to tolerate vendor DLL block writes.

## 0.0.4.4
- Add compatibility fallbacks for Control Center 3.x firmware: cached page 7 capability flags, classic 4-point DCHU 13/14 fan curves and legacy DCHU 118 charge thresholds.
- Show legacy fan and charge modes in the UI, keep the EC-owned fan curve endpoints read-only and store legacy fan curves globally.
- Classify battery condition as Healthy, Deteriorated or Replace from Control Center BatteryUtility thresholds without adding diagnostics or refresh features.
- Move legacy fan curve encoding and battery condition classification into the Rust native core and update the native ABI to 21.
- Migrate saved hardware settings when the model, board or capability set changes and reset unsupported fan charge power and lighting settings with a startup notice.

## 0.0.4.3
- Show battery manufacturer, device name, serial number, unique ID, chemistry and wear on the battery page.
- Add a Settings toggle to display the VRAM chip frequency or effective data rate and normalize NVIDIA memory clock values.
- Use the bundled package-capable InsydeDCHU.dll for app DCHU access and keep the older AcpiBridge1 copy for driver installation only.
- Rename the optional LibreHardwareMonitor fallback to GPU sensor enhancement and group battery details by status, health, electrical values and identity.
- Sample memory usage and capacity from one snapshot and unify dashboard metric row spacing.

## 0.0.4.2
- Size maximum processor frequency limits from the CPU turbo ratio limits and show P-core and E-core rows separately on hybrid CPUs.
- Read the EPP range from the active Windows power plan and apply EPP to all processor efficiency classes.
- Require administrator elevation for the app, setup helper and probe tool.
- Hide the maximum processor frequency control when CPU turbo ratio limits cannot be read instead of using nominal clocks.
- Unified card title sizes for the power, battery and temperature trend cards, and arranged DCHU saved and reported PL values in one compact card.

## 0.0.4.1
- Replayed the pre-suspend power and fan state when firmware resets it on resume.
- Added a maximum processor frequency cap through the active Windows power plan.
- Primed the DCHU keyboard capability read with command 70 for older firmware.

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
