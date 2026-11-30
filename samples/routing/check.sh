# Fails on its first execution, then passes. State lives in .attempt in the workspace.
n=$(cat .attempt 2>/dev/null || echo 0); n=$((n+1)); echo $n > .attempt
if [ "$n" -le "${FAILURES:-1}" ]; then echo "boom"; exit 1; fi
mkdir -p cov/a && printf '<coverage line-rate="0.95" />' > cov/a/coverage.cobertura.xml
