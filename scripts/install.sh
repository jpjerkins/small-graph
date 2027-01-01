#!/bin/sh
# Publish small-graph and its providers (framework-dependent) and put a wrapper for each on PATH.
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
prefix=${PREFIX:-$HOME/.local/share/small-graph}
bin_dir=${BIN_DIR:-$HOME/.local/bin}

dotnet publish "$root/src/SmallFactory" -c Release -o "$prefix"
dotnet publish "$root/Providers/Git/SmallGraph.Providers.Git" -c Release -o "$prefix/providers/git"
# Trailing slash works around a .NET 10.0.402 CLI bug that strips `-p:` when PublishDir ends with `dotnet`.
dotnet publish "$root/Providers/DotNet/SmallGraph.Providers.DotNet" -c Release -o "$prefix/providers/dotnet/"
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

rm -f "$bin_dir/small-graph-git"
cat > "$bin_dir/small-graph-git" <<EOF
#!/bin/sh
exec $(q "$prefix/providers/git/small-graph-git") "\$@"
EOF
chmod +x "$bin_dir/small-graph-git"

rm -f "$bin_dir/small-graph-dotnet"
cat > "$bin_dir/small-graph-dotnet" <<EOF
#!/bin/sh
exec $(q "$prefix/providers/dotnet/small-graph-dotnet") "\$@"
EOF
chmod +x "$bin_dir/small-graph-dotnet"

echo "Published to $prefix"
echo "Wrote wrapper $bin_dir/small-graph: runs $prefix/small-graph with SMALL_GRAPH_HOME=$root (unless already set)"
echo "Wrote wrapper $bin_dir/small-graph-git: the git provider small-graph launches"
echo "Wrote wrapper $bin_dir/small-graph-dotnet: the .NET provider small-graph launches"
echo "Re-run this script to update the install, or after moving the repo."
case ":$PATH:" in
  *":$bin_dir:"*) ;;
  *) echo "warning: $bin_dir is not on your PATH" >&2 ;;
esac
