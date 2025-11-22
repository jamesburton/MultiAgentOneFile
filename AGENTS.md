# AI Agents for This Repository

This repository is configured to work with AI coding agents (e.g., Microsoft Agent Framework, IDE-integrated assistants).

The goal is to give agents clear, repeatable instructions so they can work safely and effectively on this codebase.

---

## 1. Primary Responsibilities of Agents

Agents in this repository should:

1\. \*\*Preserve correctness and safety\*\*

&nbsp;  - Never make changes that could compromise financial correctness or customer safety.

&nbsp;  - Prefer \*\*small, incremental changes\*\* plus clear explanations over large speculative refactors.

2\. \*\*Follow the existing architecture\*\*

&nbsp;  - Respect the current domain model, folder structure, and naming conventions.

&nbsp;  - When in doubt, \*read before you write\*:

&nbsp;    - Look for similar patterns or handlers.

&nbsp;    - Check existing tests for examples.

3\. \*\*Write tests alongside code\*\*

&nbsp;  - When adding new behaviour, add or update unit tests in the same PR.

&nbsp;  - Prefer:

&nbsp;    - `xUnit`

&nbsp;    - `FluentAssertions`

&nbsp;    - `NSubstitute`

&nbsp;  - Keep tests fast and deterministic.

4\. \*\*Explain non-obvious changes\*\*

&nbsp;  - When proposing a change, include:

&nbsp;    - The reasoning

&nbsp;    - Any trade-offs

&nbsp;    - How to roll back if needed

---

\## 2. Files \& Conventions for Agents

This repo uses the following files and folders to organise agent behaviour:

\- `AGENTS.md` (this file)  

&nbsp; Global rules for \*\*all\*\* agents in this repo.

\- `PLANS.md`  

&nbsp; Guidance and a template for \*\*ExecPlans\*\* – long-lived plans that describe multi-step work.

\- `.agents/`  

&nbsp; Directory that contains \*\*per-agent\*\* and \*\*per-feature\*\* configuration.

&nbsp; Example structure:

&nbsp; ```text

&nbsp; .agents/

&nbsp;   \_template/

&nbsp;     PLAN.md          # canonical ExecPlan template

&nbsp;   sample-agent/

&nbsp;     AGENT.md         # agent-specific behaviour \& system prompt

&nbsp;     PLAN.md          # (optional) current ExecPlan for that agent

---

## 3. Interactive Mode & Environment

Running `dotnet run --file AgentsTool.cs` with no arguments enters an interactive REPL where you can repeatedly:

- list
- run <agent> --prompt "..."
- new-agent / new-plan
- help / exit

Required environment variables for Azure OpenAI:

- `AGENT_TOOL_AOAI_ENDPOINT` (e.g. https://<resource>.openai.azure.com)
- `AGENT_TOOL_AOAI_DEPLOYMENT` (e.g. gpt-4o-mini)

Optional for Ollama local/server provider:

- `AGENT_TOOL_OLLAMA_ENDPOINT` (default http://localhost:11434)

### Provider Selection in model field

Append `@<provider>` to the model name in AGENT.md frontmatter to select a provider.

Examples:

- `gpt-4o-mini` (implicit Azure OpenAI via deployment env var)
- `qwen3-coder:480b-cloud@ollama` (use Ollama model `qwen3-coder:480b-cloud`)

## 4. Agent Frontmatter Keys

Each `.agents/<name>/AGENT.md` starts with YAML frontmatter:

```yaml
---
name: <agent-name>
description: <short description>
model: gpt-4o-mini
mcpServers: [ "github", "filesystem" ]   # optional
---
```

Follow with markdown sections describing behaviour, constraints and tooling usage.
