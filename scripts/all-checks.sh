#!/usr/bin/env bash
# 全部确定性自检。不联网、不需要 provider。
#
# 为什么要有这个脚本：CI 与本地必须跑同一套。分两套必然漂移，
# 而漂移的方向总是"本地全绿、CI 红"。
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET="${DOTNET:-dotnet}"
cd "$ROOT"

# 先杀掉运行中的本项目进程：它们会锁住 bin/ 里的 DLL，
# 导致构建报 MSB3027。而构建失败后脚本继续跑，看到的是**旧产物**——
# 那会让人误以为检查通过了。
#
# **跨平台**：Windows 走 tasklist/taskkill，macOS/Linux 走 pkill。
# 只写 Windows 版的话，在 Mac 上这条会静默不生效，然后撞上它要防的那个坑。
# 在已有实例运行时可选择保留进程；若平台锁定 DLL，构建会明确失败。
if [ "${STOP_RUNNING_APPS:-1}" != "0" ]; then
for name in DougongDesktop.App DougongDesktop.AwA.Desktop DougongDesktop.AgentHost; do
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*)
      tasklist 2>/dev/null | grep -qi "^$name" \
        && taskkill //F //IM "$name.exe" >/dev/null 2>&1 || true
      ;;
    *)
      pkill -f "$name" >/dev/null 2>&1 || true
      ;;
  esac
done
fi

echo "== 构建 =="
# **必须显式判断退出码**。`set -e` 在这里不够：下面每个 dotnet run 都带
# --no-build，构建失败时它们会拿旧产物跑，结果全是绿的——
# 那就成了"构建坏了但检查全过"，比检查失败更危险。
# 这条不是理论：给设置页加反证时，构建报 CS1061，而无头检查照样 PASS。
if ! "$DOTNET" build DougongDesktop.slnx -c Release --disable-build-servers -m:1 -p:UseSharedCompilation=false; then
  echo
  echo "FAIL：构建失败。检查不能基于旧产物运行——先修构建。"
  exit 1
fi

echo
echo "== 按任务上下文检查 =="
"$DOTNET" run --project tests/DougongDesktop.TaskContext.Checks -c Release --no-build
echo
echo "== 任务交接检查 =="
"$DOTNET" run --project tests/DougongDesktop.TaskHandoff.Checks -c Release --no-build
if "$DOTNET" run --project tests/DougongDesktop.TaskHandoff.Checks -c Release --no-build -- --break=review-token > /dev/null 2>&1; then
  echo "FAIL：交接检查凭据反例未被发现"
  exit 1
fi
echo "交接检查凭据反例通过"
echo
echo "== 项目决策记忆检查 =="
"$DOTNET" run --project tests/DougongDesktop.ProjectMemory.Checks -c Release --no-build
if "$DOTNET" run --project tests/DougongDesktop.ProjectMemory.Checks -c Release --no-build -- --break=revision > /dev/null 2>&1; then
  echo "FAIL：项目决策版本冲突反例未被发现"
  exit 1
fi
echo "项目决策版本冲突反例通过"
echo
echo "== 架构守卫（正向）=="
# 留住输出：下面要用它核对"反证清单有没有漏项"。
# 漏项是静默的——脚本照样打印 ALL CHECKS PASS，但漏掉的那几条
# 从未被证明能变红。本项目已经漏过 4 条（settings-store-is-swappable 等）。
forward="$("$DOTNET" run --project tests/DougongDesktop.Architecture.Checks -c Release --no-build)"
echo "$forward"

echo
echo "== 无头 UI 检查（真实构建控件，不依赖显示链接）=="
"$DOTNET" run --project tests/DougongDesktop.Ui.Headless.Checks -c Release --no-build || {
  echo "无头 UI 检查失败"
  exit 1
}

echo
echo "== AwAUI 无头 UI 检查 =="
"$DOTNET" run --project tests/DougongDesktop.AwA.Headless.Checks -c Release --no-build

echo
echo "== 无头 UI 反证（M15/M16 新增的四条）=="
# 与架构守卫同一条规矩：没红过的检查等于没有检查。
# 这四条断言的是分类表、标题合成、两层折叠、默认档——全是本轮
# 因为"凭直觉归纳"而出过偏差的地方，更需要能变红。
ui_break_failed=0
for check in tool-categories-match-dsh-name-table group-title-matches-dsh-composition \
             two-layer-folding-matches-dsh-modes desktop-default-mode-is-standard \
             titlebar-uses-arc-slots reasoning-preview-matches-dsh-rules \
             reasoning-row-collapses-by-default turn-rail-geometry-matches-dsh \
             turn-rail-renders-one-mark-per-turn turn-rail-mark-jumps-to-its-turn \
             conversation-uses-arc-scroll-area approval-card-uses-button-variants \
             message-actions-uses-copy-button right-dock-breadcrumb-uses-arc-control \
             feedback-bar-uses-arc-feedback-actions sidebar-uses-new-arc-apis \
             terminal-panel-runs-real-pty-shell terminal-panel-encodes-key-input \
             trajectory-projection-maps-turns-and-subagents trajectory-panel-uses-arc-agent-timeline \
             workspace-picker-matches-rc3-contract sidebar-switches-grouped-and-flat-sessions \
             fs-read-roundtrips-and-classifies-previews right-dock-previews-markdown-code-and-binary \
             right-dock-tab-registry-supports-plugins-and-overrides right-dock-surface-remembers-tab-per-session \
             plugin-manager-lists-bundles-and-unloads plugins-view-shows-load-diagnostics-and-actions \
             user-question-ipc-and-draft-roundtrip ask-user-question-card-attaches-and-submits \
             goal-strip-ipc-and-projection composer-goal-strip-renders-and-dispatches \
             background-jobs-ipc-and-streaming-store background-tasks-bar-expands-streams-and-stops \
             skill-ipc-and-slash-command-projection skill-invocation-card-renders-and-expands \
             context-menu-registry-orders-overrides-and-unloads context-menu-builder-attaches-to-dock-and-conversation \
             deliverable-diff-roundtrips-and-projects-hunks deliverable-card-expands-diff-and-opens-preview \
             nuget-installer-unpacks-flat-container-and-guards-zipslip nuget-installer-hot-loads-real-plugin-from-nupkg \
             plugin-marketplace-searches-nuget-json-and-local-feeds plugins-view-marketplace-searches-validates-and-installs \
             browser-url-validator-and-history-guard-schemes browser-panel-navigates-blocks-unsafe-and-mounts-in-dock \
             conversation-pagination-slices-and-compensates-anchor conversation-load-earlier-prepends-and-updates-rail \
             dsh-popups-stretch-buttons-and-clean-tooltips settings-builtin-plugins-match-dsh-four-items \
             columns-animate-sidebar-and-rightbar-collapse experimental-plugins-ui-and-ipc-wired \
             dsh-market-and-bundles-ui-flow conversation-header-tabs-menu-and-stats-bar; do
  printf '%-42s ' "$check"
  if "$DOTNET" run --project tests/DougongDesktop.Ui.Headless.Checks \
        -c Release --no-build -- --break="$check" > /dev/null 2>&1; then
    echo "FAIL（反证未生效）"
    ui_break_failed=$((ui_break_failed + 1))
  else
    echo "OK（正确变红）"
  fi
done
if [ "$ui_break_failed" -ne 0 ]; then
  echo "$ui_break_failed 项无头反证未生效"
  exit 1
fi

echo
echo "== 架构守卫（反证：每条都必须变红）=="
# 从没红过的检查等于没有检查。这一节的价值不是"通过"，
# 而是证明"破坏架构时它真的会失败"。
failed=0
# 架构守卫三条 + slot 框架九条。每一条都必须能被破坏后变红。
checks="app-does-not-reference-sdk sdk-side-has-no-ui-dependencies ipc-depends-on-nothing-but-bcl"
checks="$checks slot-priority-overrides-default slot-priority-tie-breaks-by-registration"
checks="$checks slot-list-preserves-register-order slot-list-observable-updates"
checks="$checks slot-keyed-dispatches-by-key slot-conversation-key-is-reserved"
checks="$checks slot-unload-leaves-no-residue slot-select-panel-rejects-missing-key"
checks="$checks slot-occupant-failure-is-isolated slot-any-name-works-for-list"
checks="$checks slot-undeclared-register-throws slot-origin-defaults-to-installed"
checks="$checks ext-origin-always-installed ext-rejects-reserved-key"
checks="$checks ext-skips-non-plugin-dll ext-missing-dir-throws"
checks="$checks ext-unload-leaves-no-residue"
checks="$checks modules-list-is-explicit-and-ordered modules-list-has-no-duplicate-slot"
checks="$checks placeholder-yields-to-plugin"
checks="$checks proj-text-delta proj-tool-requested-new-item proj-tool-id-is-deterministic"
checks="$checks proj-unknown-outcome-preserved proj-unknown-event-ignored proj-outcome-mapping"
checks="$checks resync-command-roundtrips resync-request-carries-session diag-uiplugin-has-phase"
# 读取循环的容错。前两条在修复前的代码上实测会红（未知判别器让整条连接断掉），
# 第三条防过度兜底：改成 catch(Exception) 才会红。
checks="$checks readloop-unknown-event-keeps-connection readloop-unknown-command-keeps-connection"
checks="$checks readloop-bug-is-not-swallowed readloop-missing-field-is-not-skipped"
checks="$checks user-only-skill-loads-on-explicit-invocation"
checks="$checks tool-durations-passed-through tool-null-duration-stays-null"
checks="$checks reasoning-separate-from-text plan-replaces-wholesale plan-tool-comes-from-sdk"
checks="$checks caps-table-beats-guess max-output-never-eats-context budget-check-comes-from-sdk"
checks="$checks caps-no-pathological-out-ge-ctx"
checks="$checks approval-duplicate-answer-denied approval-session-scope-is-narrow"
checks="$checks approval-silence-is-denial approval-channel-failure-denies"
checks="$checks approval-deny-and-stop-really-stops"
checks="$checks fs-list-rejects-escape dock-unimplemented-tabs-are-labeled fs-list-roundtrips"
checks="$checks ipc-every-message-is-registered desktop-types-actually-registered ipc-source-gen-aot-ready"
checks="$checks feedback-rating-roundtrips context-items-have-unique-ids"
# 行为等价：迁移后线上格式必须没变（不是"编译通过"就算完成）
checks="$checks wire-enum-format wire-null-omitted wire-cross-version-compat"
checks="$checks diff-detects-add-modify-delete diff-ignores-same-content dock-directory-nav-is-two-way"
checks="$checks cols-match-dsh-constants cols-sidebar-default-280 cols-rightbar-yields-first"
checks="$checks cols-rightbar-drops-before-center cols-rightbar-default-45pct"
checks="$checks cols-responsive-breakpoints color-mix-matches-css"
checks="$checks arc-and-avalonia-version-pair progress-table-matches-its-rows"
checks="$checks arc-packages-register-their-builder"
checks="$checks frame-ground-is-page-not-sidebar"
checks="$checks dsh-tokens-complete dsh-tokens-themes-differ titlebar-tokens-match-dsh"
# P8g 中区会话域：期望值照 dsh 源码写，不是从我们的常量反推
checks="$checks chat-follow-threshold-is-25 chat-bubble-width-is-two-sided"
checks="$checks chat-content-width-clamps chat-gaps-are-three-tiered chat-no-fake-streaming-caret"
checks="$checks chat-colors-come-from-tokens chat-stopped-badge-needs-finished-turn"
checks="$checks ui-fonts-work-on-macos titlebar-branches-for-macos"
# M12：助手正文必须走 Arc 默认服务（代码块的语言标签/高亮/复制都是 Arc 给的）
checks="$checks markdown-codeblock-uses-arc-defaults"
checks="$checks sdk-files-stay-contained experimental-plugins-runtime-capabilities"
checks="$checks dsh-market-index-validation-search-and-ipc dsh-plugin-manager-transactions-and-rollback"
checks="$checks dsh-sidecar-real-node-bridge-and-crash-recovery dsh-builtin-plugins-real-execution"
# P8a 附带的三条行为检查。**曾经漏在这里**：它们一直在正向区 PASS，
# 却从未进反证清单——脚本照样报 ALL CHECKS PASS，等于这三条从没被验证过。
checks="$checks settings-store-is-swappable platform-calls-stay-in-adapters"
checks="$checks run-clock-excludes-failure run-clock-counts-waiting"

# 漏项自保：正向跑出来的每一条都必须出现在上面的清单里。
# 只靠人眼看清单，下一次加检查时一定还会漏——这个循环会先喊出来。
missing=""
for slug in $(echo "$forward" | sed -n 's/^PASS  \([a-z0-9-]*\)$/\1/p'); do
  case " $checks " in
    *" $slug "*) ;;
    *) missing="$missing $slug" ;;
  esac
done
if [ -n "$missing" ]; then
  echo "FAIL（以下检查没有反证：$missing ）"
  echo "     加到上面的 checks 清单，否则它们从未被证明能变红。"
  exit 1
fi

for check in $checks; do
  printf '%-36s ' "$check"
  if "$DOTNET" run --project tests/DougongDesktop.Architecture.Checks \
        -c Release --no-build -- --break="$check" > /dev/null 2>&1; then
    echo "FAIL（反证未生效：检查没有失败，说明它抓不到真违规）"
    failed=$((failed + 1))
  else
    echo "OK（正确变红）"
  fi
done

echo
if [ "$failed" -eq 0 ]; then
  echo "ALL CHECKS PASS"
else
  echo "$failed 项反证未生效"
  exit 1
fi
