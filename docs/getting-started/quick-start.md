---
title: Quick start
description: Take a Modeller definition from an empty folder to repeatable generation.
---

# Quick start

This guide is for people using Modeller in their own project. Commands that
build Modeller's source repository are intentionally kept out of this path.

## 1. Create and open a project folder

```powershell
mkdir Acme.Bookings
cd Acme.Bookings
git init
code .
```

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download),
[Git](https://git-scm.com/downloads), and VS Code.

## 2. Install Modeller

The CLI is not published as a package yet, so you build it from source. Run these
commands in your project folder. They put the source next to your project, not in
it:

```powershell
cd ..
git clone https://github.com/Allann/Modeller.Next.git
dotnet pack Modeller.Next/src/Modeller.Cli -c Release -o modeller-packages
dotnet tool install --global Modeller.Cli --prerelease --source modeller-packages
cd Acme.Bookings
modeller --help
```

See [Install Modeller](/docs/getting-started/install-modeller) to update or remove
the tool. If you do not want to install anything, use the
[playground](https://modeller.website/playground?tutorial=1) in your browser.

## 3. Initialize and write the definition

```powershell
modeller init
mkdir model
```

Create `model/context.modeller`:

```text
rml 1.0

context Acme Bookings
  version 1.0.0
end

entity Booking
  field Booking date
    type date
  end
end
```

Add the file to the `sources` array in `.modeller/config.json`:

```json
"sources": ["model/context.modeller"]
```

Modeller reads only the files in this list. The complete syntax is in the
[RML schema and language reference](/docs/reference/readable-modelling-language).

## 4. Add editor support and validate

Install the **Modeller RML** VS Code extension, then reopen the folder. It
provides `.modeller` syntax highlighting and live language-server diagnostics.
See [Set up VS Code](/docs/getting-started/vscode) for Marketplace, VSIX, and
language-server setup.

Validate the workspace at the command line as well:

```powershell
modeller validate
```

Success is reported as `Valid: no diagnostics in 1 source file.` and returns
exit code `0`.
Use `--format json` in scripts and CI. See
[Verify definitions](/docs/getting-started/verify-definition) for multi-file
models and exit codes.

## 5. Create the identity registry

Generated output must stay connected to the same definition when you rename or
move that definition. For this, Modeller gives each definition a permanent
identity. Create the file that keeps the identities:

```powershell
modeller identities
```

The command writes `.modeller/identities.json`. Commit this file, and do not edit
it. Run the command again after you add, move, rename, or delete a definition.
See [`identities`](/docs/reference/modeller-cli#identities).

## 6. Configure and preview generation

Generation needs more than the minimal file produced by `init`. Configure:

- `sources`: every `.modeller` file in the context;
- `templatePack`: a project-relative path to a pinned template pack;
- `identityRegistry`: the file from step 5. You need this setting only when the
  file is not `.modeller/identities.json`;
- `parameters.projectName` and the language-specific parameter block;
- `logicalOutputRoot` and `ownershipManifest`.

The current prerelease does not download a starter template pack during
`modeller init`. Until starter distribution is available, copy the template pack
from a supported starter such as the
[Child Care reference project](/docs/reference/reference-project), then adapt
its configuration. Do not copy its identity registry, because the identities
belong to the definitions of that project.

Preview before writing anything:

```powershell
modeller generate --workspace . --dry-run
modeller generate --workspace .
```

The first command shows creates, changes, conflicts, and removals without
writing files. The second applies the same safe, ownership-tracked plan. See
[Run the initial generation](/docs/getting-started/initial-generation).

## 7. Keep generated output current

After manual generation succeeds, add the incremental MSBuild target from
[Automatic generation](/docs/getting-started/automatic-generation). A build
then runs `modeller generate --workspace ...` only when a `.modeller` input,
configuration file, or template changes.

The finished lifecycle is:

```text
edit RML -> editor diagnostics -> CLI validation -> identities -> dry-run -> generation -> build
```
