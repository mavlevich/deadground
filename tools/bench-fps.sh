#!/usr/bin/env bash
# Repeatable live GPU FPS and draw-call regression check on Ustye.
# Usage:
#   ./tools/bench-fps.sh               # Windowed 1280x800 check (default)
#   ./tools/bench-fps.sh --fullscreen  # Native fullscreen (including 5K/6K Retina) check
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO_ROOT"

MODE="windowed"
MAX_P50_MS="18.5"
MAX_CPU_MS="4.0"
MAX_DRAW_CALLS="720"
CAM_SIZE="120"
EXTRA_ARGS=()

for arg in "$@"; do
    case "$arg" in
        --fullscreen)
            MODE="fullscreen"
            MAX_P50_MS="28.5"
            MAX_CPU_MS="4.5"
            MAX_DRAW_CALLS="740"
            CAM_SIZE="180"
            EXTRA_ARGS+=("--fullscreen")
            ;;
        --no-build)
            NO_BUILD=1
            ;;
        *)
            echo "Unknown option: $arg (supported: --fullscreen, --no-build)" >&2
            exit 2
            ;;
    esac
done

CLIENT_FLAGS=(--no-import)
if [[ "${NO_BUILD:-0}" == "1" ]]; then
    CLIENT_FLAGS+=(--no-build)
fi

echo "Running Ustye FPS budget check ($MODE: P50 <= ${MAX_P50_MS}ms, CPU <= ${MAX_CPU_MS}ms, DrawCalls <= ${MAX_DRAW_CALLS})..."
OUTPUT="$(./tools/run-client.sh "${CLIENT_FLAGS[@]}" -- \
    --scenario ustye-ground \
    --vsync off \
    --camera-size "$CAM_SIZE" \
    --benchmark-pan \
    --benchmark-frames 90 \
    --benchmark-quit \
    ${EXTRA_ARGS[@]+"${EXTRA_ARGS[@]}"} 2>&1)"

echo "$OUTPUT" | grep -E "Resolution:|Frame Interval P50:|Frame Interval P95:|Mean CPU Work:|Draw Calls:|Primitives:" || true

BENCH_OUTPUT="$OUTPUT" python3 - "$MODE" "$MAX_P50_MS" "$MAX_CPU_MS" "$MAX_DRAW_CALLS" <<'EOF'
import os, re, sys

mode, max_p50, max_cpu, max_draws = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4])
text = os.environ.get("BENCH_OUTPUT", "")

m_p50 = re.search(r"Frame Interval P50:\s*([0-9.]+)\s*ms", text)
m_cpu = re.search(r"Mean CPU Work:\s*([0-9.]+)\s*ms", text)
m_draws = re.search(r"Draw Calls:\s*mean\s*([0-9.]+)", text)

if not (m_p50 and m_cpu and m_draws):
    print("FPS_BUDGET_FAIL: Could not parse benchmark report.", file=sys.stderr)
    sys.exit(1)

p50, cpu, draws = float(m_p50.group(1)), float(m_cpu.group(1)), float(m_draws.group(1))
fps = 1000.0 / p50 if p50 > 0 else 0.0
failures = []
if p50 > max_p50:
    failures.append(f"P50 frame time {p50:.2f}ms ({fps:.1f} FPS) > budget {max_p50:.2f}ms")
if cpu > max_cpu:
    failures.append(f"Mean CPU {cpu:.2f}ms > budget {max_cpu:.2f}ms")
if draws > max_draws:
    failures.append(f"Mean Draw Calls {draws:.0f} > budget {max_draws:.0f}")

if failures:
    print(f"FPS_BUDGET_FAIL ({mode}): " + "; ".join(failures), file=sys.stderr)
    sys.exit(1)

print(f"FPS_BUDGET_OK ({mode}): P50={p50:.2f}ms ({fps:.1f} FPS), CPU={cpu:.2f}ms, DrawCalls={draws:.0f}")
EOF
