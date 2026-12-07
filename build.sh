#!/usr/bin/env bash
#
# VesselPainter build script for Git Bash on Windows
#
# Builds src/VesselPainter.csproj with MSBuild (Visual Studio) and copies the repository's GameData folder into the
# KSP GameData folder, overwriting the files there (nothing is deleted in KSP). With --branch it first fetches a remote
# branch, switches to it and brings it up to date.
#
# Usage (from anywhere):
#   ./build.sh                                 Release build, then copy
#   ./build.sh -c Debug                        Debug build, then copy
#   ./build.sh --no-build                      only copy
#   ./build.sh --ksp-root "/d/KSP"             another KSP installation
#   ./build.sh --zip                           Release build, copy, then pack Foothold-<version>.zip
#   ./build.sh -b feature/x                    fetch origin/feature/x, switch to it, build, copy
#   ./build.sh -b master --remote upstream     the same with another remote
#   ./build.sh --cleanup-prs                   delete local and GitHub branches of merged pull requests (asks first)
#   ./build.sh --cleanup-prs --dry-run         only list them
#
# KSP folder: --ksp-root, else the KSPRoot environment variable, else the folder below.

set -euo pipefail

project="VesselPainter"

ksp_root="${KSPRoot:-/c/Git/Kerbal Space Program}"
configuration="Release"
no_build=0
branch=""
remote="origin"
cleanup_prs=0
dry_run=0
make_zip=0
# the branch pull requests are merged into, and branches that are never deleted
base_branch="master"
protected_branches=("Dev" "master" "main" "HEAD")

usage() {
    sed -n '2,21p' "$0" | sed 's/^# \{0,1\}//'
}

fail() {
    echo -e "\e[31mError: $*\e[0m" >&2
    exit 1
}

info() {
    echo -e "\e[36m$*\e[0m"
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        -c|--configuration) configuration="${2:?missing configuration}"; shift 2 ;;
        --no-build)         no_build=1; shift ;;
        --ksp-root)         ksp_root="${2:?missing KSP folder}"; shift 2 ;;
        -b|--branch)        branch="${2:?missing branch}"; shift 2 ;;
        --remote)           remote="${2:?missing remote}"; shift 2 ;;
        --cleanup-prs)      cleanup_prs=1; shift ;;
        --dry-run)          dry_run=1; shift ;;
        --zip)              make_zip=1; shift ;;
        -h|--help)          usage; exit 0 ;;
        *)                  usage; fail "unknown option: $1" ;;
    esac
done

[[ "$configuration" == "Release" || "$configuration" == "Debug" ]] || fail "configuration must be Release or Debug"
[[ $make_zip -eq 0 || "$configuration" == "Release" ]] || fail "--zip needs a Release build"

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"


is_protected() {
    local name="$1" current="$2" p
    [[ "$name" == "$current" ]] && return 0
    for p in "${protected_branches[@]}"; do
        [[ "$name" == "$p" ]] && return 0
    done
    return 1
}


# Deletes the local and remote branches of merged pull requests:
#  - branches whose commits are all in $remote/$base_branch (merged with a merge commit)
#  - with the GitHub CLI (gh, logged in): also branches of merged pull requests that were squashed or rebased,
#    but only while the branch still points at the commit that was merged (nothing added afterwards)
# Never: Dev, master, main, the current branch. Asks before deleting anything.
cleanup_merged_branches() {
    command -v git >/dev/null || fail "git not found"
    local base="$remote/$base_branch"
    local current
    current="$(git -C "$repo" rev-parse --abbrev-ref HEAD)"

    info "Fetching $remote (and pruning branches deleted there) ..."
    git -C "$repo" fetch --prune "$remote" || fail "git fetch $remote failed"
    git -C "$repo" rev-parse --verify --quiet "$base" >/dev/null || fail "$base not found"

    declare -A local_branches=() remote_branches=()
    local name

    # merged with a merge commit: everything is in the base branch
    while read -r name; do
        [[ -z "$name" ]] && continue
        is_protected "$name" "$current" || local_branches["$name"]="merged"
    done < <(git -C "$repo" for-each-ref --format='%(refname:short)' --merged "$base" refs/heads)

    while read -r name; do
        [[ -z "$name" ]] && continue
        is_protected "$name" "$current" || remote_branches["$name"]="merged"
    done < <(git -C "$repo" for-each-ref --format='%(refname:lstrip=3)' --merged "$base" "refs/remotes/$remote")

    # squashed / rebased pull requests: ask GitHub
    if command -v gh >/dev/null && gh auth status >/dev/null 2>&1; then
        info "Asking GitHub for merged pull requests ..."
        local oid tip
        while read -r name oid; do
            [[ -z "$name" ]] && continue
            is_protected "$name" "$current" && continue
            tip="$(git -C "$repo" rev-parse --verify --quiet "refs/heads/$name" || true)"
            if [[ -n "$tip" && "$tip" == "$oid" && -z "${local_branches[$name]:-}" ]]; then
                local_branches["$name"]="merged pull request"
            fi
            tip="$(git -C "$repo" rev-parse --verify --quiet "refs/remotes/$remote/$name" || true)"
            if [[ -n "$tip" && "$tip" == "$oid" && -z "${remote_branches[$name]:-}" ]]; then
                remote_branches["$name"]="merged pull request"
            fi
        done < <(cd "$repo" && gh pr list --state merged --limit 500 --json headRefName,headRefOid,isCrossRepository \
                    --jq '.[] | select(.isCrossRepository | not) | "\(.headRefName) \(.headRefOid)"')
    else
        echo "GitHub CLI (gh) not found or not logged in: only branches merged with a merge commit are found."
    fi

    if [[ ${#local_branches[@]} -eq 0 && ${#remote_branches[@]} -eq 0 ]]; then
        info "No branches of merged pull requests to delete."
        return
    fi

    echo
    if [[ ${#local_branches[@]} -gt 0 ]]; then
        echo "Local branches:"
        for name in $(printf '%s\n' "${!local_branches[@]}" | sort); do
            echo "  $name  (${local_branches[$name]})"
        done
    fi
    if [[ ${#remote_branches[@]} -gt 0 ]]; then
        echo "Branches on $remote:"
        for name in $(printf '%s\n' "${!remote_branches[@]}" | sort); do
            echo "  $name  (${remote_branches[$name]})"
        done
    fi
    echo

    if [[ $dry_run -eq 1 ]]; then
        info "Dry run: nothing deleted."
        return
    fi
    local answer
    read -r -p "Delete these branches? [y/N] " answer
    if [[ "$answer" != "y" && "$answer" != "Y" ]]; then
        info "Nothing deleted."
        return
    fi

    for name in $(printf '%s\n' "${!local_branches[@]}" | sort); do
        if [[ "${local_branches[$name]}" == "merged" ]]; then
            # -d: git refuses if the branch isn't fully merged after all
            git -C "$repo" branch -d "$name" || echo "Kept $name"
        else
            # squashed pull request: its commits aren't in the base branch, but the branch is exactly what was merged
            git -C "$repo" branch -D "$name" || echo "Kept $name"
        fi
    done
    if [[ ${#remote_branches[@]} -gt 0 ]]; then
        # shellcheck disable=SC2046
        git -C "$repo" push "$remote" --delete $(printf '%s\n' "${!remote_branches[@]}" | sort) \
            || echo "Some branches on $remote could not be deleted (permissions or already gone)."
    fi
    echo -e "\e[32mDone.\e[0m"
}


if [[ $cleanup_prs -eq 1 ]]; then
    cleanup_merged_branches
    exit 0
fi

ksp_root="$(cygpath -u "$ksp_root")"
[[ -f "$ksp_root/KSP_x64_Data/Managed/Assembly-CSharp.dll" ]] || fail "KSP not found in '$ksp_root'. Use --ksp-root or set KSPRoot."


find_msbuild() {
    # vswhere knows every Visual Studio / Build Tools installation
    local vswhere="/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe"
    if [[ -x "$vswhere" ]]; then
        local found
        found="$(MSYS_NO_PATHCONV=1 "$vswhere" -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | sed -n 1p | tr -d '\r')"
        if [[ -n "$found" && -f "$(cygpath -u "$found")" ]]; then
            cygpath -u "$found"
            return
        fi
    fi
    # otherwise look in the usual folders (newest first)
    local candidates
    shopt -s nullglob
    candidates=("/c/Program Files/Microsoft Visual Studio"/*/*/MSBuild/Current/Bin/MSBuild.exe
                "/c/Program Files (x86)/Microsoft Visual Studio"/*/*/MSBuild/Current/Bin/MSBuild.exe)
    shopt -u nullglob
    if [[ ${#candidates[@]} -gt 0 ]]; then
        printf '%s\n' "${candidates[@]}" | sort -r | sed -n 1p
        return
    fi
    command -v msbuild.exe || command -v MSBuild.exe || true
}


switch_to_remote_branch() {
    local name="$1"
    command -v git >/dev/null || fail "git not found"
    # "origin/feature/x" -> "feature/x"
    name="${name#"$remote"/}"

    info "Fetching $remote/$name ..."
    git -C "$repo" fetch "$remote" "$name" || fail "git fetch $remote $name failed. Nothing was built or copied."

    if git -C "$repo" show-ref --verify --quiet "refs/heads/$name"; then
        # the local branch exists: switch to it and fast-forward it to the remote branch
        git -C "$repo" switch "$name" || fail "git switch $name failed (uncommitted changes in the way?). Nothing was built or copied."
        info "Updating $name from $remote/$name ..."
        git -C "$repo" merge --ff-only "$remote/$name" \
            || fail "The local branch $name has commits that $remote/$name doesn't have (can't fast-forward). Merge or reset it by hand."
    else
        # a new local branch that tracks the remote one
        git -C "$repo" switch -c "$name" --track "$remote/$name" || fail "git switch -c $name failed. Nothing was built or copied."
    fi
    info "On $name at $(git -C "$repo" log -1 --format='%h %s')"
}


# KSP locks the DLL while it runs
if tasklist //FI "IMAGENAME eq KSP_x64.exe" 2>/dev/null | grep -i "KSP_x64.exe" >/dev/null; then
    fail "KSP is running. Quit KSP first, it locks $project.dll."
fi

# switch to the branch first (git keeps uncommitted changes; it stops if they would be overwritten)
if [[ -n "$branch" ]]; then
    switch_to_remote_branch "$branch"
fi

if [[ $no_build -eq 0 ]]; then
    msbuild="$(find_msbuild)"
    [[ -n "$msbuild" ]] || fail "MSBuild not found. Install Visual Studio or the Visual Studio Build Tools (.NET desktop build tools)."
    info "MSBuild: $msbuild"
    info "Building $configuration against $ksp_root ..."
    # "-" switches and no path conversion: Git Bash would otherwise turn "/p:..." into a path.
    MSYS_NO_PATHCONV=1 "$msbuild" "$(cygpath -w "$repo/src/$project.csproj")" -nologo -verbosity:minimal \
        "-p:Configuration=$configuration" "-p:KSPRoot=$(cygpath -w "$ksp_root")" \
        || fail "Build failed. Nothing was copied."
    rm -rf "$repo/src/obj"
fi

[[ -f "$repo/GameData/$project/Plugins/$project.dll" ]] || fail "$project.dll not built yet. Run without --no-build."

info "Copying $repo/GameData -> $ksp_root/GameData ..."
cp -rf --preserve=timestamps "$repo/GameData/." "$ksp_root/GameData/" || fail "Copying failed."

if [[ $make_zip -eq 1 ]]; then
    info "Packing the release zip ..."
    bash "$repo/create_zip.sh" || fail "create_zip.sh failed."
fi
echo -e "\e[32mDone.\e[0m"
