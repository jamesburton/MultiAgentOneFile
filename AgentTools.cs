// AgentsTool.cs
// Single-file CLI to discover and run agents defined in .agents, and to
// create new agents/plans, using Microsoft Agent Framework.

// Required packages (add via your .csproj or file-based app configuration):
//   <PackageReference Include="Azure.AI.OpenAI" Version="*"/>
//   <PackageReference Include="Azure.Identity" Version="*"/>
//   <PackageReference Include="Microsoft.Extensions.AI" Version="*"/>
//   <PackageReference Include="Microsoft.Agents.AI.OpenAI" Version="*"/>

using System;
using System.Collections.Generic;
using System.CommandLine; // OPTIONAL: remove if you don't use System.CommandLine
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

// If you don't want System.CommandLine, you can remove the using above and the
// related types and keep the manual arg parsing below.

internal sealed record AgentDefinition(
    string Name,
    string Description,
    string Instructions,
    string? PlanPath,
    IReadOnlyList<string> McpServers,
    string AgentFilePath
);

internal sealed record McpServerInfo(
    string Name,
    string? Url,
    string? Command,
    string? Transport
);

internal sealed record McpConfig(
    IReadOnlyDictionary<string, McpServerInfo> Servers
);

internal static class AgentsApp
{
    private const string DefaultAgentsDirName = ".agents";
    private const string AgentsFileName = "AGENTS.md";
    private const string PlansFileName = "PLANS.md";

    public static async Task RunAsync(string[] args)
    {
        var root = FindRepoRoot(Directory.GetCurrentDirectory());
        if (root is null)
        {
            Console.Error.WriteLine("Could not find repository root (AGENTS.md or .agents). Using current directory.");
            root = Directory.GetCurrentDirectory();
        }

        var globalAgentsMd = ReadFileIfExists(Path.Combine(root, AgentsFileName));
        var globalPlansMd = ReadFileIfExists(Path.Combine(root, PlansFileName));
        var mcpConfig = TryLoadMcpConfig(root);

        if (args.Length == 0)
        {
            PrintUsage(root);
            return;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        switch (command)
        {
            case "list":
                await ListAgentsAsync(root, globalAgentsMd, globalPlansMd, mcpConfig);
                break;

            case "run":
                await RunAgentCommandAsync(root, globalAgentsMd, globalPlansMd, mcpConfig, rest);
                break;

            case "new-agent":
                await NewAgentCommandAsync(root, globalAgentsMd, globalPlansMd, rest);
                break;

            case "new-plan":
                await NewPlanCommandAsync(root, rest);
                break;

            case "help":
            case "-h":
            case "--help":
                PrintUsage(root);
                break;

            default:
                Console.Error.WriteLine($"Unknown command '{command}'.");
                PrintUsage(root);
                break;
        }
    }

    #region CLI Commands

    private static void PrintUsage(string root)
    {
        Console.WriteLine("AgentsTool.cs - single-file agent helper");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet run AgentsTool.cs -- list");
        Console.WriteLine("  dotnet run AgentsTool.cs -- run <agent-name> --prompt \"...\"");
        Console.WriteLine("  dotnet run AgentsTool.cs -- new-agent --name <name> --description \"...\" --prompt \"...\"");
        Console.WriteLine("  dotnet run AgentsTool.cs -- new-plan <agent-name>");
        Console.WriteLine();
        Console.WriteLine($"Repo root: {root}");
    }

    private static async Task ListAgentsAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig)
    {
        var agents = DiscoverAgents(root);
        if (agents.Count == 0)
        {
            Console.WriteLine("No agents found under .agents/");
            return;
        }

        Console.WriteLine($"Found {agents.Count} agent(s):");
        Console.WriteLine();

        foreach (var agent in agents.OrderBy(a => a.Name))
        {
            Console.WriteLine($"- Name       : {agent.Name}");
            Console.WriteLine($"  Description: {agent.Description}");
            Console.WriteLine($"  File       : {agent.AgentFilePath}");

            if (agent.PlanPath is not null)
            {
                Console.WriteLine($"  Plan       : {agent.PlanPath}");
            }

            if (agent.McpServers.Count > 0)
            {
                Console.WriteLine($"  MCP       : {string.Join(", ", agent.McpServers)}");

                if (mcpConfig is not null)
                {
                    var resolved = agent.McpServers
                        .Select(s =>
                            mcpConfig.Servers.TryGetValue(s, out var info)
                                ? $"{s} ({info.Url ?? info.Command ?? "configured"})"
                                : $"{s} (not configured)")
                        .ToArray();
                    Console.WriteLine($"  MCP Config: {string.Join("; ", resolved)}");
                }
            }

            Console.WriteLine();
        }

        await Task.CompletedTask;
    }

    private static async Task RunAgentCommandAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig,
        string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: run <agent-name> --prompt \"...\"");
            return;
        }

        var agentName = args[0];
        var prompt = ParseOptionValue(args.Skip(1).ToArray(), "--prompt") ?? string.Join(" ", args.Skip(1));

        if (string.IsNullOrWhiteSpace(prompt))
        {
            Console.Error.WriteLine("No prompt provided. Use --prompt \"...\".");
            return;
        }

        var agents = DiscoverAgents(root);
        var agentDef = agents.FirstOrDefault(a =>
            string.Equals(a.Name, agentName, StringComparison.OrdinalIgnoreCase));

        if (agentDef is null)
        {
            Console.Error.WriteLine($"Agent '{agentName}' not found under {DefaultAgentsDirName}/.");
            return;
        }

        var chatClient = CreateChatClient();
        var instructions = BuildInstructions(agentDef, globalAgentsMd, globalPlansMd, mcpConfig);

        var agent = chatClient.CreateAIAgent(
            instructions: instructions,
            name: agentDef.Name
        );

        Console.WriteLine($"Running agent '{agentDef.Name}'...");
        Console.WriteLine();

        var response = await agent.RunAsync(prompt);
        Console.WriteLine(response?.ToString());
    }

    private static async Task NewAgentCommandAsync(
        string root,
        string? globalAgentsMd,
        string? globalPlansMd,
        string[] args)
    {
        var name = ParseOptionValue(args, "--name");
        var description = ParseOptionValue(args, "--description");
        var designPrompt = ParseOptionValue(args, "--prompt");

        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Write("Enter new agent name: ");
            name = Console.ReadLine() ?? string.Empty;
        }

        name = name!.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Agent name cannot be empty.");
            return;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            Console.Write("Enter short description for the agent: ");
            description = Console.ReadLine() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(designPrompt))
        {
            Console.Write("Enter a brief description of what this agent should do: ");
            designPrompt = Console.ReadLine() ?? string.Empty;
        }

        var slug = Slugify(name);
        var agentDir = Path.Combine(root, DefaultAgentsDirName, slug);
        var agentFilePath = Path.Combine(agentDir, "AGENT.md");

        Directory.CreateDirectory(agentDir);

        if (File.Exists(agentFilePath))
        {
            Console.Write($"AGENT.md already exists at {agentFilePath}. Overwrite? [y/N] ");
            var overwrite = Console.ReadLine();
            if (!string.Equals(overwrite, "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Aborting new-agent.");
                return;
            }
        }

        var chatClient = CreateChatClient();
        while (true)
        {
            var draft = await GenerateAgentMarkdownAsync(
                chatClient,
                name!,
                description!,
                designPrompt!,
                globalAgentsMd,
                globalPlansMd);

            Console.WriteLine();
            Console.WriteLine("Generated AGENT.md:");
            Console.WriteLine(new string('-', 40));
            PrintPreview(draft, 40);
            Console.WriteLine(new string('-', 40));
            Console.Write("Accept this AGENT.md? [y]es / [n]o / [r]etry with new description: ");
            var choice = (Console.ReadLine() ?? string.Empty).Trim().ToLowerInvariant();

            if (choice == "y" || choice == "yes")
            {
                await File.WriteAllTextAsync(agentFilePath, draft, Encoding.UTF8);
                Console.WriteLine($"Agent '{name}' created at {agentFilePath}.");

                // Optionally scaffold a PLAN.md based on template.
                var templatePlan = Path.Combine(root, DefaultAgentsDirName, "_template", "PLAN.md");
                if (File.Exists(templatePlan))
                {
                    var planDir = agentDir;
                    var planPath = Path.Combine(planDir, "PLAN.md");
                    if (!File.Exists(planPath))
                    {
                        var template = await File.ReadAllTextAsync(templatePlan);
                        template = template
                            .Replace("{{PLAN_NAME}}", $"{name} initial plan")
                            .Replace("{{AGENT_NAME}}", name)
                            .Replace("{{DATE_CREATED}}", DateTime.UtcNow.ToString("yyyy-MM-dd"));
                        await File.WriteAllTextAsync(planPath, template, Encoding.UTF8);
                        Console.WriteLine($"Scaffolded PLAN.md from template at {planPath}.");
                    }
                }

                return;
            }

            if (choice == "n" || choice == "no")
            {
                Console.WriteLine("Aborting new-agent without creating any files.");
                return;
            }

            if (choice == "r" || choice == "retry")
            {
                Console.Write("Enter a new description / design prompt for this agent: ");
                designPrompt = Console.ReadLine() ?? designPrompt;
                continue;
            }

            Console.WriteLine("Unrecognised choice, please enter y / n / r.");
        }
    }

    private static async Task NewPlanCommandAsync(string root, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: new-plan <agent-name>");
            return;
        }

        var agentName = args[0];
        var slug = Slugify(agentName);
        var agentDir = Path.Combine(root, DefaultAgentsDirName, slug);
        var planPath = Path.Combine(agentDir, "PLAN.md");

        Directory.CreateDirectory(agentDir);

        if (File.Exists(planPath))
        {
            Console.Write($"PLAN.md already exists at {planPath}. Overwrite? [y/N] ");
            var overwrite = Console.ReadLine();
            if (!string.Equals(overwrite, "y", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Aborting new-plan.");
                return;
            }
        }

        var templatePlan = Path.Combine(root, DefaultAgentsDirName, "_template", "PLAN.md");
        string content;
        if (File.Exists(templatePlan))
        {
            content = await File.ReadAllTextAsync(templatePlan);
            content = content
                .Replace("{{PLAN_NAME}}", $"{agentName} plan")
                .Replace("{{AGENT_NAME}}", agentName)
                .Replace("{{DATE_CREATED}}", DateTime.UtcNow.ToString("yyyy-MM-dd"));
        }
        else
        {
            content = "# Plan\n\nThis is a new plan for agent " + agentName + ".\n";
        }

        await File.WriteAllTextAsync(planPath, content, Encoding.UTF8);
        Console.WriteLine($"PLAN.md created at {planPath}.");
    }

    #endregion

    #region Agent Discovery & Instructions

    private static List<AgentDefinition> DiscoverAgents(string root)
    {
        var agentsDir = Path.Combine(root, DefaultAgentsDirName);
        var result = new List<AgentDefinition>();

        if (!Directory.Exists(agentsDir))
        {
            return result;
        }

        foreach (var dir in Directory.GetDirectories(agentsDir))
        {
            var dirName = Path.GetFileName(dir);
            if (string.Equals(dirName, "_template", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var agentFile = Path.Combine(dir, "AGENT.md");
            var planFile = Path.Combine(dir, "PLAN.md");

            if (!File.Exists(agentFile))
            {
                // If there's no AGENT.md but there is a PLAN.md, we can still
                // construct a minimal agent from the plan.
                if (File.Exists(planFile))
                {
                    var planText = File.ReadAllText(planFile);
                    var name = dirName;
                    var description = $"Auto-generated agent from plan at {planFile}.";
                    var instructions = planText;
                    result.Add(new AgentDefinition(
                        name,
                        description,
                        instructions,
                        planFile,
                        Array.Empty<string>(),
                        agentFile
                    ));
                }

                continue;
            }

            var text = File.ReadAllText(agentFile);
            var (meta, body) = ParseFrontMatter(text);

            var nameValue = meta.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
                ? n.Trim()
                : dirName;

            var descriptionValue = meta.TryGetValue("description", out var d)
                ? d.Trim()
                : $"Agent defined in {agentFile}.";

            var mcpServers = ParseMcpServers(meta);

            var def = new AgentDefinition(
                nameValue,
                descriptionValue,
                body.Trim(),
                File.Exists(planFile) ? planFile : null,
                mcpServers,
                agentFile
            );

            result.Add(def);
        }

        return result;
    }

    private static string BuildInstructions(
        AgentDefinition def,
        string? globalAgentsMd,
        string? globalPlansMd,
        McpConfig? mcpConfig)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(globalAgentsMd))
        {
            sb.AppendLine("# Repository Agent Guidelines");
            sb.AppendLine(globalAgentsMd.Trim());
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(globalPlansMd))
        {
            sb.AppendLine("# ExecPlan Guidance (Summary)");
            sb.AppendLine(globalPlansMd.Trim());
            sb.AppendLine();
        }

        if (def.McpServers.Count > 0)
        {
            sb.AppendLine("## Available MCP Servers");
            sb.AppendLine("The user may have configured the following MCP servers. Use them where appropriate, but do not assume they are always available.");
            sb.AppendLine();

            foreach (var name in def.McpServers)
            {
                if (mcpConfig is not null && mcpConfig.Servers.TryGetValue(name, out var info))
                {
                    if (!string.IsNullOrWhiteSpace(info.Url))
                    {
                        sb.AppendLine($"- `{name}`: remote server at `{info.Url}`");
                    }
                    else if (!string.IsNullOrWhiteSpace(info.Command))
                    {
                        sb.AppendLine($"- `{name}`: local server via command `{info.Command}` (transport: {info.Transport ?? "unspecified"})");
                    }
                    else
                    {
                        sb.AppendLine($"- `{name}`: configured MCP server (details not specified).");
                    }
                }
                else
                {
                    sb.AppendLine($"- `{name}`: expected by this agent, but not configured in the current MCP config.");
                }
            }

            sb.AppendLine();
        }

        sb.AppendLine("# Agent-Specific Instructions");
        sb.AppendLine(def.Instructions.Trim());

        return sb.ToString();
    }

    #endregion

    #region Designer Agent

    private static async Task<string> GenerateAgentMarkdownAsync(
        IChatClient chatClient,
        string agentName,
        string description,
        string designPrompt,
        string? globalAgentsMd,
        string? globalPlansMd)
    {
        var sb = new StringBuilder();

        sb.AppendLine("You are an expert at writing AGENT.md files for AI coding agents.");
        sb.AppendLine("The repository uses the following global configuration for agents (if any):");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(globalAgentsMd))
        {
            sb.AppendLine("```markdown");
            sb.AppendLine(globalAgentsMd.Trim());
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("_No AGENTS.md provided._");
        }

        sb.AppendLine();
        sb.AppendLine("The repository uses ExecPlans as described here (if any):");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(globalPlansMd))
        {
            sb.AppendLine("```markdown");
            sb.AppendLine(globalPlansMd.Trim());
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("_No PLANS.md provided._");
        }

        sb.AppendLine();
        sb.AppendLine("Create a complete `AGENT.md` file in Markdown for a new agent with:");
        sb.AppendLine($"- name: {agentName}");
        sb.AppendLine($"- description: {description}");
        sb.AppendLine("The agent should be suitable for this repository and follow any relevant guidelines above.");
        sb.AppendLine();
        sb.AppendLine("Format requirements:");
        sb.AppendLine("- Start with YAML frontmatter delimited by `---` on its own line.");
        sb.AppendLine("- Include at least the keys: `name`, `description`, and `model`.");
        sb.AppendLine("- Optionally include `mcpServers` as a list (e.g., `[ \"github\", \"filesystem\" ]`).");
        sb.AppendLine("- After the frontmatter, include headings and sections describing the agent's behaviour.");
        sb.AppendLine("- Return only the markdown contents of AGENT.md. Do not add any extra commentary.");
        sb.AppendLine();
        sb.AppendLine("Additional design prompt / behaviour description:");
        sb.AppendLine(designPrompt);

        var designerAgent = chatClient.CreateAIAgent(
            instructions: "You generate AGENT.md files exactly as requested, with valid YAML frontmatter and Markdown body.",
            name: "agent-md-designer"
        );

        var response = await designerAgent.RunAsync(sb.ToString());
        return response?.ToString() ?? string.Empty;
    }

    #endregion

    #region Helpers

    private static IChatClient CreateChatClient()
    {
        // Configure Azure OpenAI client from environment variables.
        // Required:
        //   AGENT_TOOL_AOAI_ENDPOINT   (e.g. https://my-resource.openai.azure.com)
        //   AGENT_TOOL_AOAI_DEPLOYMENT (e.g. gpt-4o-mini)
        var endpoint = Environment.GetEnvironmentVariable("AGENT_TOOL_AOAI_ENDPOINT");
        var deployment = Environment.GetEnvironmentVariable("AGENT_TOOL_AOAI_DEPLOYMENT");

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("Environment variable AGENT_TOOL_AOAI_ENDPOINT is not set.");
        }

        if (string.IsNullOrWhiteSpace(deployment))
        {
            throw new InvalidOperationException("Environment variable AGENT_TOOL_AOAI_DEPLOYMENT is not set.");
        }

        var client = new AzureOpenAIClient(new Uri(endpoint), new AzureCliCredential());
        return client.GetChatClient(deployment);
    }

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            var agentsFile = Path.Combine(dir.FullName, AgentsFileName);
            var agentsDir = Path.Combine(dir.FullName, DefaultAgentsDirName);

            if (File.Exists(agentsFile) || Directory.Exists(agentsDir))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string? ReadFileIfExists(string path)
    {
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static (Dictionary<string, string> Meta, string Body) ParseFrontMatter(string text)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!text.TrimStart().StartsWith("---"))
        {
            return (meta, text);
        }

        // We assume frontmatter at the very top.
        var match = Regex.Match(text, @"^---\s*\r?\n(.*?)\r?\n---\s*\r?\n(.*)$", RegexOptions.Singleline);
        if (!match.Success)
        {
            return (meta, text);
        }

        var yaml = match.Groups[1].Value;
        var body = match.Groups[2].Value;

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
            {
                continue;
            }

            var idx = line.IndexOf(':');
            if (idx <= 0)
            {
                continue;
            }

            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();

            meta[key] = value;
        }

        return (meta, body);
    }

    private static IReadOnlyList<string> ParseMcpServers(Dictionary<string, string> meta)
    {
        if (!meta.TryGetValue("mcpServers", out var value) || string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        value = value.Trim();

        // Accept simple forms:
        // - "[ \"github\", \"filesystem\" ]"
        // - "github,filesystem"
        // - "github"
        var servers = new List<string>();

        if (value.StartsWith("[") && value.EndsWith("]"))
        {
            // Strip [ ]
            var inner = value[1..^1];
            foreach (var part in inner.Split(','))
            {
                var name = part.Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(name))
                {
                    servers.Add(name);
                }
            }
        }
        else
        {
            foreach (var part in value.Split(','))
            {
                var name = part.Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(name))
                {
                    servers.Add(name);
                }
            }
        }

        return servers;
    }

    private static McpConfig? TryLoadMcpConfig(string root)
    {
        // Try .mcp.json then .vscode/mcp.json
        var candidates = new[]
        {
            Path.Combine(root, ".mcp.json"),
            Path.Combine(root, ".vscode", "mcp.json")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var stream = File.OpenRead(path);
                using var doc = JsonDocument.Parse(stream);

                if (!doc.RootElement.TryGetProperty("servers", out var serversElement) ||
                    serversElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var dict = new Dictionary<string, McpServerInfo>(StringComparer.OrdinalIgnoreCase);

                foreach (var serverProp in serversElement.EnumerateObject())
                {
                    var name = serverProp.Name;
                    var elem = serverProp.Value;

                    string? url = elem.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                        ? urlProp.GetString()
                        : null;

                    string? command = elem.TryGetProperty("command", out var cmdProp) && cmdProp.ValueKind == JsonValueKind.String
                        ? cmdProp.GetString()
                        : null;

                    string? transport = elem.TryGetProperty("transport", out var transProp) && transProp.ValueKind == JsonValueKind.String
                        ? transProp.GetString()
                        : null;

                    dict[name] = new McpServerInfo(name, url, command, transport);
                }

                return new McpConfig(dict);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to parse MCP config at {path}: {ex.Message}");
            }
        }

        return null;
    }

    private static string? ParseOptionValue(string[] args, string optionName)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length)
                {
                    return args[i + 1];
                }

                return null;
            }

            // Allow --option=value form
            if (args[i].StartsWith(optionName + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i].Substring(optionName.Length + 1);
            }
        }

        return null;
    }

    private static void PrintPreview(string text, int lineLimit)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length && i < lineLimit; i++)
        {
            Console.WriteLine(lines[i]);
        }

        if (lines.Length > lineLimit)
        {
            Console.WriteLine("... (truncated)");
        }
    }

    private static string Slugify(string value)
    {
        value = value.Trim().ToLowerInvariant();
        value = Regex.Replace(value, @"\s+", "-");
        value = Regex.Replace(value, @"[^a-z0-9\-]", "");
        value = Regex.Replace(value, @"-+", "-");
        return string.IsNullOrWhiteSpace(value) ? "agent" : value;
    }

    #endregion
}

// Top-level entry point for single-file app
await AgentsApp.RunAsync(args);
