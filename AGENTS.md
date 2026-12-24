# AGENTS.md — T3Lab MCP

Five MCP servers in one repository. Each app's own rules: `hosts/<app>/AGENTS.md` (AutoCAD: `hosts/autocad/README.md`).
Paths there are relative to the staged tree `build/<app>/`.

- Sources are `hosts/<app>/` and `shared/`. `python tools/dev.py stage` puts them together in `build/<app>/`: never edit there.
- A file that is the same for every app belongs in `shared/`. A file in `hosts/<app>/` wins over the same path in `shared/`.
- Before a push: `python tools/dev.py build <app>`, `test <app>`, `package <app>` for each app you touched; a change in `shared/`
  touches all five.
- One version for all: `python tools/dev.py version X.Y.Z` writes it everywhere, never by hand.
- `shared/scripts/register_mcp.py` finds its server in the `t3lab-host.json` that ships next to it.
- Zip names and their layout are a contract with installed copies (Update), T3Lab Harness and T3Lab MCP Control: do not change
  them alone.
- Commit messages and PR descriptions say what changed only: no "Generated with" lines, session links or co-author trailers.
- Nothing here is verified inside a real BIM app by CI. Say "NEEDS VERIFICATION in <app>" for behaviour you could not run.
