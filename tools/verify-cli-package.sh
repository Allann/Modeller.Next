#!/usr/bin/env bash
# Installs a packed Modeller.Cli in a temporary folder and uses it as a new user does: it follows the
# Quick start page, and then checks the Ordering sample. It does not change the installed global tools.
#
# Usage: tools/verify-cli-package.sh <package folder> <version>
set -euo pipefail

packages=$(cd "$1" && pwd)
version=$2
repository=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
echo "Working folder: $work"

# Only the local folder is a source, so an already published package cannot be tested by mistake.
dotnet tool install Modeller.Cli --tool-path "$work/tool" --version "$version" --source "$packages"
modeller="$work/tool/modeller"

[[ "$("$modeller" --version)" == "$version"* ]] || { echo "The tool does not report version $version."; exit 1; }
"$modeller" --help

echo "== Quick start =="
mkdir -p "$work/quick-start/model"
cd "$work/quick-start"
"$modeller" init
tr -d '\r' < "$repository/docs/getting-started/quick-start.md" |
  awk '/^```text$/ { getline; if ($0 == "rml 1.0") inside = 1 } /^```$/ { if (inside) exit } inside' > model/context.modeller
[[ -s model/context.modeller ]] || { echo "The Quick start page has no RML example."; exit 1; }
sed 's|"sources": \[\]|"sources": ["model/context.modeller"]|' .modeller/config.json > config.tmp
mv config.tmp .modeller/config.json
"$modeller" validate
"$modeller" identities
"$modeller" identities --check

echo "== Ordering sample =="
cp -r "$repository/samples/ordering" "$work/ordering"
cd "$work/ordering"
"$modeller" validate
"$modeller" generate --workspace . --dry-run

echo "Package $version works."
