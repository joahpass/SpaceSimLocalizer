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

## DeepSeek maintenance workflow

Batch wording work is delegated to `deepseek-v4-flash`. The model only writes
fuzzy proposals; it cannot approve or apply a translation by itself. Store the
API key in Windows Credential Manager, never in a command line or repository:

```powershell
SpaceSimLocalizer.Cli.exe credential-set deepseek
```

Create proposals with independent workers, then require three matching review
votes before applying the accepted subset:

```powershell
SpaceSimLocalizer.Cli.exe polish-ai-pool input.po proposal.po https://api.deepseek.com/v1 deepseek-v4-flash deepseek --workers 4 --batch 16
SpaceSimLocalizer.Cli.exe review-ai-pool input.po proposal.po consensus.po https://api.deepseek.com/v1 deepseek-v4-flash deepseek --workers 3 --batch 12 --votes 3
SpaceSimLocalizer.Cli.exe apply-ai-consensus input.po consensus.po output.po
```

After application, rebuild the target font subset, run `coverage`, the complete
test program, and an isolated apply/verify/restore cycle. Catalog-only display
aliases are untranslated until their exact UI call sites are safely patched.
