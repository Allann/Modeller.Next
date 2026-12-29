---
title: Install Modeller
description: Build the Modeller CLI from source and install it as a .NET tool.
---

# Install Modeller

Modeller is the `Modeller.Cli` .NET tool, and it gives you the `modeller` command.
The tool is not published on NuGet.org yet, so you build it from source.

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and
[Git](https://git-scm.com/downloads). Modeller is tested on Windows and Linux.
macOS is not supported.

## Install

Run these commands in the folder that contains your projects:

```powershell
git clone https://github.com/Allann/Modeller.Next.git
dotnet pack Modeller.Next/src/Modeller.Cli -c Release -o modeller-packages
dotnet tool install --global Modeller.Cli --prerelease --source modeller-packages
modeller --help
```

A package that you build has the version `0.0.0-local`, which is a prerelease
version. For this reason, the command needs `--prerelease`. With `--source`, the
tool can come only from your own build.

## Update

Each build has the same version, so `dotnet tool update` does not replace the
tool. Remove it and install it again:

```powershell
git -C Modeller.Next pull
dotnet pack Modeller.Next/src/Modeller.Cli -c Release -o modeller-packages
dotnet tool uninstall --global Modeller.Cli
dotnet tool install --global Modeller.Cli --prerelease --source modeller-packages
```

## Remove

```powershell
dotnet tool uninstall --global Modeller.Cli
```
