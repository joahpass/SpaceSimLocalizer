# Contributing

Run the test program and a Release build before opening a pull request:

```powershell
dotnet run --project tests\SpaceSimLocalizer.Tests -c Release
dotnet build SpaceSimLocalizer.sln -c Release
```

Do not commit SpaceSim binaries, decoded game assets, crash dumps, API keys or
Steam credentials. New EXE translations require a build-specific reviewed
`exe-refs.json`; never broaden a reference map only to make a translation apply.
PO changes must preserve placeholders, newlines, shortcuts and ImGui `##id`.
