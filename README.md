# Multi-Agent Single-File Tool (AgentsTool.cs)

> Generated: 2025-11-22T15:32:09.498Z

This repository hosts a **multi‑agent orchestration utility** implemented as a single C# file (`AgentsTool.cs`) using .NET 10 *file-based app* mode.

Agents are defined under `.agents/<agent>/AGENT.md` using YAML frontmatter. The tool can list, run, and delegate between agents, and scaffold plans (`PLAN.md`) describing multi‑step work.

## Running
Use .NET run-file mode:
```
dotnet run --file AgentsTool.cs -- list
dotnet run --file AgentsTool.cs -- run <agent> --prompt "..."
dotnet run --file AgentsTool.cs -- new-agent --name <name> --description "..." --prompt "..."
dotnet run --file AgentsTool.cs -- new-plan <agent>
dotnet run --file AgentsTool.cs -- delegate <source-agent> <target-agent> --prompt "..."
```
Interactive REPL (just delegate / run repeatedly):
```
dotnet run --file AgentsTool.cs
```
Inside the REPL you can use: `list`, `run`, `delegate`, `new-agent`, `new-plan`, `help`, `exit`.

## Environment Variables
Required (Azure OpenAI):
- `AGENT_TOOL_AOAI_ENDPOINT`  e.g. `https://<resource>.openai.azure.com`
- `AGENT_TOOL_AOAI_DEPLOYMENT` e.g. `gpt-4o-mini`

Optional (Ollama provider):
- `AGENT_TOOL_OLLAMA_ENDPOINT` (default `http://localhost:11434`)

## Provider Selection
Specify a provider by appending `@<provider>` to the model in agent frontmatter:
- `gpt-4o-mini` → Azure OpenAI (uses deployment env var)
- `qwen3-coder:480b-cloud@ollama` → Ollama streaming mode

## Agent Frontmatter Keys
Minimal example:
```yaml
---
name: sample-agent
description: Example agent definition
model: gpt-4o-mini
mcpServers: [ "github", "filesystem" ]
canCall: [ "backend-api", "xunit-test-writer" ]    # optional delegation list
---
```
`canCall` lists other agents this agent may delegate to using the `delegate` command.

## Delegation
Use the `delegate` command or REPL:
```
delegate orchestrator backend-api --prompt "Add an endpoint for /health with minimal APIs"
```
The source agent must include the target in its `canCall` list.

## Plans (ExecPlans)
Long-lived multi-step work is documented in `PLAN.md` files under each agent folder (template at `.agents/_template/PLAN.md`). Use `new-plan <agent>` to scaffold.

## Streaming (Ollama)
When a model uses `@ollama`, responses stream token-by-token to the console and are aggregated once complete.

## Project Goals
- Single-file simplicity
- Clear, inspectable agent prompts
- Safe incremental changes (tests encouraged: xUnit + FluentAssertions + NSubstitute)
- Multi‑agent coordination via an orchestrator

## Adding a New Agent
1. Run `new-agent` interactively.
2. Review the generated `AGENT.md`.
3. Optionally add a `PLAN.md` via `new-plan <agent>`.

## Security / Safety
Agents must follow `AGENTS.md` guidelines: preserve correctness, prefer incremental changes, explain non‑obvious modifications, and keep tests deterministic.

## Git Workflow
Create feature branches (e.g. `feature/interactive-mode`, `feature/agent-calling`) and merge after manual validation.

---
Questions? Run in interactive mode and prompt the orchestrator agent.
