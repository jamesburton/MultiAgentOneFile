\# List available agents discovered from .agents/

dotnet run AgentsTool.cs -- list



\# Run a specific agent with a one-off prompt

dotnet run AgentsTool.cs -- run sample-agent --prompt "Explain how crystallisation works."



\# Create a new agent interactively

dotnet run AgentsTool.cs -- new-agent \\

&nbsp; --name "backend-api" \\

&nbsp; --description "Backend API specialist for PruFund platform" \\

&nbsp; --prompt "Agent that owns all backend API modifications."



\# Scaffold a new plan for an agent from the template

dotnet run AgentsTool.cs -- new-plan backend-api



