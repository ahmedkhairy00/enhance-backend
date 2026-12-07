#!/usr/bin/env bash
# Removes a task worktree and its cloned database. Destructive: run only after the user confirms.
set -euo pipefail
TASK_ID="${1:?usage: task-cleanup.sh <task-id>}"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
echo "will remove ../wt-${TASK_ID} and App_Data/e2e_task_${TASK_ID}.db"
read -r -p "confirm (yes/no): " answer
[ "${answer}" = "yes" ] || { echo "aborted"; exit 1; }
git -C "${REPO_ROOT}" worktree remove "../wt-${TASK_ID}"
rm -f "${REPO_ROOT}/App_Data/e2e_task_${TASK_ID}.db"
echo done
