# LabOps repository workflow

- Start changes on a `codex/` branch based on the current GitHub `main`.
- Bump the web version in `HomelabOps.csproj` using semantic versioning for each release. The web UI reads that version from the built assembly. For an Android release, also bump `versionCode` and `versionName` in its Gradle file.
- Build and test the changed behavior on the branch before merging. For data model changes, verify that Entity Framework reports no pending changes and that the migrations apply.
- Merge the tested changes, push `main` and the release tag to GitHub, and verify that the running web app displays the released version when deploying.
