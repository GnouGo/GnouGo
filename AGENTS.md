# GnOuGo repository instructions

- Use English.
- Keep components independently publishable, testable and deployable; use stable contracts and avoid circular dependencies.
- Preserve tenant isolation, encrypted sensitive data, approvals, workspace confinement and permission enforcement.
- Keep changes scoped, update affected documentation and report validation results and limitations.
- Keep builds warning-free; fix causes instead of blanket-disabling checks.

## Skills

Apply every relevant skill, including for related tests and documentation. Use `$skill-name` where supported; otherwise read the linked `SKILL.md` directly.

| Work | Required skill |
| --- | --- |
| Planning, TaskPlan, compilation, validation or scoped repair | [gnougo-planning](.agents/skills/gnougo-planning/SKILL.md) |
| C#, .NET services/libraries, MCP servers, persistence or packaging | [gnougo-dotnet](.agents/skills/gnougo-dotnet/SKILL.md) |
| ClientApp, UI, TypeScript, styles or Razor/Blazor views | [gnougo-frontend](.agents/skills/gnougo-frontend/SKILL.md) |

Use both technical skills for changes spanning backend and UI. Keep domain rules in skills, not duplicated here.

## Git checkout safety

- Before editing, verify the repository root, branch, remotes, status and worktree list. If already in a secondary worktree, leave it intact and explain how to return to the main checkout before making changes.
- Always reuse the same main checkout. Never create an additional Git worktree, another clone or a parallel repository copy. Coordinate all agents in that checkout. Change branches only when necessary.
- Preserve all local changes. Never discard existing edits, perform destructive resets or force-push. Use `git show` and `git diff` to inspect earlier versions.
