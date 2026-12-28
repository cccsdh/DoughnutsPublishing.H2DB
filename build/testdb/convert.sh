#!/bin/sh
# Converts a Readerware 4 book database (HSQLDB 1.8) to the H2 file that the tests use by default.
# Usage: convert.sh <folder with the .script/.data/.backup/.properties files> [output file ending in .mv.db]
# Needs a JDK (JAVA_HOME). The source is only copied. Borrowers and loans are left out, because they are about people.
# The result holds someone's own library, book descriptions and cover pictures: do not commit or publish it.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
if command -v cygpath > /dev/null; then native() { cygpath -m "$1"; }; sep=';'; else native() { echo "$1"; }; sep=':'; fi
java="$JAVA_HOME/bin/java"
data=${LOCALAPPDATA:-${XDG_DATA_HOME:-$HOME/.local/share}}
out=${2:-$data/DoughnutsPublishing/H2DB/testdata/readerware.mv.db}
[ ! -e "$out" ] || { echo "$out exists already; move it away first" >&2; exit 1; }

tables="DBCATALOG40 READERWARE READERWARE_VOLUMES READERWARE_CHAPTERS THUMB_IMAGES FULL_IMAGES CONTRIBUTOR PUBLISHER_LIST
  PUBLICATION_PLACE_LIST EDITION_LIST LANGUAGE_LIST SIGNED_LIST READING_LEVEL_LIST TYPE_LIST FORMAT_LIST SERIES_LIST MY_RATING_LIST
  CONDITION_LIST CATEGORY_LIST LOCATION_LIST SOURCE_LIST PURCHASE_PLACE_LIST OWNER_LIST STATUS_LIST USER_LIST PREFERENCES"

work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
curl -sSf -o "$work/hsqldb.jar" https://repo1.maven.org/maven2/org/hsqldb/hsqldb/1.8.0.10/hsqldb-1.8.0.10.jar
echo "b04b3b3ac295d497c87230eeb4f888327a5a15b9c3c1567db202a51d83ac9e41  $work/hsqldb.jar" | sha256sum -c - > /dev/null
mkdir "$work/source"
for ext in script data backup properties; do cp "$1"/*."$ext" "$work/source/db.$ext"; done

w=$(native "$work")
"$java" -cp "$w/hsqldb.jar" "$(native "$here/Readerware.java")" export "$w/source/db" "$w/rows" $tables
dotnet run "$(native "$here/load.cs")" "$w/source/db.script" "$w/rows" "$w/new" $tables
"$java" -cp "$w/hsqldb.jar$sep$(native "$(ls "$here"/../../DoughnutsPublishing.H2DB.Server/obj/engine/h2-*.jar | head -1)")" \
  "$(native "$here/Readerware.java")" verify "$w/source/db" "$w/new" $tables
mkdir -p "$(dirname "$out")"
mv "$work/new.mv.db" "$out"
echo "Created $out"
