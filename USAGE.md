\# Executing using `--file` parameter

dotnet run --file AgentsTool.cs -- list
dotnet run --file AgentsTool.cs -- run backend-api --prompt "Explain..."

\# List available agents discovered from .agents/

dotnet run AgentsTool.cs -- list


dotnet run --file AgentsTool.cs -- list
dotnet run --file AgentsTool.cs -- run backend-api --prompt "Explain..."

\# Run a specific agent with a one-off prompt

dotnet run AgentsTool.cs -- run sample-agent --prompt "Explain how crystallisation works."



\# Create a new agent interactively

dotnet run AgentsTool.cs -- new-agent \\

&nbsp; --name "backend-api" \\

&nbsp; --description "Backend API specialist for PruFund platform" \\

&nbsp; --prompt "Agent that owns all backend API modifications."



\# Scaffold a new plan for an agent from the template

dotnet run AgentsTool.cs -- new-plan backend-api

# Interactive REPL Mode

Run with no command:

dotnet run --file AgentsTool.cs

Then use commands: list, run <agent> --prompt "...", new-agent, new-plan, help, exit.

# Required Environment Variables

AGENT_TOOL_AOAI_ENDPOINT   (e.g. https://<resource>.openai.azure.com)
AGENT_TOOL_AOAI_DEPLOYMENT (e.g. gpt-4o-mini)

# Agent Frontmatter Example

---
name: sample-agent
description: Example agent
model: gpt-4o-mini
mcpServers: [ "github", "filesystem" ]
---

