# GCD status reader comparison

Run separately from the game-independent suite. This fixture uses the installed
Dalamud StatusList and the production direct reader on the same synthetic status
buffers. It never attaches to the game. On Windows with the .NET 10 SDK, set
`DALAMUD_HOME` if your Dalamud development assemblies are not in the default
XIVLauncher folder.

```powershell
dotnet test tests/GcdStatusReader.Tests/GcdStatusReader.Tests.csproj -c Release --logger "console;verbosity=detailed"
```

The allocation cases report new managed bytes per scan after warm-up, including
updating the buff history. They exclude party and target discovery, rendering,
and unrelated plugin work. They do not measure in-game FPS or total process memory.
