#!/usr/bin/env bash
# Task init: one worktree, one database clone, one port.
# Built from .workflow/PROJECT_FACTS.md - do not hardcode anything here that is not recorded there.
set -euo pipefail
TASK_ID="${1:?usage: task-init.sh <task-id> <slug>}"
SLUG="${2:?usage: task-init.sh <task-id> <slug>}"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORKTREE="../wt-${TASK_ID}"
BRANCH="task/${TASK_ID}-${SLUG}"
PORT=$((5100 + 10#${TASK_ID}))
SANDBOX_DB="${REPO_ROOT}/App_Data/enhance.db"
TASK_DB="${REPO_ROOT}/App_Data/e2e_task_${TASK_ID}.db"
echo "repo: ${REPO_ROOT}"; echo "worktree: ${WORKTREE}"; echo "branch: ${BRANCH}"; echo "port: ${PORT}"; echo "database: ${TASK_DB}"
if [ ! -f "${SANDBOX_DB}" ]; then echo "sandbox database missing; run the app once in the main worktree" >&2; exit 1; fi
git -C "${REPO_ROOT}" worktree add "${WORKTREE}" -b "${BRANCH}"
cp "${SANDBOX_DB}" "${TASK_DB}"
echo "start with: cd ${WORKTREE} && ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Sqlite='Data Source=App_Data/e2e_task_${TASK_ID}.db' dotnet run --urls http://localhost:${PORT}"
