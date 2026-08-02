# Repository Publication Security Design

## Goal

Publish the Unity repository to a public GitHub remote without exposing credentials, local Unity state, generated artifacts, or transient observability recordings.

## Repository policy

The root `.gitignore` will incorporate the current GitHub Unity template rules while preserving the repository's existing project-specific rules. The deterministic `Assets/StreamingAssets/acceptance.srobs.jsonl` fixture and its metadata remain tracked; other `.srobs.jsonl` recordings remain ignored.

Narrow credential rules will ignore local environment files, private keys, certificates, and signing keystores. `.env.example` remains eligible for version control. The policy will avoid broad patterns that could conceal ordinary project configuration or documentation.

## Verification

Before publication:

1. Scan the complete Git history with Gitleaks.
2. Scan the exact publishable tree separately from ignored Unity caches.
3. Verify representative Unity-generated and credential paths are ignored.
4. Verify the acceptance fixture remains tracked and no non-ignored untracked files exist.
5. Commit the ignore-policy change before creating the remote.

Scanner alerts from ignored dependency or generated-cache content do not block publication when the files are demonstrably outside the publishable Git tree. Any finding in tracked content or Git history blocks remote creation until it is removed and rescanned.

## GitHub publication

Create `c-daly/SirRobinLiving` as a public GitHub repository, add its HTTPS URL as `origin`, and push local `main` with upstream tracking. Do not add a license, rewrite history, create a pull request, or publish any other branch.

After pushing, verify the GitHub repository is public, `origin` resolves to the expected URL, local `main` tracks `origin/main`, and the remote head matches the audited local commit.
