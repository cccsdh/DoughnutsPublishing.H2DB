#!/bin/sh
# Packs everything into artifacts/packages: pack.sh <folder holding win-x64 and/or linux-x64 made by build-runtime.sh> [version]
# Without a version, the one in Directory.Build.props is used.
set -e
cd "$(dirname "$0")/.."
runtimes=$(cd "$1" && (pwd -W 2>/dev/null || pwd))
version=${2:+-p:Version=$2}
for p in DoughnutsPublishing.H2DB DoughnutsPublishing.H2DB.Data DoughnutsPublishing.H2DB.EntityFrameworkCore DoughnutsPublishing.H2DB.Server; do dotnet pack $p -c Release $version -o artifacts/packages -v q; done
for r in win-x64 linux-x64; do
  [ -d "$runtimes/$r" ] || continue
  dotnet pack DoughnutsPublishing.H2DB.Server.Runtime -c Release $version -p:Platform_Rid=$r -p:RuntimeDir="$runtimes/$r" -o artifacts/packages -v q
done
