# project-lsp

The C# and TypeScript language servers, so a session sees compiler diagnostics after each edit and can go to a definition or
find references instead of searching text.

- Needs `csharp-ls` (`dotnet tool install -g csharp-ls`) and `typescript-language-server` with `typescript`
  (`npm install -g typescript-language-server typescript`); `factory doctor` reports each.
- `workspaceFolder` is the client's folder: change `client` in `.claude-plugin/plugin.json` to the project's client path.
- The TypeScript server starts through `cmd /c` because npm installs it as a `.cmd` shim on Windows, which a process cannot
  start directly. On macOS or Linux, set `command` to `typescript-language-server` and `args` to `["--stdio"]`.
- Anthropic's own `csharp-lsp` and `typescript-lsp` plugins claim the same extensions; with both enabled the first registered
  wins, so keep them off (`factory doctor` reports a conflict).
