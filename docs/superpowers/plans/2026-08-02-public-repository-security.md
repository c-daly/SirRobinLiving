# Public Repository Security Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Harden the Unity repository's ignore policy, prove the publishable history and tree contain no detected secrets, and publish the reviewed local `main` to a new public GitHub origin only after whole-branch review and local integration.

**Architecture:** Keep repository policy in the root `.gitignore`, combining the current GitHub Unity template with narrow credential patterns and the existing SirRobin recording exceptions. Treat Gitleaks history and exported-HEAD scans as final local-readiness gates. After whole-branch review, fast-forward local `main` to the reviewed branch, repeat those scans against `main`, then create and verify the GitHub remote.

**Tech Stack:** Git, GitHub CLI, Gitleaks 8.30.1, PowerShell, Unity project conventions.

## Global Constraints

- Work only in `C:\Users\cddal\SirRobinLiving`.
- Publish only local `main`; do not rewrite history or publish other branches.
- Create `c-daly/SirRobinLiving` as public with no license or generated starter files.
- Preserve `Assets/StreamingAssets/acceptance.srobs.jsonl` and its `.meta` as tracked fixtures.
- Any Gitleaks finding in Git history or the exported `HEAD` tree blocks publication.
- Never print detected secret values; reports must use `--redact=100`.
- Never add attribution or tool-credit trailers to commits.

---

### Task 1: Harden and verify the ignore policy

**Files:**
- Modify: `.gitignore`
- Create: `docs/superpowers/plans/2026-08-02-public-repository-security.md`
- Reference: `docs/superpowers/specs/2026-08-02-repository-publication-security-design.md`

**Interfaces:**
- Consumes: the approved publication-security design and current GitHub `Unity.gitignore` template.
- Produces: a committed ignore policy that excludes Unity-generated content, local recordings, and narrow credential/key formats while preserving the acceptance fixture.

- [ ] **Step 1: Reproduce the current ignore-policy gaps**

Run:

```powershell
foreach($path in @(
  '.env',
  'signing.pfx',
  'android.keystore',
  'debug.log',
  'Assets/Plugins/Editor/JetBrains/EditorPlugin.dll',
  'ServerData/catalog.json',
  'Assets/Addressables_Temp/cache.bin',
  'Assets/InitTestScene123.unity'
)) {
  git check-ignore -q --no-index -- $path
  "$path=$($LASTEXITCODE -eq 0)"
}
```

Expected before the edit: every listed path reports `False`.

- [ ] **Step 2: Add the official Unity-generated patterns and narrow credential rules**

Retain all current rules and add the missing current GitHub Unity patterns:

```gitignore
.utmp/
*.log
*.blend1
*.blend1.meta
/[Aa]ssets/Plugins/Editor/JetBrains*
*.DotSettings.user
.gradle/
ExportedObj/
.consulo/
*.unityproj
*.suo
*.tmp
*.pidb.meta
*.pdb.meta
*.mdb.meta
sysinfo.txt
mono_crash.*
*.apk
*.aab
*.unitypackage
*.unitypackage.meta
*.app
crashlytics-build.properties
InitTestScene*.unity*
/ServerData/
/[Aa]ssets/StreamingAssets/aa*
/[Aa]ssets/AddressableAssetsData/link.xml*
/[Aa]ssets/Addressables_Temp*
/[Aa]ssets/AddressableAssetsData/*/*.bin*
/[Aa]ssets/Unity.VisualScripting.Generated/VisualScripting.Flow/UnitOptions.db*
/[Aa]ssets/Unity.VisualScripting.Generated/VisualScripting.Core/Property Providers*
/[Aa]ssets/[Ii]nit[Tt]est[Ss]cene*.unity*
/[Aa]ssets/[Ss]ceneDependencyCache*
```

Add a separate local-credentials section:

```gitignore
.env
.env.*
!.env.example
*.pem
*.key
*.p12
*.pfx
*.jks
*.keystore
```

- [ ] **Step 3: Verify ignore behavior and repository exceptions**

Run the Step 1 loop again and require every listed path to report `True`. Then run:

```powershell
git check-ignore -q --no-index -- .env.example
if($LASTEXITCODE -eq 0) { throw '.env.example must remain eligible for tracking' }
git ls-files --error-unmatch Assets/StreamingAssets/acceptance.srobs.jsonl
git ls-files --error-unmatch Assets/StreamingAssets/acceptance.srobs.jsonl.meta
if(git ls-files -ci --exclude-standard) { throw 'A tracked file became ignored' }
$unexpected = @(git ls-files --others --exclude-standard | Where-Object {
  $_ -ne 'docs/superpowers/plans/2026-08-02-public-repository-security.md'
})
if($unexpected.Count -gt 0) { throw "Unexpected untracked files: $unexpected" }
git diff --check
```

Expected: `.env.example` is not ignored, both acceptance files are tracked, no tracked file is newly ignored, the plan is the only expected untracked file before staging, and whitespace validation succeeds. Account for the plan explicitly when checking untracked files.

- [ ] **Step 4: Commit the policy and plan**

Run:

```powershell
git add -- .gitignore docs/superpowers/plans/2026-08-02-public-repository-security.md
git diff --cached --check
git diff --cached --stat
git commit -m "chore: harden public repository ignores"
```

Expected: one commit containing only `.gitignore` and this plan.

---

### Task 2: Run final Gitleaks and local-readiness gates

**Files:**
- Inspect: complete Git history
- Inspect: exported contents of `HEAD`

**Interfaces:**
- Consumes: the committed ignore policy from Task 1 and checksum-verified Gitleaks 8.30.1.
- Produces: a reviewed-branch candidate that has passed complete-history and exported-`HEAD` scans and is locally ready for post-review publication.

- [ ] **Step 1: Scan the complete committed Git history**

Run with the verified temporary Gitleaks binary:

```powershell
& $gitleaks git 'C:\Users\cddal\SirRobinLiving' `
  --redact=100 `
  --report-format json `
  --report-path (Join-Path $auditDir 'final-history.json') `
  --exit-code 7
if($LASTEXITCODE -ne 0) { throw 'Publication blocked by history scan' }
```

Expected: exit `0` and zero findings.

- [ ] **Step 2: Scan the exact publishable `HEAD` tree**

Create a uniquely named directory under `[IO.Path]::GetTempPath()`, export `HEAD` with `git archive`, expand the archive there, and run:

```powershell
& $gitleaks dir $exportedHead `
  --redact=100 `
  --report-format json `
  --report-path (Join-Path $auditDir 'final-head.json') `
  --exit-code 7
if($LASTEXITCODE -ne 0) { throw 'Publication blocked by HEAD scan' }
```

Expected: exit `0` and zero findings. Remove only the resolved temporary export directory after verifying it remains beneath the system temporary directory.

- [ ] **Step 3: Verify local publication preconditions**

Run:

```powershell
git status --porcelain=v1
git remote -v
gh auth status
gh repo view c-daly/SirRobinLiving --json nameWithOwner 2>$null
```

Expected: clean worktree, no existing remotes, authenticated GitHub account `c-daly`, and target repository not found.

## Post-review publication

Do not publish from the feature worktree or before the whole-branch review is complete. After the review approves the branch, perform the following order from the local repository that will publish `main`:

1. Fast-forward local `main` to the reviewed branch.
2. Switch to and validate the local `main` worktree before the rerun:

```powershell
git switch main
if((git rev-parse --abbrev-ref HEAD) -ne 'main') { throw 'Publication blocked: checked-out branch must be main' }
git rev-parse --verify main
```

3. Rerun the complete-history Gitleaks scan from Task 2 Step 1 against local `main`. For the exported-tree scan from Task 2 Step 2, create the temporary export with `git archive main` (not `git archive HEAD`) before running the retained Gitleaks command. Both scans must pass with zero findings before publication.
4. Create the public repository with no starter files:

```powershell
gh repo create c-daly/SirRobinLiving `
  --public `
  --source 'C:\Users\cddal\SirRobinLiving' `
  --remote origin `
  --push
```

Do not add `--add-readme`, `--license`, or `--gitignore` because the local repository is authoritative.

5. The preceding command adds the HTTPS `origin` and, because this is checked-out local `main` after the fast-forward and validation, pushes only local `main` with upstream tracking.

6. Verify public visibility, the expected origin URL, clean tracking state, and identical local, upstream, and remote hashes:

```powershell
$repo = gh repo view c-daly/SirRobinLiving --json nameWithOwner,visibility,url,defaultBranchRef | ConvertFrom-Json
$origin = git remote get-url origin
$local = git rev-parse main
$upstream = git rev-parse '@{upstream}'
$remote = (git ls-remote --heads origin main).Split()[0]
git status -sb
```

Expected:

- `nameWithOwner` is `c-daly/SirRobinLiving`.
- `visibility` is `PUBLIC`.
- `origin` is `https://github.com/c-daly/SirRobinLiving.git`.
- `local`, `upstream`, and `remote` hashes are identical.
- `main` tracks `origin/main` with a clean worktree.
