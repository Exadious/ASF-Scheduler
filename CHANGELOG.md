# Changelog

## 2.0.0.0 (2026-12-17)

- Ported BotScheduler to ArchiSteamFarm 7.0.0.12 and .NET 11. ASF 6 users should stay on 1.0.0.0.
- Replaced IBotCommand2 with IBotCommand and EAccess with EBotUserAccess. Scheduler commands still require Master or Owner.
- Updated OnLoaded and OnBotCommand to accept cancellation tokens.
- Recovered the C# source from the original DLL and added a buildable project.
- Preserved the schedule format and five translations. The ZIP excludes BotScheduler.json to protect existing schedules.

### Upgrade

Stop ASF, back up your plugin folder outside plugins, then extract ASF-BotScheduler.zip into the existing scheduler folder, replacing the old binaries. Keep BotScheduler.json. Restart ASF and check the loaded schedule count. Check other plugins for ASF 7 compatibility separately.

### Verification

Release build with .NET SDK 11.0.101. ASF 7.0.0.12 generic on Windows loaded the plugin and one sample schedule. Live Steam actions and Linux Docker were not tested.

## 1.0.0.0

Original binary release for ASF 6.
