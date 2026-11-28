#!/bin/sh
# Publish small-graph (framework-dependent) and put a wrapper for it on PATH.
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
prefix=${PREFIX:-$HOME/.local/share/small-graph}
bin_dir=${BIN_DIR:-$HOME/.local/bin}

dotnet publish "$root/src/SmallFactory" -c Release -o "$prefix"
prefix=$(CDPATH= cd -- "$prefix" && pwd) # the wrapper needs an absolute path
mkdir -p "$bin_dir"

# Single-quote a value for sh, so paths with spaces or quotes survive.
q() { printf "'%s'" "$(printf '%s' "$1" | sed "s/'/'\\\\''/g")"; }

# Remove first: an old install left a symlink, and writing through it would overwrite the binary.
rm -f "$bin_dir/small-graph"
cat > "$bin_dir/small-graph" <<EOF
#!/bin/sh
# Written by $(q "$root/scripts/install.sh"); re-run it if the repo moves.
SMALL_GRAPH_HOME=\${SMALL_GRAPH_HOME:-$(q "$root")}
export SMALL_GRAPH_HOME
exec $(q "$prefix/small-graph") "\$@"
EOF
chmod +x "$bin_dir/small-graph"

echo "Published to $prefix"
echo "Wrote wrapper $bin_dir/small-graph: runs $prefix/small-graph with SMALL_GRAPH_HOME=$root (unless already set)"
echo "Re-run this script to update the install, or after moving the repo."
case ":$PATH:" in
  *":$bin_dir:"*) ;;
  *) echo "warning: $bin_dir is not on your PATH" >&2 ;;
esac
