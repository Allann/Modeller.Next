---
title: Verify definitions
description: Validate RML from VS Code, the CLI, and CI.
---

# Verify definitions

Run this command in the folder that contains `.modeller`:

```powershell
modeller validate
```

The command compiles every file in the `sources` array of
`.modeller/config.json` together, so it also checks references between files. It
does not need a template pack. A valid workspace prints
`Valid: no diagnostics in 1 source file.`, with the number of files that it read.
If that number is too low, add the missing files to `sources`.

An error shows the file, line, column, and a stable code:

```text
model/orderline.modeller:2:3: rml.reference.unresolved: RML reference 'Missing' could not be resolved.
```

A valid workspace can also show a hint, for example a stage that no behaviour
reaches. A hint is a question, not an error, and the exit code stays `0`. See
[Modelling hints](/docs/reference/modelling-hints).

To validate a workspace in a different folder, use `--workspace <path>`.

For CI and other automation, use versioned JSON output:

```powershell
modeller validate --format json
```

The payload contains `outputVersion`, `valid`, and ordered diagnostics. Exit
code `0` means valid; `2` means that the model has errors. Usage, missing-input, and
configuration failures use distinct exit codes documented in the
[CLI reference](/docs/reference/modeller-cli#exit-codes).

## Identities

You do not write identity values, and a workspace without an identity registry is
valid. If the workspace has a registry, `validate` checks it after the model. A
registry that does not match the sources gives
`workspace.identity-registry.out-of-sync` and exit code `78`. This is a
configuration problem, not an error in your model. Run
[`modeller identities`](/docs/reference/modeller-cli#identities) to update the
registry, and commit the file with your change.

In CI, use `modeller identities --check`. It writes nothing, and it fails when the
registry is missing or does not match the sources.

## Check generation

When the workspace has a template pack, also preview generation in CI:

```powershell
modeller generate --workspace . --dry-run
```
