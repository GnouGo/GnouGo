---
name: gnougo-frontend
description: Implement or review GnOuGo ClientApp, TypeScript, CSS/SCSS and Razor/Blazor UI changes, including interaction tests, Vite builds and frontend validation.
---

# Frontend

Follow [Git checkout safety](../../../AGENTS.md#git-checkout-safety). Use the same main checkout for all agents, never another worktree, clone or parallel copy. Preserve local changes.

- Follow the component's existing framework, styling and layout. Agent.Server uses Blazor with Vite assets; other ClientApps may use React. Do not introduce a second UI stack.
- Edit source in `ClientApp` or the owning Razor components. Let its Vite configuration determine output paths; never hand-edit generated `wwwroot` assets. Follow the component's policy for committing build output.
- Use the Node/pnpm versions in root `package.json` and CI, the shared `pnpm-workspace.yaml` and root lockfile. Install with `pnpm install --frozen-lockfile --strict-peer-dependencies`; avoid separate npm/yarn lockfiles.
- Reuse typed API contracts and existing components/styles. Preserve server-side policy enforcement; client validation does not replace it. Keep loading, error, empty and cancellation states usable, with semantic controls and keyboard access.
- Planning timeline links open the shared TraceSidebar/TracePipeline/LlmCallDetail inspector. Keep functional progress in engine state; do not add a second call list or exchange renderer. Correlate exact owned request identities, nest HTTP attempts and label journal fallback. LlmTraceDocument loads authenticated versioned pages on demand; search/export use protected server reads. Never hydrate a large document merely to slice its display or infer acceptance from HTTP success.
- Discovery source failures show their safe category/focus and permit alternatives. Show recovery controls only after server eligibility and local-operator checks. Keep metadata refresh separate from explicit planning resume, preserve reload state, and never present metadata inspection as another LLM call or successful execution.
- Agent.Server browser startup must await its versioned helper module before Blazor starts. Missing assets must show a visible failure; do not catch and hide PlanningPage interop errors. Actual live qualification checks CSS/JS delivery and an interactive circuit before creating sessions; ordinary API planning stays independent. Test absent and delayed assets with no inference.
- Session finance views use the existing protected inspection reader. Distinguish measured tokens, tariff estimates, unresolved reservations, unpriced consumption and provider invoices. Do not show unknown global funding as available. Financial forecast preferences require operator authorization and apply only to new captures.
- For behavior changes, add focused interaction tests using existing tooling; verify the affected flow and responsive layout. For Razor changes, also run the owning host tests.
- Run the affected package's available test, lint and type-check scripts, then its production build. Use `pnpm --dir src/GnOuGo.<Name>.Server/ClientApp run build` for a single frontend.
- For shared frontend/dependency changes, match CI: `pnpm --recursive --workspace-concurrency=2 run build` and `pnpm --recursive --if-present test`. Missing scripts or untested browser behavior are limitations, not passing checks.
