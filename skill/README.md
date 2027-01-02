# The FusionModules skills

Instructions for an AI agent, in two parts, so that a question about the architecture does not load a migration:

| | | Size |
|---|---|---|
| [`fusion-modules`](skills/fusion-modules/SKILL.md) | **Look.** Which `dotnet modules` command answers the question, and how to read its answer. Changes nothing. | 700 tokens |
| [`fusion-modules-migration`](skills/fusion-modules-migration/SKILL.md) | **Change.** Services or a monolith into modules, phase by phase: host, modules, data, calls, deployment, verification. | 2,000 tokens, and a reference per phase |

## One copy, three shapes

This directory is a Claude Code plugin, and the skills inside it are authored in place:

| | |
|---|---|
| [`skills/`](skills) | The skills, and the only authored copy. Each is also an [Agent Skills](https://agentskills.io) directory as it stands, which is what every other agent that supports skills loads. |
| [`commands/`](commands), [`.claude-plugin/plugin.json`](.claude-plugin/plugin.json) | The rest of the plugin: the slash commands and the manifest. Listed by [`/.claude-plugin/marketplace.json`](../.claude-plugin/marketplace.json), which makes the repository its own marketplace. |
| [`dist/SKILL.md`](dist/SKILL.md) | The migration skill in one portable file, references inlined and cross-links rewritten as anchors. For anything that takes a single markdown instruction file. Generated. |
| [`dist/fusion-modules-rules.md`](dist/fusion-modules-rules.md) | The analysis skill for a Cursor rule, `AGENTS.md` or a `copilot-instructions.md`, where everything is always in context and length is the whole cost. Generated. |

The two in `dist/` are rebuilt from the skills and must not be edited:

```bash
dotnet run --project ../tools/skillgen
```

CI regenerates them and fails if they changed, so they cannot drift. The plugin used to be
generated too, as a copy of the skill that git ignored — which is why installing it from GitHub
delivered the commands and no skill. Making the plugin's directory the source removed both the
copy and the generator step it needed.

The manifest has no `version`, and CI fails if it grows one. A marketplace install is then
versioned by commit, so every push to the default branch reaches it; with a version in the file,
nothing would until somebody bumped it. The release zip is the one place with a tag behind it, and
`release.yml` stamps the tag into the copy it zips.

## Using it

### Claude Code

```
/plugin marketplace add gandjustas/FusionModules
/plugin install fusion-modules@fusion-modules
```

The skills load on their own when the description matches. The commands that look are
`/fusion-modules:evaluate`, `/fusion-modules:check` and `/fusion-modules:topology`; those of a migration are
`/fusion-modules:assess`, `/fusion-modules:modularize`, `/fusion-modules:migrate`,
`/fusion-modules:verify`, `/fusion-modules:new-module` and `/fusion-modules:explain`.

The marketplace lists five plugins of Microsoft's as well, from Microsoft's own repositories
([dotnet/skills](https://github.com/dotnet/skills), [MicrosoftDocs/mcp](https://github.com/MicrosoftDocs/mcp)), because a migration uses them.
Install what you need:

| | |
|---|---|
| `dotnet@fusion-modules` | The C# language server: errors after an edit, references, renames. Needs the .NET 10 SDK |
| `dotnet-aspnetcore@fusion-modules` | ASP.NET Core |
| `dotnet-data@fusion-modules` | Entity Framework Core: one database |
| `dotnet-test@fusion-modules` | Running, writing and reviewing tests |
| `microsoft-docs@fusion-modules` | Microsoft Learn over MCP |

To offer it to everyone who opens a particular solution, put this in that repository's
`.claude/settings.json`. Claude Code then asks each person to install it when they trust the folder:

```json
{
  "extraKnownMarketplaces": {
    "fusion-modules": { "source": { "source": "github", "repo": "gandjustas/FusionModules" } }
  },
  "enabledPlugins": { "fusion-modules@fusion-modules": true }
}
```

Without a marketplace: `claude --plugin-dir skill` from a clone loads it for one session, and so
does `claude --plugin-dir fusion-modules` from the unpacked `fusion-modules-plugin.zip` attached to
each release. Copying the two directories of `skills/` into `.claude/skills/` or `~/.claude/skills/` keeps
the skills and drops the commands.

### Oh My Pi

```bash
omp plugin marketplace add gandjustas/FusionModules
omp plugin install fusion-modules@fusion-modules
```

It reads the same marketplace, with the plugins of Microsoft's above. Since the plugin has no version, `omp plugin upgrade` without
a name skips it; to get the newest:

```bash
omp plugin marketplace update fusion-modules
omp plugin upgrade fusion-modules@fusion-modules
```

### Other agents

Copy the directories of [`skills/`](skills) whole, keeping their names — the
standard requires them to match the skill's `name`. Only the first, if nobody is going to migrate anything:

| | |
|---|---|
| Any agent that follows the standard | `.agents/skills/` in the repository, or `~/.agents/skills/` |
| GitHub Copilot, VS Code | `.github/skills/` also works |
| Cursor | `.cursor/skills/` also works |
| Codex | `.codex/skills/` also works. `~/.codex/skills/` is still read, but deprecated in favour of `~/.agents/skills/`. Invoked as `$fusion-modules`; restart after copying |
| OpenCode | `.opencode/skills/` and `~/.config/opencode/skills/`; also reads `.claude/skills/`, so a skill copied there for Claude Code is already found |
| Gemini CLI | `.gemini/skills/` also works |
| ZCode | `~/.zcode/skills/` only; into a project through **Settings → Skills → Import**. Invoked as `$fusion-modules` |

```bash
git clone --depth 1 https://github.com/gandjustas/FusionModules
mkdir -p .agents/skills
cp -r FusionModules/skill/skills/* .agents/skills/
```

Codex also reads a marketplace from `.claude-plugin/marketplace.json` and a plugin from
`.claude-plugin/plugin.json`, so the repository installs there as a plugin too. Only the skills
arrive: a Codex plugin carries skills, hooks, MCP servers and apps, and not slash commands.

```bash
codex plugin marketplace add gandjustas/FusionModules
codex plugin add fusion-modules@fusion-modules
```

The directory beats the flattened file wherever skills are supported: the agent reads the
description up front and a reference when a phase needs it, instead of carrying 125 KB into every
turn.

A tool without skills takes [`dist/SKILL.md`](dist/SKILL.md) as an instruction file, or
[`dist/fusion-modules-rules.md`](dist/fusion-modules-rules.md) in its always-on rules.

## What is in the migration skill

[`SKILL.md`](skills/fusion-modules-migration/SKILL.md) routes; the references carry the detail.

| | |
|---|---|
| [concepts](skills/fusion-modules-migration/references/concepts.md) | The mechanism, and the three consequences people get wrong |
| [assess](skills/fusion-modules-migration/references/assess.md) | The inventory, the blockers to escalate, the questions only a human can answer |
| [boundaries](skills/fusion-modules-migration/references/boundaries.md) | A monolith's boundaries: measure with `dotnet modules evaluate`, propose with `dotnet modules modularize`, and evaluate every step |
| [host](skills/fusion-modules-migration/references/host.md) | Two directions; what belongs in the host and what does not |
| [modules](skills/fusion-modules-migration/references/modules.md) | Converting a service; five silent collisions; visibility |
| [data](skills/fusion-modules-migration/references/data.md) | The EF Core recipe, one database module by module, transactions across modules, three migration playbooks |
| [transport](skills/fusion-modules-migration/references/transport.md) | Contracts, in-process versus remote, why messaging is not a method call, and what takes the place of an event |
| [deployment](skills/fusion-modules-migration/references/deployment.md) | One image, topologies as environment variables |
| [verify](skills/fusion-modules-migration/references/verify.md) | The loop, run after every phase |
| [troubleshooting](skills/fusion-modules-migration/references/troubleshooting.md) | By symptom, because the symptoms are all silent |

[`assets/`](skills/fusion-modules-migration/assets) holds the templates the skill writes into a project.

## What it will not do

- Run `dotnet ef database update`, `psql`, or anything else against a database that is not a
  disposable local container. It writes the SQL and the plan; a human runs them.
- Collapse a message queue into a method call without an explicit decision from the user, with
  the change in delivery semantics written down.
- Decide module boundaries, module names, which transports to keep, or how to consolidate
  databases. Those are deployment contracts and they are the user's to make.
