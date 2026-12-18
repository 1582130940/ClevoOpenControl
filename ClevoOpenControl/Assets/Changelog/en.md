## 0.0.2.21
- Dashboard layout: the internal display card moved to the right column with the panel model, and system switches and lock keys moved down.
- Lighting adds light-bar presets, color memory, per-key row editing and Turn off / Restore last.
- Fan curves support JSON import/export with runtime hysteresis.
- Battery health is capped at 100%, and manufacture date is shown when reported.
- Faster GPU management; CPU core unparking applies to AC and battery power.
- Removed the GPU power limit note and the System information export button.
- UI copy trimmed; the Settings card is renamed to Legacy Control Center, and About embeds the donation QR.
- Hardened Clevo platform and lighting checks.

## 0.0.2.20
- Unified Noiseless and Turbo fan behavior and wording: enabling either switches the fan mode to Automatic and turns off the other; changing the fan mode turns both off, and the caution hints describe the same rule.
- GPU management now shows friendly application names, groups processes by application, sorts by per-app GPU usage, provides a per-row End button and an auto-refresh toggle; app counts match between the overview and the dialog.
- Diagnostics: Settings can export a ZIP with report, capabilities, telemetry, settings and logs; the Temperature page explains why sensors are unavailable.
- Battery page shows health percentage from full-charge and design capacity plus cycle count when reported by the battery firmware.

## 0.0.2.19
- Fan controls now resolve conflicts automatically: turning on Noiseless turns off Turbo fan and switches to Automatic mode; turning on Turbo fan turns off Noiseless and leaves Custom mode; changing the fan mode turns off both. Reason hints remain visible.
- GPU management apps can be selected by clicking anywhere on a row, and Ctrl+A selects all listed apps.
- The window title and Task Manager entry now use one consistent name without the version number; the version remains visible in the app title bar and About page.
- The keyboard sleep timer moved into its own card on the Lighting page with a clearer enable row and duration fields.
- Battery status now distinguishes plugged in and charging, plugged in and not charging, fully charged, and running on battery.

## 0.0.2.18
- GPU management can close selected apps: tick one or more apps in the list and use Close selected, while Close all apps remains available.
- Disabled fan controls and a blocked Custom fan mode now show a visible caution reason below the card header instead of only a tooltip.
- Unified spacing across pages and dialogs: inline icons use 8 px gaps, card icons match the CardControl 14 px gap, metric rows share one height, setting rows share one pitch and title, caption and body gaps follow one scale.

## 0.0.2.17
- Turbo fan now requires the v1.0 capability packet flag byte 16 bit 4 and a readable AppSettings slot; unsupported controls stay hidden instead of failing after a click.
- Fan mode restrictions apply before any write: Noiseless is limited to Automatic mode, Turbo fan is unavailable in Custom mode and while Noiseless is active, and Custom is unavailable while Turbo fan is on; blocked controls show a caution icon and explain why.
- The GPU management window uses a single title, sizes its height to content, keeps process rows clear of the scrollbar and labels the bulk action Close all apps.
- Misc Fn key badges are centered, fan curve headers align with their columns, numeric inputs share one compact size, keyboard preview height follows its width and the duplicate Updates card was removed from About.
- Probe reports turbo fan switch and fan offset capabilities.

## 0.0.2.16
- GPU activity management is now available in every GPU mode and covers both integrated and discrete adapters: the dialog lets you select each GPU and list or close the apps using it. Restarting the GPU device remains limited to a discrete GPU in Hybrid or Dynamic mode with no display attached.
- Unified slider rendering across all pages: track segments no longer draw stray caps at the minimum or maximum and tick marks align with the thumb travel. Stepped sliders keep detent ticks while continuous ranges stay tick-free.

## 0.0.2.15
- Fixed missing P-state and EPP descriptions so raw localization keys are no longer shown.
- Trend charts now measure axis labels before laying out the plot so long values such as fan RPM are no longer clipped; fan-curve axis labels use measured alignment.
- Redesigned Settings as a compact responsive card grid matching the other pages and moved secondary hints into tooltips.
- Renamed the Fn Keys page to Misc and merged the firmware readout with the firmware-defined Fn shortcut list into one panel.
- Redesigned About into a compact two-card layout showing update status release links changelog and donation entry and removed the single-option update channel selector.

## 0.0.2.14
- Unified processor policy labels and descriptions across Intel and AMD platforms.

## 0.0.2.13
- Added AMD family 17h–1Ah CPU telemetry through the signed PawnIO AMDFamily17 module (read-only Tctl/Tdie temperature package power and SVI2 voltage; no SMU mailbox PM-table or MSR writes). Setup helper and component health now install and check PawnIO on supported AMD CPUs.
- Clarified P-state and EPP as Windows power-policy settings shared by Intel SpeedStep/Speed Shift and AMD CPPC with vendor-neutral labels and descriptions; retained integrated GPU core clocks when reported.
- Added a secure PATH fallback for nvidia-smi that requires a valid Authenticode signature and NVIDIA version metadata.
- Extended the blue-light filter gamma ramp to every active Windows display device through standard GDI independent of GPU vendor.

## 0.0.2.12
- Added automatic update checks in Settings: enabled by default every 24 hours with 12/24/72/168-hour intervals plus manual check last-check status and a release-page button.
- Update notices use a non-modal banner above the current page and a one-time tray notice per version; safe mode and failed checks stay quiet.

## 0.0.2.11
- Gate Intel-only PawnIO telemetry (IntelMSR IntelPCHThermal IntelOOBMSM SmbusI801) and MSR-based readings to Intel CPUs; AMD and other CPUs use EC/ACPI/OS fallbacks and hide unsupported rows.
- Gate nvidia-smi telemetry NVIDIA GPU power limits and dynamic boost headroom to NVIDIA adapters; require a writable range before allowing power-limit edits.
- Use vendor-neutral processor policy labels on non-Intel CPUs and skip the PawnIO requirement in the setup helper and component health on non-Intel platforms.
- OSD opacity now uses a 0–100% slider and slider rows are aligned across Settings and Dashboard.
- Discrete GPU management in Hybrid and Dynamic modes now covers NVIDIA AMD and Intel adapters through Windows GPU Engine counters and display-path queries; device restart requires Windows 10 2004 or later and no display attached to the GPU.
- Read NPU usage through the Windows GPU Engine neural counter for any ComputeAccelerator device including Intel AI Boost and AMD NPUs with persistent counter sampling so the first rate sample is not reported as zero.
- Gate HAGS on WDDM 2.7 adapter support hide Windows power mode when the powrprof overlay API is unavailable and filter GPU counters by adapter LUID.
- Logs now record only startup context failures and incomplete operations; repeated messages are suppressed for five minutes and local builds keep data and logs beside the executable.

## 0.0.2.10
- Check `ACPI\CLV0001` and `ACPI\CLV0002` from the bundled driver INF files during installation and cancel with a clear notice when a device is missing.
- Recheck ACPI bridge devices and model identity at startup and warn when hardware has changed or disappeared.
- Redesigned the Drivers & prerequisites card with unified status rows for components and each ACPI device.
- Added EC and DCHU write allow-lists, range checks, duplicate suppression and rate limits plus read-back verification for fan curves and power limits.
- Show GPU switching only when a discrete GPU is present and firmware declares support.
- Added a Traditional Chinese README and unified app and setup helper strings in shared `Assets/Lang` resources.

## 0.0.2.9
- Installation and updates now check for missing components: when the .NET 11 Desktop Runtime is missing, the installer downloads and installs it from Microsoft, with a manual download link if that fails; the setup helper keeps checking and repairing AcpiBridge, DCHU and PawnIO components.
- Split OSD settings into their own card and added a log retention setting with a 3-day default.
- Duplicate log lines are merged and directory scans reduced; expired logs follow the retention setting.
- Fixed the tray menu opening on the wrong monitor after switching displays and made the menu narrower.

## 0.0.2.8
- Tray menu uses the app icon; corrected the Fn shortcuts page note.
- All pages use responsive card layouts with consistent spacing and more columns when maximized.
- Temperature core columns adapt to card width; trend charts gain Reset zoom, range-based history cleanup and lower disk writes.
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
- Reworked Power into a 2×2 layout with live GPU power and BIOS defaults.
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
- Switched to GPLv3, fixed hardware protocols, added PawnIO CPU telemetry and import cleanup.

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
