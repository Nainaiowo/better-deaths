# Regenerating the meter’s game potency table

`GamePotencies.json` contains numeric references from the English game sheets used by the installed client. The initial catalog covers the same 672 action IDs the meter previously recognized. The game build is stored in the file. Build `2026.11.25.0000.0000` was audited during [patch 7.58](https://na.finalfantasyxiv.com/lodestone/news/detail/c10fb67533654a9a47542ed176cb5a7293a87b5e).

Run the following from the repository root in PowerShell 7 with the .NET 10 SDK and Dalamud development libraries installed. Set `$sqpack` to the local game's sqpack directory. The command writes a candidate and a separate evidence file to a temporary directory.

```powershell
$current = Get-Content -Raw BetterDeaths/DamageParsing/GamePotencies.json | ConvertFrom-Json
$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString()))).FullName
$ids = @($current.Actions.Id) + @($current.Unrated)
ConvertTo-Json -InputObject $ids | Set-Content "$work/ids.json"
dotnet run -c Release --project scripts/PotencyCatalog -- $sqpack "$work/ids.json" "$work/candidate.json" "$work/evidence.json"
```

The extractor takes action IDs only. It resolves job and level expressions in ActionTransient using Better Deaths’ tooltip reader. The four numbers are ordinary and combo potency for the main target, followed by ordinary and combo potency for additional targets. A single-target action repeats its primary reference in the two additional-target slots for compatibility. Percentage falloff retains fractional potency. The source level is 100 unless a pet command replaces a named lower-level move. The evidence file identifies the job, level and tooltip row used. An unrated ID has no single reference established by this extractor. This includes conditional actions, missing descriptions and retired IDs.

The evidence output also records the level ranges over which each resolved reference stays the same. It queries the source tooltip from the action’s listed acquisition level through level 100. These ranges describe the tooltip at the queried job and level. Actual action availability can change with upgrades or level sync.

`PeriodicCalibrationCatalog.json` records the exceptions used by the existing DoT estimator. Numeric overrides replace only the specified game columns. Exclusions suppress a calibration sample. The variable-status list preserves the estimator’s existing buff rules. This file has a separate schema number and is paired to the game build. It contains legacy inputs. Both resources are embedded in the plugin.

On a patch update, compare the candidate, the effective calibration profile, representative raw pulls and the existing calibration tests before changing either resource. Saved encounters use the meter’s calibration profile version, which changes when its effective behavior changes.
