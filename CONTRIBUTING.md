# Contributing

Issues and pull requests are welcome. For anything bigger than a fix, open an issue first, so the
change and the reason for it are agreed before the code is written.

## Building

Needs the .NET 11 SDK (see [global.json](global.json)); the 8.0 and 10.0 SDKs as well to run every
check of [`eng/pack-validate.sh`](eng/pack-validate.sh).

```bash
dotnet build FusionModules.slnx -c Release -warnaserror
dotnet test --solution FusionModules.slnx -c Release --no-build
dotnet build samples/Samples.slnx -c Release -warnaserror
dotnet test --solution samples/Samples.slnx -c Release --no-build
```

The tool's end-to-end tests take most of that: a few run at once (a quarter of the processors, two to
four; `FUSION_MODULES_TEST_PARALLEL` sets another number). `--treenode-filter "/*/*/*/*[Category=join]"`
runs join's alone, `contexts` those of convert and the database contexts, as CI's jobs do.

Before a pull request that touches the analyzers, the generators, the packaging or a sample, run
the checks CI runs on them:

```bash
bash eng/pack-validate.sh     # packs the packages and consumes them from outside the repository
pwsh eng/sample-readmes.ps1   # runs every command the samples' READMEs show
pwsh eng/check-links.ps1      # every relative link in the Markdown resolves
```

CI fails on a new exact copy of a method in the product's code, found by
[duplens](https://github.com/gandjustas/duplens). A hook checks the same before each commit with C# in
it; turn it on once in your clone:

```bash
git config core.hooksPath .githooks
dotnet restore FusionModules.slnx     # without the packages the check cannot read the code, and says so
```

The first check takes a minute or two, the next ones less. For a copy made on purpose, run
`dotnet duplens ci baseline FusionModules.slnx` and commit the file: the reviewer sees it.

A change to the tool or the analyzers also runs the eShop bench in CI
([`eng/eshop-bench.sh`](eng/eshop-bench.sh)), and so does every tag before anything is pushed to
nuget.org. On eShop before its migration it runs modularize, against the modules the manual
migration made ([`eng/bench/eshop.boundaries.json`](eng/bench/eshop.boundaries.json)); evaluate, of
the original and of the manual migration's end; convert, with eShop's unit tests as
`--verify-command`; and join. What decides the user's next step is compared with
[`eng/bench/eshop.expected.tsv`](eng/bench/eshop.expected.tsv). A change that moves that result on
purpose records the new one with `--record` and says why in the pull request: a module of the
manual migration kept whole by modularize is progress, a check convert no longer verifies is not.

A release does not run the tests again: it waits for `ci` on the tagged commit, so tag a commit that is
pushed to master.

Two things that cost time when missed:

- `pack-validate.sh` starts by deleting `local-feed/`. Keep nothing of your own there.
- It restores into a packages folder of its own, so a package with the version it just packed
  cannot be served from your global packages folder instead. If you set `NUGET_PACKAGES` for your
  builds, set it to a folder you can delete.

## What a change brings with it

- **A rule**: its page in [docs/rules](docs/rules), a line in `AnalyzerReleases.Unshipped.md`, tests,
  and a line in pack-validate that it fires from the packaged analyzer.
- **Public API**: a line in the project's `PublicAPI.Unshipped.txt`; package validation compares
  every pack with the last release.
- **The analyzers or code fixes**: they build against Roslyn 4.8 (`RoslynFloor`), the compiler of
  SDK 8.0.100. A newer Roslyn API is read the way [`ExtensionBlocks`](src/FusionModules.Analyzers/ExtensionBlocks.cs)
  reads C# 14's extension blocks, or not at all.
- **A command of the tool**: its page in [docs](docs) and a line in [CHANGELOG.md](CHANGELOG.md)
  under Unreleased.

## Reporting a bug

Use the issue templates: a bug needs the package version, the SDK (`dotnet --version`) and the
smallest project that shows it. A false positive of a rule needs the code it fires on. A migration
report from `convert` or `join` needs the command, its exit code and its report file.
