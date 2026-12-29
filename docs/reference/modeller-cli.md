---
title: Modeller CLI reference
description: Commands, output formats, and exit codes for the implemented CLI.
---

# Modeller CLI reference

The `modeller` CLI exposes the same parsing, planning, rendering, and safe-output
contracts used by other integrations. It is implemented with
`System.CommandLine`; usage errors and cancellation are handled consistently.

## Installation

```powershell
dotnet tool install --global Modeller.Cli
modeller --help
```

For repository-pinned installation and prerelease feeds, see
[Install Modeller](/docs/getting-started/install-modeller). Running with
`dotnet run --project src/Modeller.Cli --` is a contributor workflow only.

## Commands

### `init`

Create a minimal versioned JSON configuration.

```text
modeller init [--path <path>] [--force]
```

| Option | Default | Meaning |
| --- | --- | --- |
| `--path` | `.modeller/config.json` | Workspace-relative configuration path |
| `--force` | `false` | Replace an existing configuration |

The generated configuration declares version `1.0`, generation contract `1.0`,
logical output root `generated`, profile `default`, and an empty `sources` array.

### `validate`

Compile and validate every source that a workspace declares, or one standalone
document.

```text
modeller validate [--workspace <path>] [--format human|json]
modeller validate <source> [--format human|json]
```

The workspace form reads the `sources` array of `.modeller/config.json` and
compiles all the files together. `--workspace` defaults to the current folder. The
workspace does not need a template pack, pack parameters, or an identity registry.
If an identity registry exists, it is checked after the model. A registry that does
not match the sources returns exit code `78`. Run [`identities`](#identities) to
update it. `validate` never changes the registry.

The source form checks one complete RML or SAF document alone. A file that refers
to definitions in other files needs the workspace form. SAF is retained for
engineering and conformance workflows.

Both paths must be relative and cannot leave the current folder. Human output shows
each diagnostic as `document:line:column: code: message`. JSON output has
`outputVersion`, `valid`, and ordered diagnostics with code, message, document,
line, column, and length. The location is empty for a configuration problem.

For a valid workspace, the command can also print [hints](/docs/reference/modelling-hints)
to the standard output. JSON output has them in a separate `hints` array. A hint
does not change `valid` or the exit code. The source form does not look for hints.

```powershell
modeller validate
modeller validate --workspace samples/child-care --format json
modeller validate path/to/a-complete-context.modeller
```

### `identities`

Create the identity registry of a workspace, or update it after you change the
sources.

```text
modeller identities [--workspace <path>] [--check]
                    [--rename "<old>=<new>"]... [--remove "<definition>"]...
                    [--format human|json]
```

| Option | Default | Meaning |
| --- | --- | --- |
| `--workspace` | `.` | Workspace folder. It must be relative and cannot leave the current folder |
| `--check` | `false` | Write nothing. Return exit code `78` when an update is necessary |
| `--rename` | | A definition that has a new name and keeps its identity. Repeat it for each one |
| `--remove` | | A definition that you deleted and did not rename. Repeat it for each one |

The registry gives each definition a permanent identity. Write a definition with
its parents, for example `entity Order / lifecycle Order lifecycle / stage Draft`.
The command does the following:

| Change in the sources | Result |
| --- | --- |
| You add a definition, in any position | It gets a new identity. All other identities stay the same |
| You change the order | Each definition keeps its identity |
| You move a definition to a different file | It keeps its identity |
| You only delete definitions | The command removes and reports their identities |
| One definition is missing and a new one has the same kind | The command writes nothing and asks you to add `--rename` or `--remove` |

If you rename a definition, its children keep their identities also:

```powershell
modeller identities --rename "entity Order=entity Purchase order"
```

If you delete a definition and create it again later, it gets a new identity.

The model must be valid before the command can update the registry. Commit the
registry in the same commit as the change to the sources.

#### Registries without names

A registry of version `1.0` has identities, but no names. Such a registry comes
from an earlier release or from a playground download. Modeller cannot see a
changed order in it. Run `modeller identities` before you change the sources, and
the command adds the names and writes version `1.1`. If the number of definitions
is already different, the command stops. Restore the sources that the registry
matches, run the command, and make your change again.

An earlier release of Modeller cannot read version `1.1`. Update the CLI
everywhere, also in CI, before you commit the new file.

### `plan`

Create a deterministic generation plan without rendering or writing files.

```text
modeller plan <request> [--format human|json]
```

The JSON request is a serialized `GenerationPlanningRequest`: it contains the
resolved semantic snapshot, validated configuration, validated template-pack
descriptor, and previous generation state. Machine output includes the plan and
stable diagnostics.

### `generate`

Plan, render, and preview or apply generated output.

```text
modeller generate --workspace <path> [--dry-run] [--format human|json]
modeller generate <request> [--dry-run] [--format human|json]
```

The normal user workflow reads only inputs declared by the workspace's
`.modeller/config.json`: RML sources, one pinned local template-pack descriptor,
pack parameters, the tooling-owned identity registry, the logical output root,
and the ownership manifest. Template content is
verified against its declared SHA-256 digest before planning. The parsed
canonical package is matched against the pack's reusable output recipes; the
workspace does not enumerate definition-specific output files.

The request form is the lower-level automation interface. Its JSON contains a
`GenerationPlanningRequest`, template content keyed by template ID, and an
optional ownership manifest.

`--dry-run` selects preview mode and writes nothing. Without it, output is
applied through the safe output contract and the workspace ownership manifest
is updated. Both modes report each path as create, change, unchanged, conflict,
stale, or remove.

Always preview a new request before apply:

```powershell
modeller generate --workspace samples/child-care --dry-run
modeller generate --workspace samples/child-care
dotnet build samples/child-care/generated/ChildCare.slnx
```

## Output format

`--format` accepts only `human` or `json` and defaults to `human`. JSON payloads
carry `outputVersion: "1.0"` so automation can reject incompatible changes.
Diagnostics use stable codes; exception text and secrets are not exposed.

## Exit codes

| Code | Name | Meaning |
| --- | --- | --- |
| `0` | Success | The requested workflow completed |
| `2` | Validation failed | RML or SAF source contains diagnostics |
| `64` | Usage | Arguments, options, or paths are invalid |
| `66` | Input unavailable | A requested input does not exist or cannot be read |
| `78` | Configuration | Configuration, planning, rendering, or output application failed |
| `130` | Cancelled | Cancellation was requested |

## Related contracts

- [Readable Modelling Language](/docs/reference/readable-modelling-language)
- [Semantic Assembly Format](/docs/reference/readable-source-language)
- [Configuration](/docs/reference/configuration)
- [Generation plans](/docs/reference/generation-plans)
- [Template rendering](/docs/reference/template-rendering)
- [Output application](/docs/reference/output-application)
