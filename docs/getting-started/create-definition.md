---
title: Create a definition
description: Create an RML context and grow it into a multi-file model.
---

# Create a definition

If you do not know yet what to put in a model, start with
[Learn to model](/docs/guides/learn-to-model). This page explains the files.

Modeller definitions use Readable Modelling Language (RML) and the
`.modeller` extension. Begin with one complete, independently valid file:

```text
rml 1.0

context Acme Bookings
  version 1.0.0
end

entity Booking
  field Booking date
    type date
  end
  field Notes
    type text
    optional
  end
end
```

Save it as `model/context.modeller`. Names are business-facing and may contain
spaces. References to another definition use its readable name in quotes.

As the model grows, split declarations into folders such as `entities`,
`enumerations`, `facts`, `rules`, and `behaviours`. Declare every file in the
workspace's `.modeller/config.json`; validation and generation do not scan the
disk for undeclared inputs. Run `modeller validate` to check all declared files
together.

Use these references while authoring:

- [RML 1.0 schema and syntax](/docs/reference/readable-modelling-language)
- [Definition kinds](/docs/concepts/definitions)
- [Data types](/docs/concepts/data-types)
- [Child Care multi-file example](/docs/reference/reference-project)

Routine definition files contain no UUIDs. Stable identities live in
`.modeller/identities.json` and are owned by tooling. Run `modeller identities` to
create that file, and run it again after you add, move, rename, or delete a
definition. Keep the file in source control, but do not edit it.
