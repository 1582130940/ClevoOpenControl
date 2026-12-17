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
