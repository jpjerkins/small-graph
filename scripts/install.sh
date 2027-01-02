#!/bin/sh
# Install a self-contained factory root: publish small-graph and its providers (framework-dependent),
# copy the definitions, put a wrapper for each binary on PATH and link the skills.
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
prefix=${PREFIX:-${SMALL_GRAPH_HOME:-$HOME/.local/share/small-graph}}
bin_dir=${BIN_DIR:-$HOME/.local/bin}

# The definition dirs in prefix get removed, so it must never be a checkout.
mkdir -p "$prefix"
prefix=$(CDPATH= cd -- "$prefix" && pwd) # the wrapper needs an absolute path
if [ -e "$prefix/.git" ] || [ "$(CDPATH= cd -- "$prefix" && pwd -P)" = "$(CDPATH= cd -- "$root" && pwd -P)" ]; then
  echo "error: refusing to install into the checkout $prefix; set PREFIX to another folder" >&2
  exit 1
fi
home=${SMALL_GRAPH_HOME:-$prefix}
case $home in /*) ;; *) home=$PWD/$home ;; esac

dotnet publish "$root/src/SmallFactory" -c Release -o "$prefix"
dotnet publish "$root/Providers/Git/SmallGraph.Providers.Git" -c Release -o "$prefix/providers/git"
# Trailing slash works around a .NET 10.0.402 CLI bug that strips `-p:` when PublishDir ends with `dotnet`.
dotnet publish "$root/Providers/DotNet/SmallGraph.Providers.DotNet" -c Release -o "$prefix/providers/dotnet/"

for dir in flows actions skills scripts docs; do
  rm -rf "${prefix:?}/$dir"
  cp -R "$root/$dir" "$prefix/$dir"
done
mkdir -p "$prefix/capacity" "$bin_dir"
cp "$root/capacity/policy.md" "$prefix/capacity/policy.md"
cp "$root/factory.yaml" "$prefix/factory.yaml"

# Single-quote a value for sh, so paths with spaces or quotes survive.
q() { printf "'%s'" "$(printf '%s' "$1" | sed "s/'/'\\\\''/g")"; }

# Remove first: an old install left a symlink, and writing through it would overwrite the binary.
rm -f "$bin_dir/small-graph"
cat > "$bin_dir/small-graph" <<EOF
#!/bin/sh
# Written by $(q "$root/scripts/install.sh"); re-run it to update.
SMALL_GRAPH_HOME=\${SMALL_GRAPH_HOME:-$(q "$prefix")}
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

for agent in .claude .agents; do
  mkdir -p "$HOME/$agent/skills"
  for skill in intent factory-run; do
    rm -f "$HOME/$agent/skills/$skill" # not ln -f: it would follow a link to a directory
    ln -s "$home/skills/$skill" "$HOME/$agent/skills/$skill"
  done
done

echo "Installed to $prefix"
echo "Linked the intent and factory-run skills to $home/skills"
echo "Wrote wrapper $bin_dir/small-graph: runs $prefix/small-graph with SMALL_GRAPH_HOME=$prefix (unless already set)"
echo "Wrote wrapper $bin_dir/small-graph-git: the git provider small-graph launches"
echo "Wrote wrapper $bin_dir/small-graph-dotnet: the .NET provider small-graph launches"
echo "Re-run this script to update the install."
case ":$PATH:" in
  *":$bin_dir:"*) ;;
  *) echo "warning: $bin_dir is not on your PATH" >&2 ;;
esac
