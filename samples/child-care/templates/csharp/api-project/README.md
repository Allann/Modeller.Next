# C# api-project pack

This reusable pack projects a complete canonical context into a compiling
ASP.NET Core Minimal API host. It exercises every scope the generation
engine supports and produces a materially deeper output tree than
`domain-project/`, which makes it useful for realistic generation testing:

- **context** (once): solution, csproj, `Program.cs`, global usings,
  `appsettings.json`, `Properties/launchSettings.json` (the API listens on
  `http://localhost:5000`), and the `IEndpointModule` marker interface that
  `Program.cs` discovers via reflection at startup — no per-entity wiring is
  hand-written, so the project-level templates stay entity-agnostic.
- **entity** (per Entity): a record with a synthetic `Id`, an
  interface-plus-in-memory repository pair, `Create`/`Update`/`Delete`
  command handlers, `Get`/`List` query handlers, and a Minimal API endpoint
  module exposing CRUD over `/api/{entity}`. All five files go in
  `Features/{entity}/` and share the `Features.{entity}Feature` namespace. The
  `Feature` suffix prevents a clash between the namespace and the entity type.
- **enumeration** (per Enumeration): a plain C# enum.
- **rule** (per Rule): the facts record and evaluator (as in
  `domain-project/`), plus an endpoint module that evaluates the rule over
  posted facts at `/api/rules/{rule}`. Both files go in the shared `Rules/`
  folder, because more than one behaviour can require the same rule.
- **behaviour** (per Behaviour): a static class with one method for each
  transition (as in `domain-project/`), plus an endpoint module with one
  endpoint for each transition at `/api/behaviours/{behaviour}/{transition}`.
  The caller selects the transition. If the current stage is not the source
  stage or the guard is false, the stage does not change. Both files go in the
  feature folder of the entity that the behaviour is declared `for`.

Repositories, command/query handlers, and endpoint modules are registered in
`Program.cs` purely by reflecting over the compiled assembly for naming
conventions (`I*Repository`, `*Handler`, `IEndpointModule` implementations),
since project-level (`context` scope) templates never see the list of
entities, rules, or behaviours in the context — only per-definition templates
do. None of the output recipes name a Child Care definition.
