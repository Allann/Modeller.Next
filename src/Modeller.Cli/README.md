# Modeller

Modeller lets you describe a business domain in readable text files, and
generates code from that description. This package installs the `modeller`
command.

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet tool install --global Modeller.Cli
modeller --help
```

| Command | What it does |
| --- | --- |
| `modeller init` | Creates the configuration file |
| `modeller validate` | Checks your definitions |
| `modeller identities` | Creates or updates the identity registry |
| `modeller generate` | Previews or writes the generated code |

## Learn more

- [Quick start](https://modeller.wiki/docs/getting-started/quick-start)
- [Learn to model](https://modeller.wiki/docs/guides/learn-to-model)
- [CLI reference](https://modeller.wiki/docs/reference/modeller-cli)
- [Try it in your browser](https://modeller.website/playground?tutorial=1)
