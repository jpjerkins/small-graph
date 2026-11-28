#!/bin/sh
# Publish small-factory (framework-dependent) and symlink it onto PATH.
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
prefix=${PREFIX:-$HOME/.local/share/small-factory}
bin_dir=${BIN_DIR:-$HOME/.local/bin}

dotnet publish "$root/src/SmallFactory" -c Release -o "$prefix"
mkdir -p "$bin_dir"
ln -sf "$prefix/small-factory" "$bin_dir/small-factory"

echo "Published to $prefix"
echo "Linked $bin_dir/small-factory -> $prefix/small-factory"
echo "Re-run this script to update the install."
case ":$PATH:" in
  *":$bin_dir:"*) ;;
  *) echo "warning: $bin_dir is not on your PATH" >&2 ;;
esac
