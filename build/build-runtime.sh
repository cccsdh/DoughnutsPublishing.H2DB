#!/bin/sh
# Builds the trimmed Java runtime for the platform this runs on: build-runtime.sh <jdk home> <output directory>
# The output directory must not exist yet.
set -e
# java.*: what the engine uses. jdk.compiler: CREATE ALIAS with Java source. jdk.charsets and jdk.localedata: CSV files in
# other encodings and SET COLLATION. java.desktop is left out: only H2's graphical console needs it.
"$1/bin/jlink" --module-path "$1/jmods" \
  --add-modules java.base,java.compiler,java.instrument,java.management,java.naming,java.scripting,java.sql,jdk.net,jdk.unsupported,jdk.compiler,jdk.charsets,jdk.localedata \
  --strip-debug --no-header-files --no-man-pages --compress zip-9 --output "$2"
# jlink replaces repeated licence files with symbolic links, which NuGet packages cannot hold
find "$2/legal" -type l | while read -r link; do cp -L "$link" "$link.tmp" && mv -f "$link.tmp" "$link"; done
